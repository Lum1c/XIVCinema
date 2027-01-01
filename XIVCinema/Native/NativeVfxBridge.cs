// SPDX-License-Identifier: GPL-3.0-only
// Adapted 2026-12-30 for XIVCinema (single textured, depth-tested screen).
// Source: https://github.com/SAD777A/PrismStage/blob/ef8797ad3e8127931c44056158826d95076924ec/src/PrismStage.Plugin/Native/NativeVfxBridge.cs
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using XIVCinema.Core;

namespace XIVCinema.Native;

/// <summary>
/// Manages the lifecycle of a single native static VfxObject instance on the framework main thread.
/// Hooks StaticVfxRemove so any engine-initiated teardown (zone unload, scene reset, or synchronous
/// re-entry inside Run/UpdateTransforms) immediately clears our tracked pointer and prevents UAF.
/// </summary>
internal sealed unsafe class NativeVfxBridge : IDisposable
{
    private const string WorldVfxPool = "Client.System.Scheduler.Instance.VfxObject";

    private const string StaticVfxRunSig = "E8 ?? ?? ?? ?? B0 02 EB 02";
    private const string StaticVfxRemoveSig =
        "40 53 48 83 EC 20 48 8B D9 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 28 33 D2 E8 ?? ?? ?? ?? 48 8B 8B ?? ?? ?? ?? 48 85 C9";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint StaticVfxRemoveDelegate(VfxObject* vfx);

    private readonly IPluginLog log;
    private readonly AvfxMemoryLoader memoryLoader;
    private readonly delegate* unmanaged<VfxObject*, float, uint, nint> staticVfxRun;
    private readonly Hook<StaticVfxRemoveDelegate>? staticVfxRemoveHook;

    private nint activeVfxAddr;
    private bool disposed;

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public bool HasActiveStage => Volatile.Read(ref activeVfxAddr) != 0;

    public NativeVfxBridge(
        ISigScanner sigScanner,
        IGameInteropProvider gameInterop,
        IPluginLog log)
    {
        this.log = log;
        memoryLoader = new AvfxMemoryLoader(sigScanner, log);
        if (!memoryLoader.IsAvailable)
        {
            UnavailableReason = memoryLoader.UnavailableReason;
            return;
        }

        bool hasRun = sigScanner.TryScanText(StaticVfxRunSig, out nint runAddr);
        bool hasRemove = sigScanner.TryScanText(StaticVfxRemoveSig, out nint removeAddr);

        if (!hasRun || !hasRemove)
        {
            UnavailableReason = $"静态 VFX 签名缺失 (run={hasRun}, remove={hasRemove})";
            log.Error($"[XIVCinema] {UnavailableReason}");
            return;
        }

        staticVfxRun = (delegate* unmanaged<VfxObject*, float, uint, nint>)runAddr;
        staticVfxRemoveHook = gameInterop.HookFromAddress<StaticVfxRemoveDelegate>(removeAddr, OnStaticVfxRemove);
        try { staticVfxRemoveHook.Enable(); }
        catch { staticVfxRemoveHook.Dispose(); throw; }

        IsAvailable = true;
        log.Debug($"[XIVCinema] NativeVfxBridge ready: run=0x{runAddr:X}, remove=0x{removeAddr:X}");
    }

    public bool SpawnOrReplace(
        byte[] avfxBytes,
        ScreenTransform transform,
        Vector4 color,
        bool isGPosing,
        out string? error)
    {
        error = null;
        if (disposed || !IsAvailable)
        {
            error = UnavailableReason ?? "原生 VFX 桥接不可用";
            return false;
        }

        // Register and parse the new in-memory AVFX BEFORE tearing down the active VfxObject,
        // so parse/setup failures leave the user's existing stage completely intact.
        string virtualPath = $"bgcommon/xivcinema/screen_{Guid.NewGuid():N}.avfx";
        ResourceHandle* handle = memoryLoader.Load(virtualPath, avfxBytes, out error);
        if (handle == null)
        {
            return false;
        }

        VfxObject* created = null;
        try
        {
            // Keep RemoveActive() inside the same try/finally so any exception still releases `handle`.
            RemoveActive();

            // In GPose, use an empty pool name (matching Brio's GPose StaticVfx path) so the world
            // scheduler does not isolate or suppress our VfxObject while GPose is active.
            string poolName = isGPosing ? string.Empty : WorldVfxPool;
            created = VfxObject.Create(virtualPath, poolName);
            // Track the instance before releasing our temporary AVFX reference. The removal
            // hook can clear it during that release, before the first transform is written.
            if (created != null) Volatile.Write(ref activeVfxAddr, (nint)created);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[XIVCinema] VfxObject.Create 抛出异常");
            error = ex.Message;
            created = null;
        }
        finally
        {
            // VfxObject holds its own reference on success; always release our temporary creation ref.
            handle->DecRef();
        }

        if (created == null)
        {
            error ??= "VfxObject.Create 返回空指针";
            return false;
        }

        nint createdAddr = (nint)created;
        if (Volatile.Read(ref activeVfxAddr) != createdAddr)
        {
            error = "银幕实例在创建阶段被游戏回收";
            return false;
        }

        // Clear WaitingToPlay flag (bit 3) so GPose paused/isolated frames can start immediately.
        created->SomeFlags &= 0xF7;
        created->OutlineColor = 0;
        WriteTransformAndColorFields(created, transform, color);

        // Kick initial VFX evaluation (matches Brio GPose StaticVfx lifecycle) and re-verify liveness.
        created->Update(0f);
        if (Volatile.Read(ref activeVfxAddr) != createdAddr)
        {
            error = "银幕实例在初始化阶段被游戏回收";
            return false;
        }

        staticVfxRun(created, 0f, 0xFFFFFFFF);
        if (Volatile.Read(ref activeVfxAddr) != createdAddr)
        {
            error = "银幕实例在启动阶段被游戏回收";
            return false;
        }

        if (!CommitTransformAndCulling(created, createdAddr))
        {
            error = "银幕实例在更新变换阶段被游戏回收";
            return false;
        }

        log.Debug($"[XIVCinema] Spawned world screen vfx=0x{createdAddr:X} (gpose={isGPosing})");
        return true;
    }

    public bool UpdateLive(ScreenTransform transform, Vector4 color)
    {
        if (disposed)
            return false;

        nint addr = Volatile.Read(ref activeVfxAddr);
        if (addr == 0)
            return false;

        var vfx = (VfxObject*)addr;
        WriteTransformAndColorFields(vfx, transform, color);
        return CommitTransformAndCulling(vfx, addr);
    }

    public void RemoveActive()
    {
        nint targetAddr = Interlocked.Exchange(ref activeVfxAddr, 0);
        if (targetAddr == 0)
            return;

        if (staticVfxRemoveHook != null)
        {
            staticVfxRemoveHook.OriginalDisposeSafe((VfxObject*)targetAddr);
        }
    }

    private static void WriteTransformAndColorFields(VfxObject* vfx, ScreenTransform transform, Vector4 color)
    {
        vfx->Position = transform.Position;
        vfx->Rotation = transform.Rotation;
        vfx->Scale = transform.Scale;
        vfx->Color = color;
    }

    private bool CommitTransformAndCulling(VfxObject* vfx, nint expectedAddr)
    {
        vfx->UpdateTransforms(true);
        if (Volatile.Read(ref activeVfxAddr) != expectedAddr)
            return false;

        vfx->NotifyTransformChanged();
        if (Volatile.Read(ref activeVfxAddr) != expectedAddr)
            return false;

        vfx->UpdateCulling();
        return Volatile.Read(ref activeVfxAddr) == expectedAddr;
    }

    private nint OnStaticVfxRemove(VfxObject* vfx)
    {
        if (vfx != null)
        {
            Interlocked.CompareExchange(ref activeVfxAddr, 0, (nint)vfx);
        }

        return staticVfxRemoveHook!.OriginalDisposeSafe(vfx);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        try
        {
            RemoveActive();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[XIVCinema] Dispose 阶段清理活动银幕失败");
        }

        if (staticVfxRemoveHook != null)
        {
            try
            {
                staticVfxRemoveHook.Disable();
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[XIVCinema] Disable StaticVfxRemoveHook 失败");
            }

            try
            {
                staticVfxRemoveHook.Dispose();
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[XIVCinema] Dispose StaticVfxRemoveHook 失败");
            }
        }
    }
}
