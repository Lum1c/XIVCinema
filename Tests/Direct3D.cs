using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;
using XIVCinema.Core;
using XIVCinema.Native;

namespace CinemaVerification;

/// <summary>In-process verification rig only. Not shipped in the game DLL. Uses real D3D11 resources.</summary>
internal sealed unsafe class Direct3D : IDisposable
{
    public const int W=1280,H=720;
    private readonly Stack<nint> com=new();
    private ID3D11Device* d;
    private ID3D11DeviceContext* c;
    private ID3D11Texture2D* atlas, screen, readAtlas, readScreen;
    private ID3D11ShaderResourceView* srv;
    private ID3D11Texture2D* hdAtlas,hdShadow;
    private ID3D11ShaderResourceView* hdView;
    private ID3D11RenderTargetView* rtv;
    private ID3D11DepthStencilView* dsv;
    private ID3D11DepthStencilState* regular, reverse;
    private ID3D11Buffer* cb;
    const int Vectors=12+3*512;
    private static void Hr(int hr)=>Marshal.ThrowExceptionForHR(hr);
    private T* Track<T>(T* obj) where T:unmanaged
    {
        if(obj==null)throw new InvalidOperationException("Null D3D object");
        com.Push((nint)obj);return obj;
    }
    public Direct3D(bool hardware)
    {
        try
        {
            ID3D11Device* dev; ID3D11DeviceContext* ctx;
            var type=hardware?D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE:D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP;
            Hr(D3D11CreateDevice(null,type,default,0,null,0,7,&dev,null,&ctx));
            d=Track(dev);c=Track(ctx);
            atlas=Texture(ScreenMesh.AtlasWidth,H,D3D11_USAGE.D3D11_USAGE_DYNAMIC,D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE);
            readAtlas=Texture(ScreenMesh.AtlasWidth,H,D3D11_USAGE.D3D11_USAGE_STAGING,0);
            screen=Texture(W,H,D3D11_USAGE.D3D11_USAGE_DEFAULT,D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET);
            readScreen=Texture(W,H,D3D11_USAGE.D3D11_USAGE_STAGING,0);
            var depth=Texture(W,H,D3D11_USAGE.D3D11_USAGE_DEFAULT,D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL, DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT);
            ID3D11ShaderResourceView* s;ID3D11RenderTargetView* rt;ID3D11DepthStencilView* ds;
            Hr(d->CreateShaderResourceView((ID3D11Resource*)atlas,null,&s));srv=Track(s);
            Hr(d->CreateRenderTargetView((ID3D11Resource*)screen,null,&rt));rtv=Track(rt);
            Hr(d->CreateDepthStencilView((ID3D11Resource*)depth,null,&ds));dsv=Track(ds);
            var vb=Compile("vertex","vs_5_0");var pb=Compile("pixel","ps_5_0");
            ID3D11VertexShader* vs;ID3D11PixelShader* ps;
            Hr(d->CreateVertexShader(vb->GetBufferPointer(),vb->GetBufferSize(),null,&vs));Track(vs);
            Hr(d->CreatePixelShader(pb->GetBufferPointer(),pb->GetBufferSize(),null,&ps));Track(ps);
            ID3D11Buffer* buf;
            var desc=new D3D11_BUFFER_DESC{ByteWidth=Vectors*16, Usage=D3D11_USAGE.D3D11_USAGE_DEFAULT,BindFlags=(uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER};
            Hr(d->CreateBuffer(&desc,null,&buf));cb=Track(buf);
            ID3D11SamplerState* samp;
            var sampler=new D3D11_SAMPLER_DESC{Filter=D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,AddressU=D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV=D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,AddressW=D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                ComparisonFunc=D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,MaxAnisotropy=1,MaxLOD=float.MaxValue};
            Hr(d->CreateSamplerState(&sampler,&samp));Track(samp);
            ID3D11RasterizerState* rast;
            var raster=new D3D11_RASTERIZER_DESC{CullMode=D3D11_CULL_MODE.D3D11_CULL_NONE,FillMode=D3D11_FILL_MODE.D3D11_FILL_SOLID,DepthClipEnable=1};
            Hr(d->CreateRasterizerState(&raster,&rast));Track(rast);
            regular=Depth(false); reverse=Depth(true);
            D3D11_VIEWPORT vp=new(){Width=W,Height=H,MaxDepth=1};
            c->RSSetViewports(1,&vp); c->RSSetState(rast);
            c->VSSetShader(vs,null,0);c->PSSetShader(ps,null,0);
            c->VSSetConstantBuffers(0,1,&buf);c->PSSetConstantBuffers(0,1,&buf);
            c->PSSetSamplers(0,1,&samp);
            c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        }
        catch{Dispose();throw;}
    }
    private ID3D11DepthStencilState* Depth(bool rev)
    {
        ID3D11DepthStencilState* s;
        var desc = new D3D11_DEPTH_STENCIL_DESC {DepthEnable=1,DepthWriteMask=D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ALL,
            DepthFunc=rev?D3D11_COMPARISON_FUNC.D3D11_COMPARISON_GREATER_EQUAL:D3D11_COMPARISON_FUNC.D3D11_COMPARISON_LESS_EQUAL};
        Hr(d->CreateDepthStencilState(&desc,&s));return Track(s);
    }
    private ID3D11Texture2D* Texture(uint w,uint h,D3D11_USAGE use,D3D11_BIND_FLAG bind,DXGI_FORMAT fmt=DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM)
    {
        ID3D11Texture2D* tex;
        var desc=new D3D11_TEXTURE2D_DESC{ Width=w,Height=h,Format=fmt,ArraySize=1,MipLevels=1,SampleDesc=new(){Count=1},
            Usage=use,BindFlags=(uint)bind,CPUAccessFlags=use==D3D11_USAGE.D3D11_USAGE_DYNAMIC?(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE:
                use==D3D11_USAGE.D3D11_USAGE_STAGING?(uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ:0};
        Hr(d->CreateTexture2D(&desc,null,&tex));return Track(tex);
    }
    public void Upload(ReadOnlySpan<byte> pixels) => TextureUpload.Write((nint)srv,pixels);
    public void VerifyUpload(ReadOnlySpan<byte> pixels)
    {
        var bytes = Read(atlas,readAtlas,ScreenMesh.AtlasWidth);
        for(int y=0;y<H;y++)
        {
            var row=bytes.AsSpan(y*ScreenMesh.AtlasWidth*4,ScreenMesh.AtlasWidth*4);
            if (!row[..(W*4)].SequenceEqual(pixels.Slice(y*W*4,W*4))) throw new Exception("DX video data mismatch: "+y);
            var tail=MemoryMarshal.Cast<byte,uint>(row[(W*4)..]);
            if (tail[1]!=ScreenMesh.Charcoal||tail[5]!=ScreenMesh.Rim||tail[9]!=ScreenMesh.Edge||tail[13]!=ScreenMesh.Light)
                throw new Exception("Atlas strip mismatch: "+y);
        }
    }

    public void Upload1080(ReadOnlySpan<byte> pixels)
    {
        var fmt=DisplayFormat.Fhd;
        if(hdView==null)
        {
            hdAtlas=Texture((uint)fmt.AtlasWidth,(uint)fmt.Height,D3D11_USAGE.D3D11_USAGE_DYNAMIC,D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE);
            hdShadow=Texture((uint)fmt.AtlasWidth,(uint)fmt.Height,D3D11_USAGE.D3D11_USAGE_STAGING,0);
            ID3D11ShaderResourceView* source;
            Hr(d->CreateShaderResourceView((ID3D11Resource*)hdAtlas,null,&source));hdView=Track(source);
        }
        TextureUpload.Write((nint)hdView,pixels);
    }
    public void Verify1080(ReadOnlySpan<byte> pixels)
    {
        var fmt=DisplayFormat.Fhd;
        Upload1080(pixels);
        var bytes=Read(hdAtlas,hdShadow,fmt.AtlasWidth,fmt.Height);
        ReadOnlySpan<uint> palette=[ScreenMesh.Charcoal,ScreenMesh.Rim,ScreenMesh.Edge,ScreenMesh.Light];
        for(int y=0;y<fmt.Height;y++)
        {
            var row=bytes.AsSpan(y*fmt.AtlasWidth*4,fmt.AtlasWidth*4);
            if (!row[..fmt.RowBytes].SequenceEqual(pixels.Slice(y*fmt.RowBytes,fmt.RowBytes))) throw new Exception("Full HD video data mismatch: "+y);
            var tail=MemoryMarshal.Cast<byte,uint>(row[fmt.RowBytes..]);
            for(int x=0;x<fmt.Patch*4;x++)if(tail[x]!=palette[x/fmt.Patch])throw new Exception("Full HD atlas strip mismatch: "+y);
        }
        try { TextureUpload.Write((nint)srv,pixels); throw new Exception("Full HD accepted by 720p texture!"); }
        catch (InvalidDataException) { }
    }

    private byte[] Read(ID3D11Texture2D* target,ID3D11Texture2D* copy,int width,int height=H)
    {
        var shadow=(ID3D11Resource*)copy;
        c->CopyResource(shadow,(ID3D11Resource*)target);
        D3D11_MAPPED_SUBRESOURCE map;
        Hr(c->Map(shadow,0,D3D11_MAP.D3D11_MAP_READ,0,&map));
        var bytes=new byte[width*height*4];
        try
        {
            for(int i=0;i<height;i++) new ReadOnlySpan<byte>((byte*)map.pData+i*map.RowPitch,width*4).CopyTo(bytes.AsSpan(i*width*4));
        }
        finally{c->Unmap(shadow,0);}
        return bytes;
    }

    public byte[] Render(Vector4[] data,int vertexCount,bool reversed)
    {
        if(vertexCount>512 || data.Length!=Vectors) throw new ArgumentException();
        fixed(Vector4* src=data)c->UpdateSubresource((ID3D11Resource*)cb,0,null,src,0,0);
        var rt=rtv;var view=srv;
        c->OMSetRenderTargets(1,&rt,dsv);
        var bg=new Vector4(.018f,.037f,.056f,1);
        c->ClearRenderTargetView(rt,(float*)&bg);
        c->ClearDepthStencilView(dsv,(uint)D3D11_CLEAR_FLAG.D3D11_CLEAR_DEPTH, reversed?0:1,0);
        c->OMSetDepthStencilState(reversed?reverse:regular,0);
        c->PSSetShaderResources(0,1,&view);
        c->Draw((uint)vertexCount,0);
        view=null; c->PSSetShaderResources(0,1,&view);
        c->OMSetRenderTargets(0,null,null);
        return Read(screen,readScreen,W);
    }
    public static Vector4[] Data()=>new Vector4[Vectors];
    [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.Winapi)]
    private static extern int D3DCompile(byte* data,nuint len,nint name,nint defines,nint include,
        byte* entry,byte* profile,uint flags,uint flags2,ID3DBlob** code,ID3DBlob** errors);
    private ID3DBlob* Compile(string fn,string target)
    {
        ID3DBlob* code=null;ID3DBlob* errors=null;
        var src=Encoding.UTF8.GetBytes(Shader);
        fixed(byte* b=src)
        fixed(byte* e=Encoding.ASCII.GetBytes(fn+'\0'))
        fixed(byte* p=Encoding.ASCII.GetBytes(target+'\0'))
        {
            int hr=D3DCompile(b,(nuint)src.Length,0,0,0,e,p,0,0,&code,&errors);
            if(errors!=null)
            {
                var msg=Marshal.PtrToStringAnsi((nint)errors->GetBufferPointer());
                errors->Release();if(hr<0)throw new Exception(msg);
            }
            Hr(hr); return Track(code);
        }
    }
    public void Dispose()
    {
        if(c!=null){c->ClearState();c->Flush();c=null;}
        while(com.TryPop(out var addr))((IUnknown*)addr)->Release();
    }

    private const string Shader="""
    struct Item { float4 xyz; float4 normal; float4 uv; };
    cbuffer Data : register(b0) {
        row_major float4x4 camera;
        float4 lamps[3];
        float4 radiance[3];
        float4 eye;
        float4 flags;
        Item table[512];
    };
    struct Interpolated {float4 clip:SV_POSITION; float3 pos:TEXCOORD0; float3 normal:TEXCOORD1; float2 uv:TEXCOORD2; nointerpolation uint surface:TEXCOORD3;};
    Interpolated vertex(uint id:SV_VertexID) {
        Item item=table[id]; Interpolated o;
        o.pos=item.xyz.xyz; o.normal=item.normal.xyz; o.uv=item.uv.xy; o.surface=(uint)item.xyz.w;
        o.clip=mul(float4(o.pos,1),camera);
        return o;
    }
    Texture2D screenTexture:register(t0);SamplerState bilinearFilter:register(s0);
    float4 pixel(Interpolated i):SV_TARGET {
        if (i.surface==0) return float4(screenTexture.SampleLevel(bilinearFilter,i.uv,0).rgb,1);
        if (i.surface==9) return float4(1,.02,.75,1);
        float3 p=i.pos, n=normalize(i.normal);
        float3 albedo=float3(.11,.145,.18);
        float3 fill=float3(.07,.095,.135);
        if (i.surface==1) {
            float2 tile=p.xz*float2(.72,.90);
            float2 grid = abs(frac(tile+.5)-.5);
            float seam=saturate(min(grid.x,grid.y)/.007);
            albedo=lerp(float3(.10,.14,.16),float3(.32,.36,.39),seam);
        }
        if (i.surface==2) {
            float2 panel=abs(frac(p.xy*float2(.68,.36)+.5)-.5);
            albedo*=lerp(.55,1.15,saturate(min(panel.x,panel.y)/.005));
        }
        if (i.surface==3) albedo=float3(.13,.16,.20);
        if (i.surface==4) albedo=float3(.38,.29,.19);
        if (i.surface==5) return float4(.96,.73,.45,1);
        float3 lighting=fill*(.4+.6*saturate(n.y+.55));
        [unroll] for(int j=0;j<3;j++){
            float3 delta=lamps[j].xyz-p;
            float distanceToSource=length(delta);
            float falloff=saturate(1-distanceToSource/lamps[j].w);
            lighting+=radiance[j].rgb * falloff*falloff * saturate(dot(n,normalize(delta))) * .235;
        }
        float3 value=albedo*lighting;
        value=pow(saturate(value/(1+value)),1.0/2.2);
        return float4(value,1);
    }
    """;
}
