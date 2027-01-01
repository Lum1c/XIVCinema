using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.DirectX;
using XIVCinema.Core;

namespace XIVCinema.Player;

internal sealed partial class BrowserController
{
    /// <summary>
    /// Fast local path. Windows.Graphics.Capture receives ONLY our own hidden web player
    /// parent (a dedicated STATIC HWND). No screen enumeration, game capture, desktop capture,
    /// account/selection HWND or right to capture another window. OS restrictions stay in force.
    /// The worker owns a separate device and never touches the game's D3D immediate context.
    /// </summary>
    private sealed class WindowFrames : IDisposable
    {
        private readonly nint host;
        private readonly uint creator;
        private readonly DisplayFormat size;
        private readonly long id;
        private readonly Mailbox buffer=new();
        private readonly Thread thread;
        private volatile bool stop;
        private volatile int target, rate;
        private volatile string? error;
        private volatile bool fitted;
        private volatile bool retryable;
        public bool Fitted => fitted;
        public bool Retryable => retryable;
        private long delivered;
        private int generation;
        public long Began { get; } = Environment.TickCount64;
        public long FrameAt => Interlocked.Read(ref delivered);
        public int Rate => rate;
        public string? Error => error;
        public VideoFrame? Take()=>target>0&&!stop?buffer.Take():null;

        public WindowFrames(BrowserController owner, int fps)
        {
            if (owner.handle==0 || owner.showing==LocalWindow.Quality || !owner.mayCapture)
                throw new InvalidOperationException("Player not at its dedicated host");
            host=owner.handle;
            size=owner.format;
            id=owner.token;
            target=fps;
            creator=GetWindowThreadProcessId(host,out var pid);
            if (creator==0 || creator!=GetCurrentThreadId() || pid!=(uint)Environment.ProcessId)
                throw new InvalidOperationException("Not the player STA");
            thread=new Thread(Run){ IsBackground=true,Name="XIVCinema • D3D frames" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        public void SetRate(int value)
        {
            if (target==value)return;
            target=value;
            if (value==0){Interlocked.Increment(ref generation);buffer.Dispose();}
        }
        public void Dispose()
        {
            stop=true;
            Interlocked.Increment(ref generation);
            buffer.Dispose();
            if (thread.IsAlive && thread!=Thread.CurrentThread)thread.Join(350);
            buffer.Dispose();
        }
        private void Run()
        {
            try
            {
                if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,18362))throw new PlatformNotSupportedException();
                if(stop)return;
                if(GetWindowThreadProcessId(host,out var pid)!=creator || pid!=(uint)Environment.ProcessId)
                    throw new InvalidOperationException("Player closed");
                using var reader=new WinFrames(host,size,()=>!stop && GetWindowThreadProcessId(host,out var p)==creator &&
                    p==(uint)Environment.ProcessId);
                var sw=Stopwatch.StartNew();
                long last = 0;
                int count=0;
                double due=0;
                while(!stop)
                {
                    int fps = target, epoch=Volatile.Read(ref generation);
                    double now=sw.Elapsed.TotalMilliseconds;
                    if(fps<=0){Thread.Sleep(12);due=now;continue;}
                    if(now+0.4<due){reader.Wait(Math.Clamp((int)(due-now),1,8));continue;}
                    var acquired=reader.TryRead(id);
                    if (acquired==null){reader.Wait(2);continue;}
                    if(stop || epoch!=Volatile.Read(ref generation) || target==0){acquired.Dispose();continue;}
                    bool small = !reader.Small && QuarterBorder(acquired);
                    if (small)
                    {
                        var partial=acquired;
                        try { acquired=SurfaceFit.Expand(partial); }
                        finally { partial.Dispose(); }
                    }
                    fitted=small || reader.Small;
                    if(stop || epoch!=Volatile.Read(ref generation) || target==0){acquired.Dispose();continue;}
                    buffer.Publish(acquired);
                    var tick=Environment.TickCount64;
                    Interlocked.Exchange(ref delivered,tick);
                    if (last==0 || tick-last>2200){last=tick;count=0;rate=0;}
                    else count++;
                    if (tick-last>=1000)
                    {
                        rate=Math.Min(fps,(int)Math.Round(count*1000d/(tick-last)));
                        last=tick;count=0;
                    }
                    // Don't round a 60 Hz frame interval to 16 or 17 milliseconds. Keep the
                    // phase but skip missed deadlines so a delayed worker never emits a burst.
                    double interval=1000d/Math.Clamp(fps,1,60);
                    due+=interval;
                    if(due<now-interval*.5)due=now+interval;
                }
            }
            catch(Exception ex)
            {
                if(stop)return;
                retryable=ex is InvalidOperationException or ArgumentException;
                // Only our own constant fault categories, never browser exception text.
                var reason=ex switch
                {
                    InvalidOperationException {Message:"Player closed"} => "窗口已关闭",
                    InvalidOperationException {Message:"Unexpected player texture"} => "纹理格式不符",
                    InvalidOperationException {Message:"Player row pitch"} => "行距不符",
                    InvalidOperationException {Message:"Unexpected host size"} => "窗口像素尺寸不符",
                    _=>ex.GetType().Name
                };
                error=$"{reason} (0x{ex.HResult:X8})";
#if CINEMA_OFFLINE_TEST
                Console.WriteLine("WindowFrames: "+ex);
#endif
            }
            finally{buffer.Dispose();}
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    }

    /// <summary>Windows SDK ABI. One apartment owns every COM reference from construction to Close.</summary>
    private sealed unsafe class WinFrames : IDisposable
    {
        private static readonly Guid Interop=new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
        private static readonly Guid CaptureItem=new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        private static readonly Guid PoolStatics2=new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
        private static readonly Guid Session2=new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
        private static readonly Guid DxgiDevice=new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        private static readonly Guid D3dDevice=new("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
        private static readonly Guid SurfaceAccess=new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
        private static readonly Guid Texture=new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        private static readonly Guid Closable=new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
        private ID3D11Device* device;
        private ID3D11DeviceContext* context;
        private ID3D11Texture2D* staging;
        private nint item,pool,session,direct,waitTimer;
        private readonly DisplayFormat size;
        private bool initialized;
        internal bool Small {get; private set;}
        private SizeInt32 area;

        [StructLayout(LayoutKind.Sequential)]
        private struct SizeInt32(int width,int height)
        {
            public int Width=width;
            public int Height=height;
        }
        private static nint Slot(nint p,int index)
        {
            if(p==0)throw new InvalidOperationException("Missing Windows capture interface");
            return (*(nint**)p)[index];
        }
        private static void Check(int hr)
        {
            if(hr<0)Marshal.ThrowExceptionForHR(hr);
        }
        private static nint Query(nint p,Guid iid,bool optional=false)
        {
            nint o=0;
            int hr=((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Slot(p,0))(p,&iid,&o);
            if(!optional)Check(hr);
            return hr>=0?o:0;
        }
        private static void Release(nint p)
        {
            if(p!=0)((delegate* unmanaged[Stdcall]<nint,uint>)Slot(p,2))(p);
        }
        private static void Close(nint p)
        {
            if(p==0)return;
            var closable=Query(p,Closable,true);
            if(closable!=0)
            {
                _=((delegate* unmanaged[Stdcall]<nint,int>)Slot(closable,6))(closable);
                Release(closable);
            }
            Release(p);
        }
        private static nint Factory(string className,Guid iid)
        {
            nint text=0,factory=0;
            fixed(char* chars=className)Check(WindowsCreateString(chars,(uint)className.Length,&text));
            try { Check(RoGetActivationFactory(text,&iid,&factory)); return factory; }
            finally { WindowsDeleteString(text); }
        }
        public WinFrames(nint host, DisplayFormat fmt, Func<bool> owned)
        {
            size=fmt;
            try
            {
                Check(RoInitialize(1));initialized=true;
                ID3D11Device* dev=null;
                ID3D11DeviceContext* ctx=null;
                Check(D3D11CreateDevice(null,D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE,default,
                    (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,null,0,7,&dev,null,&ctx));
                device=dev;context=ctx;
                var dxgi=Query((nint)dev,DxgiDevice);
                nint view=0;
                try { Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi,&view)); direct=Query(view,D3dDevice); }
                finally { Release(view);Release(dxgi); }

                var activation=Factory("Windows.Graphics.Capture.GraphicsCaptureItem",Interop);
                try
                {
                    Guid iid=CaptureItem;
                    nint obj=0;
                    for(int attempt=0; ;attempt++)
                    {
                        if(!owned()) throw new OperationCanceledException();
                        int hr=((delegate* unmanaged[Stdcall]<nint,nint,Guid*,nint*,int>)Slot(activation,3))(activation,host,&iid,&obj);
                        if(hr!=unchecked((int)0x80070057) || attempt>=2){Check(hr);break;}
                        Thread.Sleep(55);
                    }
                    item=obj;
                }
                finally{Release(activation);}
                var dimensions=new SizeInt32();
                Check(((delegate* unmanaged[Stdcall]<nint,SizeInt32*,int>)Slot(item,7))(item,&dimensions));
                Small=dimensions.Width==fmt.Width*3/4 && dimensions.Height==fmt.Height*3/4;
                if(!Small && (dimensions.Width!=fmt.Width||dimensions.Height!=fmt.Height))
                    throw new InvalidOperationException("Unexpected host size");
                area=dimensions;
                var fac=Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool",PoolStatics2);
                try
                {
                    nint obj=0;
                    Check(((delegate* unmanaged[Stdcall]<nint,nint,int,int,SizeInt32,nint*,int>)Slot(fac,6))
                        (fac,direct,(int)DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,2,dimensions,&obj));
                    pool=obj;
                }
                finally{Release(fac);}
                nint cap=0;
                Check(((delegate* unmanaged[Stdcall]<nint,nint,nint*,int>)Slot(pool,10))(pool,item,&cap));
                session=cap;
                var cursor=Query(cap,Session2,true);
                if(cursor!=0)
                {
                    _=((delegate* unmanaged[Stdcall]<nint,byte,int>)Slot(cursor,7))(cursor,0);
                    Release(cursor);
                }
                // Let the compositor own its native cadence. Requesting 100 Hz here
                // caused 60 Hz film + independent scrolling comments to beat against
                // one another on a high refresh display (fresh comments, stale film).
                // The worker independently limits staging readback to the user's cap.
                var desc=new D3D11_TEXTURE2D_DESC
                {
                    Width=(uint)area.Width,Height=(uint)area.Height,ArraySize=1,MipLevels=1,
                    Format=DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, SampleDesc=new(){Count=1},
                    Usage=D3D11_USAGE.D3D11_USAGE_STAGING,CPUAccessFlags=(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ
                };
                ID3D11Texture2D* read=null;
                Check(dev->CreateTexture2D(&desc,null,&read));staging=read;
                waitTimer=CreateWaitableTimerExW(0,0,2,0x100002);
                Check(((delegate* unmanaged[Stdcall]<nint,int>)Slot(session,6))(session));
            }
            catch {Dispose();throw;}
        }
        public void Wait(int ms)
        {
            long delta=-(long)ms*10000;
            if(waitTimer!=0 && SetWaitableTimer(waitTimer,&delta,0,0,0,false))
                WaitForSingleObject(waitTimer,(uint)ms+8);
            else Thread.Sleep(ms);
        }

        private nint Next()
        {
            nint result=0;
            Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Slot(pool,7))(pool,&result));
            return result;
        }
        public VideoFrame? TryRead(long id)
        {
            nint frame=Next(), surface=0,access=0,tex=0;
            if(frame==0)return null;
            try
            {
                // If a frame arrived while we were waiting, keep only the newest.
                nint newer=Next();
                if(newer!=0){Close(frame);frame=newer;}
                SizeInt32 content=default;
                Check(((delegate* unmanaged[Stdcall]<nint,SizeInt32*,int>)Slot(frame,8))(frame,&content));
                if(content.Width!=area.Width||content.Height!=area.Height)return null;
                Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Slot(frame,6))(frame,&surface));
                access=Query(surface,SurfaceAccess);
                Guid iid=Texture;
                Check(((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Slot(access,3))(access,&iid,&tex));
                var resource=(ID3D11Texture2D*)tex;
                D3D11_TEXTURE2D_DESC desc;
                resource->GetDesc(&desc);
                if(desc.Width!=area.Width || desc.Height!=area.Height || desc.Format!=DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM ||
                    desc.ArraySize!=1 || desc.MipLevels!=1 || desc.SampleDesc.Count!=1)throw new InvalidOperationException("Unexpected player texture");
                context->CopyResource((ID3D11Resource*)staging,(ID3D11Resource*)resource);
                D3D11_MAPPED_SUBRESOURCE mapped;
                Check(context->Map((ID3D11Resource*)staging,0,D3D11_MAP.D3D11_MAP_READ,0,&mapped));
                try
                {
                    int stride=area.Width*4;
                    if(mapped.pData==null||mapped.RowPitch<stride||mapped.RowPitch>65536)throw new InvalidOperationException("Player row pitch");
                    var output=new VideoFrame(id,size);
                    try
                    {
                        var bytes=output.Pixels;
                        if(Small)
                        {
                            int pitch=(int)mapped.RowPitch;
                            SurfaceFit.Expand(new ReadOnlySpan<byte>(mapped.pData,(area.Height-1)*pitch+stride),pitch,size,bytes);
                        }
                        else if(stride==mapped.RowPitch)new ReadOnlySpan<byte>(mapped.pData,bytes.Length).CopyTo(bytes);
                        else for(int y=0;y<size.Height;y++)
                            new ReadOnlySpan<byte>((byte*)mapped.pData+y*mapped.RowPitch,stride).CopyTo(bytes[(y*stride)..]);
                        return output;
                    }
                    catch{output.Dispose();throw;}
                }
                finally{context->Unmap((ID3D11Resource*)staging,0);}
            }
            finally{Release(tex);Release(access);Release(surface);Close(frame);}
        }
        public void Dispose()
        {
            Close(session);session=0;
            Close(pool);pool=0;
            Release(item);item=0;
            if(staging!=null){staging->Release();staging=null;}
            Close(direct);direct=0;
            if(context!=null){context->Release();context=null;}
            if(device!=null){device->Release();device=null;}
            if(waitTimer!=0){CloseHandle(waitTimer);waitTimer=0;}
            if(initialized){RoUninitialize();initialized=false;}
        }
        [DllImport("combase.dll")] private static extern int WindowsCreateString(char* value,uint length,nint* text);
        [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint text);
        [DllImport("combase.dll")] private static extern int RoInitialize(int mode);
        [DllImport("combase.dll")] private static extern void RoUninitialize();
        [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name,Guid* iid,nint* factory);
        [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi,nint* data);
        [DllImport("kernel32.dll",ExactSpelling=true)] private static extern nint CreateWaitableTimerExW(nint attr,nint name,uint flags,uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(nint timer,long* due,int period,nint callback,nint arg,bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint value,uint ms);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint value);
    }
}
