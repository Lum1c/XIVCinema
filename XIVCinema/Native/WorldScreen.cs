using System;
using System.Numerics;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using XIVCinema.Core;
using XIVCinema.Game;
using XIVCinema.Player;
using static XIVCinema.XIVCinemaPlugin;

namespace XIVCinema.Native;

/// <summary>
/// Native resources are created, repositioned and retired on the framework thread.
/// Draw only uploads pixels to an owned dynamic texture. There is no HUD rendering path.
/// </summary>
internal sealed class WorldScreen : IDisposable
{
    private NativeVfxBridge? bridge;
    private TextureMemoryLoader? loader;
    private ScreenLights? lights;
    private IDalamudTextureWrap? surface;
    private nint materialHandle, layout;
    private string? path;
    private ScreenPose? bound;
    private bool gpose, mirror, wanted;
    private float brightness;
    private long requestedToken, uploadedToken = long.MinValue;
    private Emission colors;
    private readonly Artwork artwork=new();
    private DisplayFormat format;
    private string? fault;
    public string Status { get; private set; } = "未放置";
    public string? Fault => fault;
    public bool Active => wanted && fault == null && bridge?.HasActiveStage == true && materialHandle != 0;
    public bool Preparing => wanted && fault == null && materialHandle == 0;
    public int LightCount => lights?.Count ?? 0;
    public float LightStrength => lights?.Strength ?? 0;
    public string? LightWarning => lights?.Failure;
    public long UploadedFrames { get; private set; }
    public long LastUpload { get; private set; }
    private long burstAt;
    private int burst, uploadedRate;
    public int UploadFps => Environment.TickCount64-LastUpload<1700?uploadedRate:0;

    private unsafe void Prepare()
    {
        if (materialHandle != 0) return;
        if (sizeof(ApricotResourceHandle)!=0xC8 || sizeof(ApricotTextureResourceHandle)!=0xD0 ||
            sizeof(ResourceHandle)!=0xB0 || sizeof(VfxObject)!=0x390)
            throw new NotSupportedException("当前卫月的场景资源结构与本版本不符。");
        loader ??= new TextureMemoryLoader(SigScanner, Log);
        if (!loader.IsAvailable) throw new NotSupportedException(loader.UnavailableReason);
        bridge ??= new NativeVfxBridge(SigScanner, GameInterop, Log);
        if (!bridge.IsAvailable) throw new NotSupportedException(bridge.UnavailableReason);
        path = $"vfx/xivcinema/display_{Guid.NewGuid():N}.atex";
        var kernel = TextureProvider.ConvertToKernelTexture(surface!, leaveWrapOpen: true);
        if (kernel == 0) throw new InvalidOperationException("无法建立游戏纹理。");
        // Register consumes the kernel reference even on failure.
        materialHandle = loader.RegisterKernelTexture(path, kernel, out string? error);
        if (materialHandle == 0) throw new InvalidOperationException(error ?? "材质注册失败。");
    }

    public void Update(WorldState world, ScreenPose? requested, long mediaToken, Configuration config, long now)
    {
        if (!world.Ready || requested is not { Valid:true } pose || pose.Scene != world.Scene)
        {
            if (wanted || surface != null || materialHandle != 0 || bridge != null || lights != null) ShutDown();
            Status = requested == null ? "未放置" : !world.Ready ? "等待场景就绪" : "不在银幕所在的地图、分线或房间";
            return;
        }
        if (fault != null)
        {
            if (wanted || surface != null || materialHandle != 0 || bridge != null || lights != null) ShutDown();
            Status = fault;
            return;
        }
        try
        {
            if (layout != 0 && (layout != world.Layout || gpose != world.GPose || mirror != config.Mirror || format.FullHD != config.FullHD)) ReleaseScreen();
            format=new DisplayFormat(config.FullHD);
            wanted = true;
            layout = world.Layout;
            gpose = world.GPose;
            mirror = config.Mirror;
            requestedToken = mediaToken;
            if (surface == null) { Status = "准备动态材质…"; return; }
            Prepare();
            var tx = ScreenTransform.From(pose);
            var tint = new Vector4(config.Brightness,config.Brightness,config.Brightness,1);
            if (bound == null)
            {
                var avfx = ScreenAvfx.Build(path!, mirror);
                if (!bridge!.SpawnOrReplace(avfx, tx, tint, gpose, out string? error))
                    throw new InvalidOperationException(error ?? "客户端未创建原生银幕。");
                Log.Information("XIVCinema：已创建原生 LightModel 双面屏幕；场景深度测试/写入开启。");
            }
            else
            {
                if (!bridge!.HasActiveStage) throw new InvalidOperationException("银幕已被游戏回收，请重建。");
                if ((pose != bound || brightness != config.Brightness) && !bridge.UpdateLive(tx,tint))
                    throw new InvalidOperationException("场景已回收银幕，变换未提交。");
            }
            bound = pose;
            brightness = config.Brightness;
            Status = format.FullHD ? "原生 VFX · 1920 × 1080 · 双面" : "原生 VFX · 1280 × 720 · 双面";
            if (config.Lights && config.LightPower > 0)
            {
                lights ??= new ScreenLights(GameInterop,Log);
                var factor = Emission.DayFactor(world.EtSeconds,world.Indoor,config.OnlyNight);
                lights.Step(pose, colors, now, factor, config.LightPower * brightness, config.LightRange);
            }
            else if (lights != null) { lights.Dispose(); lights = null; }
        }
        catch (Exception e) { MarkFault(e); ShutDown(); }
    }

    public void Upload(BrowserController? browser)
    {
        using var frame = browser?.Take();
        if (!wanted || fault != null) return;
        try
        {
            var liveFrame = requestedToken > 0 && frame?.Token == requestedToken && frame.Format==format;
            if (!liveFrame && uploadedToken == requestedToken) return;
            var image = liveFrame ? frame! : artwork.TryGet(requestedToken,format);
            if (image==null) return;
            surface ??= TextureProvider.CreateEmpty(RawImageSpecification.Bgra32(format.AtlasWidth,format.Height),
                cpuRead:false, cpuWrite:true, debugName:"XIVCinema · AVFX display");
            TextureUpload.Write((nint)surface.Handle.Handle, image.Pixels);
            colors = Emission.Sample(image.Pixels, mirror);
            uploadedToken = requestedToken;
            if (liveFrame)
            {
                UploadedFrames++;
                long now=Environment.TickCount64;
                if(burstAt==0 || now-LastUpload>=1700){burstAt=now;burst=0;uploadedRate=0;}
                else burst++;
                if(now-burstAt>=1000)
                {
                    uploadedRate=(int)Math.Round(burst*1000.0/(now-burstAt));
                    burstAt=now;burst=0;
                }
                LastUpload=now;
            }
        }
        catch (Exception e) { MarkFault(e); }
    }

    private void MarkFault(Exception error)
    {
        fault = "银幕已安全停用：" + error.Message;
        Status = fault;
        Log.Error(error, "XIVCinema：原生场景错误；不回退到 HUD。");
    }

    public void Retry()
    {
        ShutDown();
        fault = null;
    }

    // Called by the framework thread, not by a detour or a browser callback. Don't
    // keep global destruction callbacks active after the room has been put away.
    private void ShutDown()
    {
        try { ReleaseScreen(); }
        finally
        {
            var l=lights; lights=null;
            var b=bridge; bridge=null; loader=null;
            try { l?.Dispose(); }
            finally { b?.Dispose(); }
        }
    }

    private void ReleaseScreen()
    {
        wanted = false;
        layout = 0;
        bound = null;
        uploadedToken = long.MinValue;
        burstAt=0;burst=uploadedRate=0;
        colors = default;
        // Strict ownership order: lights -> instance -> material handle -> last managed SRV reference.
        lights?.Clear();
        bridge?.RemoveActive();
        var old = materialHandle;
        materialHandle = 0;
        if (old != 0) loader?.ReleaseSingleResourceHandle(old);
        path = null;
        surface?.Dispose();
        surface = null;
    }

    public void Dispose()
    {
        try { ShutDown(); }
        finally { artwork.Dispose(); }
    }
}
