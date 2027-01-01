// SPDX-License-Identifier: GPL-3.0-only
// Adapted 2026-12-30 for XIVCinema (single textured, depth-tested screen).
// Source: https://github.com/SAD777A/PrismStage/blob/ef8797ad3e8127931c44056158826d95076924ec/src/PrismStage.Plugin/Native/TextureMemoryLoader.cs
using System;
using System.Runtime.InteropServices;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;

namespace XIVCinema.Native;

/// <summary>
/// Registers a converted FFXIV Kernel.Texture into the game's resource manager under a virtual
/// .atex path so in-memory AVFX TC2 samplers can bind it natively. Main-thread only.
/// </summary>
internal sealed unsafe class TextureMemoryLoader
{
    // Unique constructor site in 7.x client binary:
    //   33 C9                    xor ecx, ecx
    //   48 8D 05 ?? ?? ?? ??     lea rax, [ApricotTextureResourceHandle::vftable]
    //   48 89 03                 mov [rbx], rax
    //   48 8B C3                 mov rax, rbx
    //   48 89 8B B0 00 00 00     mov [rbx+0B0h], rcx
    //   48 89 8B B8 00 00 00     mov [rbx+0B8h], rcx
    //   48 89 8B C0 00 00 00     mov [rbx+0C0h], rcx
    //   89 8B C8 00 00 00        mov [rbx+0C8h], ecx
    private const string ApricotTextureVTableLeaSig =
        "33 C9 48 8D 05 ?? ?? ?? ?? 48 89 03 48 8B C3 48 89 8B B0 00 00 00 48 89 8B B8 00 00 00 48 89 8B C0 00 00 00 89 8B C8 00 00 00";

    // Offset inside ResourceHandle where SkipSqPackRead bit (0x80) is recorded by GetResourceAsync.
    private const int ResourceFlagsOffset = 0x6A;
    private const byte SkipSqPackReadFlag = 0x80;

    // Offset inside ApricotTextureResourceHandle populated by native Load() from (Texture+0x18) & ~0xF
    // and cleared by native Close() (vtable[25]) after calling Texture->DecRef() (vtable[3]).
    private const int ApricotTexMemorySizeOffset = 0xC8;
    private const int KernelTextureMemorySizeOffset = 0x18;

    // 4-byte FileType code for "atex" (supports either endian encoding used by the client).
    private const uint AtexFileTypeBigEndian = 0x61746578u;
    private const uint AtexFileTypeLittleEndian = 0x78657461u;

    [StructLayout(LayoutKind.Explicit, Size = 0x28)]
    private struct ResourceLoadParameters
    {
        [FieldOffset(0x18)] public uint Priority;
        [FieldOffset(0x25)] public byte ListenerIndex;
        [FieldOffset(0x26)] public byte SkipSqPackRead;
    }

    private readonly IPluginLog log;
    private readonly nint expectedVTable;

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }

    public TextureMemoryLoader(ISigScanner sigScanner, IPluginLog log)
    {
        this.log = log;

        if (!sigScanner.TryScanText(ApricotTextureVTableLeaSig, out nint vtableSiteAddr))
        {
            UnavailableReason = "ApricotTextureResourceHandle 虚表签名未命中，图片贴图功能已安全禁用";
            log.Error($"[XIVCinema] {UnavailableReason}");
            return;
        }

        // At match + 2: `48 8D 05 <rel32>` (lea rax, [rip + rel32]); next instruction is at match + 9.
        int disp32 = *(int*)(vtableSiteAddr + 5);
        expectedVTable = vtableSiteAddr + 9 + disp32;
        if (expectedVTable == 0)
        {
            UnavailableReason = "解析 ApricotTextureResourceHandle 虚表地址失败";
            log.Error($"[XIVCinema] {UnavailableReason}");
            return;
        }

        IsAvailable = true;
        log.Debug($"[XIVCinema] TextureMemoryLoader ready: vtbl=0x{expectedVTable:X}");
    }

    public nint RegisterKernelTexture(string path, nint ptr, out string? error)
        => (nint)Register(path, (Texture*)ptr, out error);

    public void ReleaseSingleResourceHandle(nint handleAddr)
    {
        try
        {
            ((ResourceHandle*)handleAddr)->DecRef();
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[XIVCinema] 释放虚拟纹理句柄 0x{handleAddr:X} 时发生异常");
        }
    }

    /// <summary>
    /// Takes ownership of <paramref name="kernelTexture"/> (initial refcount 1 from ITextureProvider.ConvertToKernelTexture)
    /// and binds it to a newly allocated virtual <see cref="ApricotTextureResourceHandle"/>.
    /// On ANY failure or exception (including inside ResourceHandle.GetAsync), <paramref name="kernelTexture"/>
    /// and any allocated handle are released cleanly with zero leaks and zero double-DecRef.
    /// On success, native ApricotTextureResourceHandle::Close() (vtable[25]) owns Texture->DecRef(),
    /// and the caller owns the returned <see cref="ResourceHandle"/> reference.
    /// </summary>
    private ResourceHandle* Register(string virtualGamePath, Texture* kernelTexture, out string? error)
    {
        error = null;
        if (kernelTexture == null)
        {
            error = "原生纹理指针为空";
            return null;
        }

        ResourceHandle* handle = null;
        bool ownershipTransferred = false;
        bool textureAttached = false;

        try
        {
            if (!IsAvailable)
            {
                error = UnavailableReason ?? "原生纹理内存加载器不可用";
                return null;
            }

            if (string.IsNullOrEmpty(virtualGamePath) || !virtualGamePath.EndsWith(".atex", StringComparison.OrdinalIgnoreCase))
            {
                error = "无效的虚拟纹理路径（必须以 .atex 结尾）";
                return null;
            }

            var loadParams = new ResourceLoadParameters
            {
                Priority = 5,
                ListenerIndex = 0xFF,
                SkipSqPackRead = 1,
            };

            handle = ResourceHandle.GetAsync(virtualGamePath, (nint)(&loadParams));
            if (handle == null)
            {
                error = "ResourceHandle.GetAsync 创建虚拟纹理句柄失败";
                return null;
            }

            nint actualVTable = *(nint*)handle;
            if (actualVTable != expectedVTable)
            {
                error = $"纹理资源句柄虚表不匹配 (actual=0x{actualVTable:X}, expected=0x{expectedVTable:X})";
                return null;
            }

            ulong handleSize = handle->GetHandleSize();
            if (handleSize < (ulong)sizeof(ApricotTextureResourceHandle))
            {
                error = $"虚拟纹理句柄大小异常 (size={handleSize}, expected>={sizeof(ApricotTextureResourceHandle)})";
                return null;
            }

            uint fileType = handle->FileType;
            if (fileType != AtexFileTypeBigEndian && fileType != AtexFileTypeLittleEndian)
            {
                error = $"资源句柄文件类型不是 .atex (FileType=0x{fileType:X8})";
                return null;
            }

            byte flags = *((byte*)handle + ResourceFlagsOffset);
            if ((flags & SkipSqPackReadFlag) == 0 || handle->ReadState != 1 || handle->LoadState != 1)
            {
                error = $"纹理句柄未进入预期等待态 (flags=0x{flags:X2}, read={handle->ReadState}, load={handle->LoadState})";
                return null;
            }

            var apricotTex = (ApricotTextureResourceHandle*)handle;
            if (apricotTex->Texture != null)
            {
                error = "虚拟纹理句柄已存在绑定纹理，拒绝覆盖";
                return null;
            }

            // Mirror native ApricotTextureResourceHandle::Load success stores (no throwing calls after attach).
            uint alignedTexSize = *(uint*)((byte*)kernelTexture + KernelTextureMemorySizeOffset) & 0xFFFFFFF0u;
            apricotTex->Texture = kernelTexture;
            *(uint*)((byte*)handle + ApricotTexMemorySizeOffset) = alignedTexSize;
            textureAttached = true;

            // Clear SkipSqPackRead bit (0x80) so subsequent GetResourceSync calls from AVFX see this
            // virtual .atex handle as fully loaded instead of triggering a synchronous SqPack read.
            *((byte*)handle + ResourceFlagsOffset) &= unchecked((byte)~SkipSqPackReadFlag);
            handle->LoadState = 7;
            handle->LastIOResult = 1;
            handle->ReadState = 2;

            ownershipTransferred = true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[XIVCinema] 注册虚拟纹理句柄时发生异常");
            error = ex.Message;
            return null;
        }
        finally
        {
            if (!ownershipTransferred)
            {
                try
                {
                    if (!textureAttached) kernelTexture->DecRef();
                }
                finally
                {
                    if (handle != null) handle->DecRef();
                }
            }
        }

        // Logging runs strictly after ownership has been committed so a logging failure cannot cause double release.
        try
        {
            log.Debug(
                $"[XIVCinema] Registered virtual texture handle=0x{(nint)handle:X} tex=0x{(nint)kernelTexture:X} path={virtualGamePath}");
        }
        catch
        {
            // Ignore non-fatal logging errors after successful commit.
        }

        return handle;
    }
}
