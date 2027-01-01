using System;
using System.Numerics;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using InteropGenerator.Runtime;
using XIVCinema.Core;
using SceneLight = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Light;
using RenderLight = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Light;

namespace XIVCinema.Native;

/// <summary>Three owned scene lights. Never adopts an existing map light or a GPose lighting slot.</summary>
internal sealed unsafe class ScreenLights(IGameInteropProvider interop, IPluginLog log) : IDisposable
{
    private delegate nint DestroyLight(SceneLight* light, byte free);
    private Hook<DestroyLight>? destructor;
    private readonly nint[] owned = new nint[3];
    private nint dtorAddress;
    private ScreenPose? lastPose;
    private float lastRange;
    private Emission filtered;
    private long last;
    private bool faulted;
    public float Strength { get; private set; }
    public string? Failure { get; private set; }
    public int Count
    {
        get { int n=0; for (var i=0;i<3;i++) if (Volatile.Read(ref owned[i])!=0) n++; return n; }
    }

    private nint OnDestroy(SceneLight* light, byte free)
    {
        for (var i = 0; i < owned.Length; i++)
            Interlocked.CompareExchange(ref owned[i], 0, (nint)light);
        return destructor!.OriginalDisposeSafe(light, free);
    }

    private SceneLight* New(int i)
    {
        if (sizeof(SceneLight) != 0xB0 || sizeof(RenderLight) != 0x130)
            throw new NotSupportedException("当前版本的光源结构不匹配。");
        var light = SceneLight.Create(LightShape.PointLight, default(CStringPointer));
        if (light == null) throw new InvalidOperationException("原生点光源创建失败。");
        bool attached = false;
        try
        {
            if (light->RenderLight == null || light->VirtualTable == null)
                throw new InvalidOperationException("原生点光源未就绪。");
            var address = *(nint*)light->VirtualTable;
            if (address == 0) throw new InvalidOperationException("原生光源缺少回收函数。");
            if (destructor == null)
            {
                dtorAddress = address;
                destructor = interop.HookFromAddress<DestroyLight>(address, OnDestroy);
                try { destructor.Enable(); }
                catch { destructor.Dispose(); destructor = null; throw; }
            }
            if (address != dtorAddress) throw new InvalidOperationException("光源类型与回收函数不匹配。");
            Volatile.Write(ref owned[i], (nint)light);
            attached = true;
            var emitter = light->RenderLight;
            emitter->LightShape = LightShape.PointLight;
            emitter->Transform = (Transform*)(&light->Position);
            emitter->LightFlags = LightFlags.SpecularHighlights;
            emitter->Intensity = 0;
            emitter->MaxRange = RenderLight.UnlimitedMaxRange;
            emitter->FalloffType = LightFalloffType.Quadratic;
            emitter->FalloffFactor = 1f;
            emitter->ShadowPlaneNear = .01f;
            emitter->ShadowPlaneFar = 18;
            light->Scale = Vector3.One;
            light->Rotation = Quaternion.Identity;
            light->IsVisible = true;
            return light;
        }
        finally
        {
            if (!attached && light->VirtualTable != null && *(nint*)light->VirtualTable != 0)
            {
                light->CleanupRender();
                light->Dtor(1);
            }
        }
    }

    public void Step(ScreenPose pose, Emission colors, long now, float day, float amount, float radius)
    {
        if (faulted) return;
        if (last != 0 && now - last < 65 && pose == lastPose && radius == lastRange) return;
        float dt = last == 0 ? .07f : (now - last) / 1000f;
        last = now;
        filtered = filtered.Smooth(colors, dt);
        Strength = Math.Clamp(day * amount, 0f, 2f);
        if (Strength <= .001f)
        {
            if (Count != 0) Clear();
            return;
        }
        try
        {
            for (int i = 0; i < owned.Length; i++)
            {
                var ptr = (SceneLight*)Volatile.Read(ref owned[i]);
                bool fresh = ptr == null;
                if (fresh) ptr = New(i);
                var light = ptr->RenderLight;
                if (light == null || (nint)ptr != Volatile.Read(ref owned[i]))
                    throw new InvalidOperationException("场景回收了点光源。");
                // HDR color with bounded energy; a cut to black does not leave a white halo.
                var source = filtered.Describe(pose, i, Strength, radius);
                light->Color = source.Color;
                light->Intensity = source.Intensity;
                if (fresh || lastPose != pose || lastRange != radius)
                {
                    light->Range = source.Radius;
                    ptr->Position = source.Position;
                    ptr->NotifyTransformChanged();
                    if (Volatile.Read(ref owned[i]) != (nint)ptr) continue;
                    ptr->UpdateTransforms(false);
                }
                if (Volatile.Read(ref owned[i]) == (nint)ptr) ptr->UpdateRender();
                if (Volatile.Read(ref owned[i]) == (nint)ptr) ptr->UpdateCulling();
                if (Volatile.Read(ref owned[i]) == (nint)ptr) ptr->UpdateMaterials();
            }
            lastPose = pose;
            lastRange = radius;
        }
        catch (Exception ex)
        {
            faulted = true;
            Failure = "屏幕灯已停用：" + ex.Message;
            log.Warning(ex, "XIVCinema: 动态灯初始化/更新失败，不影响银幕。");
            Clear();
        }
    }

    public void Clear()
    {
        for (int i = 0; i < owned.Length; i++)
        {
            var light = (SceneLight*)Volatile.Read(ref owned[i]);
            if (light == null) continue;
            try
            {
                light->IsVisible = false;
                light->CleanupRender();
                if (Interlocked.CompareExchange(ref owned[i],0,(nint)light) == (nint)light)
                    light->Dtor(1);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref owned[i],0,(nint)light);
                log.Warning(ex, "XIVCinema: 回收自有灯光失败。");
            }
        }
        filtered = default;
        Strength = 0;
        last = 0;
        lastPose = null;
    }

    public void Dispose()
    {
        Clear();
        destructor?.Dispose();
        destructor = null;
    }
}
