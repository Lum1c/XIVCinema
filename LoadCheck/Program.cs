using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Diagnostics;
using System.Security.Cryptography;

if(args.Length==0)throw new ArgumentException("Pass directory containing the release DLL");
var hooks=args.Length>1 ? Path.GetFullPath(args[1]) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"XIVLauncherCN","addon","Hooks","dev");
var target=Path.GetFullPath(args[0]);
var plugin=Path.Combine(target,"XIVCinema.dll");
var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(target,"XIVCinema.json"))).RootElement;
void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);}
Console.WriteLine("Load check only. No game object created; no game function called.");
Console.WriteLine("Plugin "+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(plugin))));
AssemblyLoadContext.Default.Resolving+=(_,n) =>
{
    foreach(var root in new[]{target,hooks})
    {
        var path=Path.Combine(root,n.Name+".dll");
        if(File.Exists(path))return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }
    return null;
};
var structs=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(hooks,"FFXIVClientStructs.dll"));
var dalamud=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(hooks,"Dalamud.dll"));
var pluginAsm=AssemblyLoadContext.Default.LoadFromAssemblyPath(plugin);
foreach(var a in new[]{structs,dalamud,pluginAsm})
    Console.WriteLine($"{a.GetName().Name}: {a.GetName().Version} ({FileVersionInfo.GetVersionInfo(a.Location).ProductVersion})");
Check(manifest.GetProperty("AssemblyVersion").GetString()==pluginAsm.GetName().Version!.ToString(),"Assembly version mismatch");
Check(manifest.GetProperty("DalamudApiLevel").GetInt32()==15&&dalamud.GetName().Version!.Major==15,"API level");
Check(manifest.GetProperty("InternalName").GetString()==pluginAsm.GetName().Name,"Name mismatch");
Check(pluginAsm.GetManifestResourceStream("XIVCinema.Player.js") is {Length:>1024},"Player missing");
var all=pluginAsm.GetTypes();
var iface=dalamud.GetType("Dalamud.Plugin.IDalamudPlugin",true)!;
var entry=all.Single(t=>iface.IsAssignableFrom(t));
var services=entry.GetProperties(BindingFlags.Public|BindingFlags.Static|BindingFlags.NonPublic).Where(x=>x.CustomAttributes.Any(a=>a.AttributeType.Name=="PluginServiceAttribute")).ToArray();
Console.WriteLine($"Entry={entry.FullName}, types={all.Length}, injected services={services.Length}");
Check(services.Length>=12&&services.All(s=>s.PropertyType.Assembly==dalamud),"Service injection references");
var lifecycle=services.Single(s=>s.PropertyType.Name=="IGameLifecycle").PropertyType;
Check(new[]{"DalamudUnloadingToken","GameShuttingDownToken"}.All(p=>lifecycle.GetProperty(p)?.PropertyType==typeof(CancellationToken)),
    "Game unload and shutdown notifications");
Check(pluginAsm.GetType("XIVCinema.Game.PartyChat",true)!.GetField("TestSink",BindingFlags.Instance|BindingFlags.NonPublic)==null,
    "No simulated sender in release");
var referenced=pluginAsm.GetReferencedAssemblies();
foreach(var reference in referenced)
{
    var actual=AssemblyLoadContext.Default.LoadFromAssemblyName(reference);
    if(actual.GetName().Name!.StartsWith("System."))continue;
    Console.WriteLine($"Dependency {reference.Name} {actual.GetName().Version}");
    Check(actual.GetName().Name==reference.Name,"Assembly resolution");
}
Check(File.Exists(Path.Combine(target,"WebView2Loader.dll")),"WebView2 x64 loader missing");
var structsToCheck=new Dictionary<string,int>
{
    {"System.Resource.Handle.ResourceHandle",0xb0},
    {"System.Resource.Handle.ApricotResourceHandle",0xc8},
    {"System.Resource.Handle.ApricotTextureResourceHandle",0xd0},
    {"Graphics.Scene.VfxObject",0x390},
    {"Graphics.Scene.Light",0xb0},
    {"Graphics.Render.Light",0x130},
    {"Graphics.Scene.CameraManager",0x130},
    {"Graphics.Scene.Camera",0x100}
};
int errors=0;
foreach(var (name,size) in structsToCheck)
{
    var ty=structs.GetType("FFXIVClientStructs.FFXIV.Client."+name,true)!;
    int actual=(int)typeof(Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(ty).Invoke(null,null)!;
    Console.WriteLine($"sizeof({name})=0x{actual:X} expected=0x{size:X}");
    if(actual!=size) errors++;
}
Check(errors==0,"Native layout mismatches");
int jits=0;
foreach(var type in all)
{
    if(type.ContainsGenericParameters)continue;
    var flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly;
    foreach(var m in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
    {
        if(m.ContainsGenericParameters||m.IsAbstract||m.GetMethodBody()==null) continue;
        try {RuntimeHelpers.PrepareMethod(m.MethodHandle);jits++;}
        catch(Exception e) { Console.WriteLine($"{type.Name}.{m.Name} JIT failure: "+e.Message);errors++; }
    }
}
Console.WriteLine($"Non-generic managed method bodies JIT-checked={jits}; errors={errors}");
Check(errors==0,"JIT failed");
var settings=pluginAsm.GetType("XIVCinema.Configuration",true)!;
var converted=JsonSerializer.Deserialize("""{"Version":1,"ScreenMode":0,"DebugNoDepth":true,"ScreenWorldWidth":9.5}""",settings)!;
settings.GetMethod("Sanitize")!.Invoke(converted,null);
Check((int)settings.GetProperty("Version")!.GetValue(converted)! == 4 && (float)settings.GetProperty("ScreenWorldWidth")!.GetValue(converted)! == 9.5f,"v1 migration");
var fromTwo=JsonSerializer.Deserialize("""{"Version":2,"Mirror":true,"Volume":0.35,"ScreenWorldWidth":9.5,"Near":2,"TargetFps":19,"LightPower":1.1}""",settings)!;
settings.GetMethod("Sanitize")!.Invoke(fromTwo,null);
T Read<T>(string name)=>(T)settings.GetProperty(name)!.GetValue(fromTwo)!;
Check(Read<int>("Version")==4 && Read<bool>("Mirror") && Read<float>("ScreenWorldWidth")==9.5f &&
    Read<float>("Near")==2 && Read<float>("Volume")==.35f && Read<float>("LightPower")==1.1f &&
    Read<int>("TargetFps")==19 && Read<bool>("RoomStereo") && !Read<bool>("UseWebPlayer") &&
    !Read<bool>("FullHD") && Read<float>("SpeakerWidth")==1,"v2 migration");
foreach(int fps in new[]{18,24,30})
{
    fromTwo=JsonSerializer.Deserialize("{\"Version\":3,\"FullHD\":true,\"UseWebPlayer\":true,\"TargetFps\":"+fps+"}",settings)!;
    settings.GetMethod("Sanitize")!.Invoke(fromTwo,null);
    Check(Read<int>("Version")==4 && Read<bool>("FullHD") && Read<bool>("UseWebPlayer") && Read<bool>("Danmaku") &&
        Read<bool>("FastFrames") && Read<int>("TargetFps")== (fps==18?18:60),"v3 migration");
    settings.GetProperty("TargetFps")!.SetValue(fromTwo,24);
    settings.GetMethod("Sanitize")!.Invoke(fromTwo,null);
    Check(Read<int>("TargetFps")==24,"new explicit frame cap persists");
}
fromTwo=JsonSerializer.Deserialize("""{"Version":4,"UseWebPlayer":true,"FullHD":true,"FastFrames":true,"TargetFps":30,"HideProtocol":false,"Danmaku":false}""",settings)!;
settings.GetMethod("Sanitize")!.Invoke(fromTwo,null);
Check(Read<bool>("FullHD") && Read<bool>("UseWebPlayer") && Read<bool>("FastFrames") && Read<int>("TargetFps")==30 &&
    !Read<bool>("HideProtocol") && !Read<bool>("Danmaku") && settings.GetProperty("Debug")==null,
    "v4 settings retained; debug never persisted");
Check(!settings.GetProperties().Any(p=>p.PropertyType==typeof(string)),"No persistent text/account fields in plugin configuration");
Check(pluginAsm.GetType("XIVCinema.Player.BrowserController",true)!.GetField("InstallAccountFixture",
    BindingFlags.Instance|BindingFlags.NonPublic)==null,"test offline fixture not shipped in game DLL");
Check(settings.GetProperty("DebugNoDepth")==null&&settings.GetProperty("ScreenMode")==null,"No HUD/no-depth fallback properties");
var native=pluginAsm.GetType("XIVCinema.Core.ScreenAvfx")!;
var avfx=(byte[])native.GetMethod("Build")!.Invoke(null,new object[]{"vfx/xivcinema/display_00000000000000000000000000000000.atex",false})!;
Console.WriteLine("Compiled DLL AVFX size="+avfx.Length+" sha256="+Convert.ToHexString(SHA256.HashData(avfx)));
Check(avfx.Length>5000,"AVFX missing");
Console.WriteLine("PASS load: manifest, plugin entry, lifecycle, services, static references, layout, JIT, v1/v2/v3/v4 config, embedded player and AVFX creation.");
