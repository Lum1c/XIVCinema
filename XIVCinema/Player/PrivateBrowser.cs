using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32.SafeHandles;

namespace XIVCinema.Player;

// Last-resort lifetime guard for *this newly created WebView2 browser only*.
// The game process owns the sole, non-inheritable handle to an unnamed job.
// No enumeration by process name, no taskkill and no access to profile data.
// Normal shutdown still mutes, stops and closes both controllers on their STA.
internal sealed class PrivateBrowser
{
    private const uint KillOnClose=0x2000;
    private const int ExtendedLimitInformation=9;
    private const uint Access=0x100000 /* synchronize */ | 0x1000 /* query limited */ |
                              0x100 /* set quota */ | 0x1 /* terminate: required for AssignProcessToJobObject */;
    private readonly SafeProcessHandle process;
    private readonly SafeFileHandle job;
    private readonly Lazy<Task> cleanup;

    private PrivateBrowser(SafeProcessHandle browser, SafeFileHandle ownedJob)
    {
        process=browser; job=ownedJob;
        cleanup=new Lazy<Task>(()=>Task.Run(Release),LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);

    public static long StartMark() { GetSystemTimeAsFileTime(out var t); return t; }

    public static PrivateBrowser? TryAttach(CoreWebView2Environment env, CoreWebView2 view,
        string folder, long notBefore, bool exclusive)
    {
        SafeProcessHandle? owned=null;
        SafeFileHandle? guard=null;
        try
        {
            if (!exclusive || !SameFolder(env.UserDataFolder,folder)) return null;
            var id=view.BrowserProcessId;
            if (id==0 || id==Environment.ProcessId) return null;
            owned=OpenProcess(Access,false,id);
            if (owned.IsInvalid || !GetProcessTimes(owned,out var created,out _,out _,out _) || created<notBefore)
                return null;
            var image=new char[1024];
            uint length=(uint)image.Length;
            if (!QueryFullProcessImageNameW(owned,0,image,ref length) ||
                !Path.GetFileName(new string(image,0,(int)length)).Equals("msedgewebview2.exe",StringComparison.OrdinalIgnoreCase))
                return null;

            // Pin the process handle BEFORE repeating both identity checks.
            if (view.BrowserProcessId!=id ||
                !env.GetProcessInfos().Any(p=>p.Kind==CoreWebView2ProcessKind.Browser && p.ProcessId==id) ||
                WaitForSingleObject(owned,0)!=258 /* WAIT_TIMEOUT */) return null;
            guard=CreateJobObjectW(0,0);
            var limits=new ExtendedLimits { Flags=KillOnClose };
            if (guard.IsInvalid || !SetInformationJobObject(guard,ExtendedLimitInformation,ref limits,
                (uint)Marshal.SizeOf<ExtendedLimits>()) || !AssignProcessToJobObject(guard,owned))
                return null;
            var result=new PrivateBrowser(owned,guard);
            guard=null; owned=null;
            return result;
        }
        catch (Exception) { return null; } // Restricted host jobs: use cooperative shutdown only.
        finally { guard?.Dispose(); owned?.Dispose(); }
    }

    // Never block a lifecycle cancellation callback or touch COM from a worker.
    // A wedged STA cannot prevent the deadline. OS process exit also drops the job.
    public Task StopSoon() => cleanup.Value;

    private void Release()
    {
        try { WaitForSingleObject(process,2500); }
        finally
        {
            job.Dispose();
            process.Dispose();
        }
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on Win64. All fields except
    // BasicLimitInformation.LimitFlags are zero; the SDK size is 144 bytes.
    [StructLayout(LayoutKind.Explicit,Size=144)]
    private struct ExtendedLimits { [FieldOffset(16)] public uint Flags; }
    [DllImport("kernel32.dll")] private static extern void GetSystemTimeAsFileTime(out long fileTime);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,[Out] char[] name,ref uint size);
    [DllImport("kernel32.dll",ExactSpelling=true)] private static extern SafeFileHandle CreateJobObjectW(nint attributes,nint name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(SafeFileHandle job,int type,ref ExtendedLimits value,uint length);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle target);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
}
