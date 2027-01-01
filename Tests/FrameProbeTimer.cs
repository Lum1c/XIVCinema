using System;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>A short test-only per-handle wait. Thread.Sleep(1) can cost a whole 15.6 ms tick,
/// biasing a 60 Hz delivery histogram. Do not change global timer resolution.</summary>
internal sealed class FrameProbeTimer : IDisposable
{
    private nint timer=CreateWaitableTimerExW(0,0,2,0x100002);
    public void Next()
    {
        long delta=-20000;
        if(timer!=0 && SetWaitableTimer(timer,ref delta,0,0,0,false))WaitForSingleObject(timer,16);
        else Thread.Sleep(1);
    }
    public void Dispose()
    {
        if(timer!=0){CloseHandle(timer);timer=0;}
    }
    [DllImport("kernel32.dll",ExactSpelling=true)] private static extern nint CreateWaitableTimerExW(nint attr,nint name,uint flags,uint access);
    [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(nint timer,ref long due,int period,nint callback,nint arg,bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint value,uint ms);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint value);
}