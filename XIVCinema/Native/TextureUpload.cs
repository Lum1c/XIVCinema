using System;
using System.IO;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using XIVCinema.Core;

namespace XIVCinema.Native;

/// <summary>
/// Dynamic BGRA upload only. No backbuffer, camera, HUD draw list, depth readback or D3D state changes.
/// The game's LightModel material samples this same resource on the next native scene pass.
/// </summary>
internal static unsafe class TextureUpload
{
    public static void Write(nint shaderResourceView, ReadOnlySpan<byte> pixels)
    {
        if (shaderResourceView == 0) throw new InvalidDataException("纹理或帧大小无效。");
        var format=DisplayFormat.For(pixels.Length);
        var srv = (ID3D11ShaderResourceView*)shaderResourceView;
        ID3D11Resource* resource = null;
        ID3D11Device* device = null;
        ID3D11DeviceContext* ctx = null;
        try
        {
            srv->GetResource(&resource);
            srv->GetDevice(&device);
            if (resource == null || device == null) throw new InvalidDataException("DX11 纹理已失效。");
            D3D11_RESOURCE_DIMENSION dimension;
            resource->GetType(&dimension);
            if (dimension != D3D11_RESOURCE_DIMENSION.D3D11_RESOURCE_DIMENSION_TEXTURE2D) throw new InvalidDataException("期望二维纹理。");
            D3D11_TEXTURE2D_DESC desc;
            ((ID3D11Texture2D*)resource)->GetDesc(&desc);
            if (desc.Width != format.AtlasWidth || desc.Height != format.Height ||
                desc.Format != DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM || desc.Usage != D3D11_USAGE.D3D11_USAGE_DYNAMIC ||
                (desc.CPUAccessFlags & (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE) == 0)
                throw new InvalidDataException("需要可动态写入的 BGRA8 影院图集。");
            device->GetImmediateContext(&ctx);
            if (ctx == null) throw new InvalidOperationException("Direct3D 上下文不可用。");
            D3D11_MAPPED_SUBRESOURCE dst;
            Marshal.ThrowExceptionForHR(ctx->Map(resource, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &dst));
            try
            {
                int rowBytes=format.RowBytes, n=format.Patch;
                if (dst.pData == null || dst.RowPitch < format.AtlasWidth * 4)
                    throw new InvalidDataException("DX11 行跨度不足。");
                for (int y = 0; y < format.Height; y++)
                {
                    byte* row = (byte*)dst.pData + y * dst.RowPitch;
                    pixels.Slice(y * rowBytes, rowBytes).CopyTo(new Span<byte>(row, rowBytes));
                    var swatch = new Span<uint>(row + rowBytes,n*4);
                    swatch[..n].Fill(ScreenMesh.Charcoal);
                    swatch.Slice(n,n).Fill(ScreenMesh.Rim);
                    swatch.Slice(2*n,n).Fill(ScreenMesh.Edge);
                    swatch.Slice(3*n,n).Fill(ScreenMesh.Light);
                }
            }
            finally { ctx->Unmap(resource, 0); }
        }
        finally
        {
            if (ctx != null) ctx->Release();
            if (device != null) device->Release();
            if (resource != null) resource->Release();
        }
    }
}
