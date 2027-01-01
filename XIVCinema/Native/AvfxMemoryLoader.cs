// SPDX-License-Identifier: GPL-3.0-only
// Adapted 2026-12-30 for XIVCinema (single textured, depth-tested screen).
// Source: https://github.com/SAD777A/PrismStage/blob/ef8797ad3e8127931c44056158826d95076924ec/src/PrismStage.Plugin/Native/AvfxMemoryLoader.cs
using System;
using System.Runtime.InteropServices;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Vfx;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;

namespace XIVCinema.Native;

/// <summary>
/// Registers synthesized in-memory AVFX bytes directly with FFXIV's resource manager without touching disk
/// or hooking SqPack loaders. Main-thread only.
/// </summary>
internal sealed unsafe class AvfxMemoryLoader
{
    private const string ParseAvfxResourceSig =
        "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 ?? 48 ?? ?? ?? 48 ?? ?? ?? 49 ?? ?? 48 ?? ?? ?? 41 ?? ??";

    private const string AvfxSetupCompleteSig =
        "40 53 48 83 EC 20 48 8B D9 33 C9 8B C1 F0 0F C0 83 A9 00 00 00 3C 07 75 ?? F0 0F C0 8B A8 00 00 00 80 F9 03";

    private const string ApricotHandleVTableLeaSig =
        "33 FF 48 8D 05 ?? ?? ?? ?? 48 89 BB B0 00 00 00 48 89 BB B8 00 00 00 48 89 03 8D 4F 20 48 89 BB C0 00 00 00 E8 ?? ?? ?? ?? 48 85 C0 74 ?? 48 8B D3 48 8B C8 E8 ?? ?? ?? ?? 48 89 83 C0 00 00 00";

    // Offset inside ResourceHandle where SkipSqPackRead bit (0x80) is recorded by GetResourceAsync.
    private const int ResourceFlagsOffset = 0x6A;
    private const byte SkipSqPackReadFlag = 0x80;

    // Internal offsets on VfxResourceObject verified against 7.x client binary.
    private const int VfxResIsPreparedOffset = 0x0C;
    private const int VfxResParsedEffectOffset = 0x10;

    [StructLayout(LayoutKind.Explicit, Size = 0x28)]
    private struct ResourceLoadParameters
    {
        [FieldOffset(0x18)] public uint Priority;
        [FieldOffset(0x25)] public byte ListenerIndex;
        [FieldOffset(0x26)] public byte SkipSqPackRead;
    }

    private readonly IPluginLog log;
    private readonly delegate* unmanaged<VfxResourceObject*, byte*, uint, ResourceHandle*, byte> parseAvfx;
    private readonly delegate* unmanaged<ResourceHandle*, void> setupComplete;
    private readonly nint expectedVTable;

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }

    public AvfxMemoryLoader(ISigScanner sigScanner, IPluginLog log)
    {
        this.log = log;

        bool hasParse = sigScanner.TryScanText(ParseAvfxResourceSig, out nint parseAddr);
        bool hasSetup = sigScanner.TryScanText(AvfxSetupCompleteSig, out nint setupAddr);
        bool hasVTableSite = sigScanner.TryScanText(ApricotHandleVTableLeaSig, out nint vtableSiteAddr);

        if (!hasParse || !hasSetup || !hasVTableSite)
        {
            UnavailableReason =
                $"AVFX 内存加载签名缺失 (parse={hasParse}, setup={hasSetup}, vtable={hasVTableSite})";
            log.Error($"[XIVCinema] {UnavailableReason}");
            return;
        }

        // At match + 2: `48 8D 05 <rel32>` (lea rax, [rip + rel32]); next instruction is at match + 9.
        int disp32 = *(int*)(vtableSiteAddr + 5);
        expectedVTable = vtableSiteAddr + 9 + disp32;
        if (expectedVTable == 0)
        {
            UnavailableReason = "解析 ApricotResourceHandle 虚表地址失败";
            log.Error($"[XIVCinema] {UnavailableReason}");
            return;
        }

        parseAvfx = (delegate* unmanaged<VfxResourceObject*, byte*, uint, ResourceHandle*, byte>)parseAddr;
        setupComplete = (delegate* unmanaged<ResourceHandle*, void>)setupAddr;
        IsAvailable = true;
        log.Debug(
            $"[XIVCinema] AvfxMemoryLoader ready: parse=0x{parseAddr:X}, setup=0x{setupAddr:X}, vtbl=0x{expectedVTable:X}");
    }

    /// <summary>
    /// Registers an in-memory AVFX buffer under <paramref name="virtualGamePath"/>.
    /// Ownership of the single temporary reference is transferred to the caller ONLY on non-null return;
    /// every failure or exception path releases the temporary reference exactly once in finally.
    /// </summary>
    public ResourceHandle* Load(string virtualGamePath, byte[] avfxBytes, out string? error)
    {
        error = null;
        if (!IsAvailable)
        {
            error = UnavailableReason ?? "AVFX 内存加载器不可用";
            return null;
        }

        if (string.IsNullOrEmpty(virtualGamePath) || avfxBytes.Length == 0)
        {
            error = "无效的 AVFX 路径或空数据";
            return null;
        }

        ResourceHandle* handle = null;
        bool ownershipTransferred = false;
        try
        {
            var loadParams = new ResourceLoadParameters
            {
                Priority = 5,
                ListenerIndex = 0xFF,
                SkipSqPackRead = 1,
            };

            handle = ResourceHandle.GetAsync(virtualGamePath, (nint)(&loadParams));
            if (handle == null)
            {
                error = "ResourceHandle.GetAsync 返回空指针";
                return null;
            }

            nint actualVTable = *(nint*)handle;
            if (actualVTable != expectedVTable)
            {
                error = $"资源句柄虚表不匹配 (actual=0x{actualVTable:X}, expected=0x{expectedVTable:X})";
                return null;
            }

            byte flags = *((byte*)handle + ResourceFlagsOffset);
            if ((flags & SkipSqPackReadFlag) == 0 || handle->ReadState != 1 || handle->LoadState != 1)
            {
                error = $"资源句柄未进入预期等待态 (flags=0x{flags:X2}, read={handle->ReadState}, load={handle->LoadState})";
                return null;
            }

            if (handle->GetHandleSize() < (ulong)sizeof(ApricotResourceHandle))
            {
                error = "AVFX 资源句柄长度不符合当前版本，停止放映。";
                return null;
            }
            var apricot = (ApricotResourceHandle*)handle;
            var vfxRes = apricot->VfxResourceObject;
            if (vfxRes == null || vfxRes->ApricotResourceHandle != apricot)
            {
                error = "VfxResourceObject 未正确初始化";
                return null;
            }

            // Pin avfxBytes across both Parse and SetupComplete so GC cannot relocate the buffer
            // until GPU/engine resource setup has fully finished.
            fixed (byte* pData = avfxBytes)
            {
                byte parsedOk = parseAvfx(vfxRes, pData, (uint)avfxBytes.Length, handle);
                if (parsedOk == 0)
                {
                    error = "客户端解析内存 AVFX 数据失败";
                    return null;
                }

                nint parsedEffect = *(nint*)((byte*)vfxRes + VfxResParsedEffectOffset);
                if (parsedEffect == 0)
                {
                    error = "解析后的 AVFX 效果指针为空";
                    return null;
                }

                handle->LoadState = 7;
                setupComplete(handle);

                int isPrepared = *(int*)((byte*)vfxRes + VfxResIsPreparedOffset);
                if (isPrepared != 1)
                {
                    error = $"AVFX 渲染资源初始化未就绪 (isPrepared={isPrepared})";
                    return null;
                }
            }

            *((byte*)handle + ResourceFlagsOffset) &= unchecked((byte)~SkipSqPackReadFlag);
            handle->LastIOResult = 1;
            handle->ReadState = 2;
            ownershipTransferred = true;
            return handle;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[XIVCinema] 加载内存 AVFX 时发生异常");
            error = ex.Message;
            return null;
        }
        finally
        {
            if (!ownershipTransferred && handle != null)
            {
                handle->DecRef();
            }
        }
    }
}
