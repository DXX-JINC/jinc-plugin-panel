using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Jinc.Binary;

// A fresh job per attempt. The receiver cannot start children before assignment.
internal sealed class JobChild : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long PerProcess, PerJob;
        public uint Flags;
        public UIntPtr Min, Max;
        public uint ActiveLimit;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, Cols, Rows, Fill, Flags;
        public short Show, ReservedLength;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Handles
    {
        public IntPtr Process, Thread;
        public int Pid, Tid;
    }
    [DllImport("kernel32", SetLastError=true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attrs, IntPtr name);
    [DllImport("kernel32", SetLastError=true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref Limits limits, int size);
    [DllImport("kernel32", SetLastError=true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)]
    private static extern bool CreateProcessW(string exe, [In, Out] char[] line, IntPtr a, IntPtr b, bool inherit,
        uint flags, IntPtr env, string dir, ref Startup startup, out Handles handles);
    [DllImport("kernel32", SetLastError=true)]
    private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32")] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32")] private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32",SetLastError=true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int info, byte[] data, int size, IntPtr returned);

    private readonly SafeFileHandle job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
    private readonly AnonymousPipeServerStream input = new(PipeDirection.Out, HandleInheritability.Inheritable);
    private readonly AnonymousPipeServerStream output = new(PipeDirection.In, HandleInheritability.Inheritable);
    private Process? process;
    internal bool Exited => process == null || process.HasExited;
    internal int Pid => process!.Id;
    private readonly ManualResetEventSlim ready = new();
    private readonly AutoResetEvent alive = new(false);
    private Task? pump;

    private static string Quote(string s)
    {
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in s)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? 2 * slashes + 1 : slashes);
            slashes = 0;
            result.Append(c);
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    internal void Start(string exe, IEnumerable<string> arguments, string dir)
    {
        var limit = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (job.IsInvalid || !SetInformationJobObject(job,9,ref limit,Marshal.SizeOf<Limits>()))
            throw new Win32Exception();
        var si = new Startup
        {
            Size=Marshal.SizeOf<Startup>(), Flags=0x100,
            Input=input.ClientSafePipeHandle.DangerousGetHandle(),
            Output=output.ClientSafePipeHandle.DangerousGetHandle(),
            Error=output.ClientSafePipeHandle.DangerousGetHandle()
        };
        var line = (string.Join(" ", arguments.Prepend(exe).Select(Quote))+"\0").ToCharArray();
        if (!CreateProcessW(exe,line,IntPtr.Zero,IntPtr.Zero,true,0x08000004,
            IntPtr.Zero,dir,ref si,out var h)) throw new Win32Exception();
        try
        {
            if (!AssignProcessToJobObject(job,h.Process)) throw new Win32Exception();
            process=Process.GetProcessById(h.Pid);
            _ = process.Handle;
            input.DisposeLocalCopyOfClientHandle();
            output.DisposeLocalCopyOfClientHandle();
            if (ResumeThread(h.Thread)==uint.MaxValue) throw new Win32Exception();
        }
        catch { TerminateProcess(h.Process,1); throw; }
        finally { CloseHandle(h.Thread); CloseHandle(h.Process); }
        pump = Task.Run(Drain);
    }

    private void Drain()
    {
        // Bound line length and discard arbitrary output instead of writing it to host logs.
        var line = new StringBuilder();
        var buffer = new byte[512];
        int n;
        try
        {
            while ((n=output.Read(buffer))>0)
                for (int i=0;i<n;i++)
                {
                    char c=(char)buffer[i];
                    if (c=='\n')
                    {
                        if (line.ToString()=="JINC/1 READY") ready.Set();
                        if (line.ToString()=="JINC/1 OK") alive.Set();
                        line.Clear();
                    }
                    else if (c!='\r' && line.Length<64) line.Append(c);
                }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    internal bool Ready(int ms) => ready.Wait(ms);
    private bool Send(string command)
    {
        if (Exited) return false;
        try { return Task.Run(() => input.Write(Encoding.ASCII.GetBytes(command+"\n"))).Wait(500); }
        catch (AggregateException) { return false; }
    }
    internal bool Healthy()
    {
        alive.Reset();
        return Send("STATUS") && alive.WaitOne(1500) && !Exited;
    }

    internal bool Stop()
    {
        bool graceful = Exited || (Send("STOP") && process!.WaitForExit(2000));
        if (!TerminateJobObject(job,1)) throw new Win32Exception();
        byte[] counters = new byte[48];
        for (int i=0;i<100;i++)
        {
            if (!QueryInformationJobObject(job,1,counters,counters.Length,IntPtr.Zero)) throw new Win32Exception();
            if (BitConverter.ToUInt32(counters,40)==0) return graceful;
            Thread.Sleep(25);
        }
        throw new TimeoutException("子进程树未退出");
    }

    public void Dispose()
    {
        job.Dispose();
        process?.Dispose();
        input.Dispose();
        output.Dispose();
        if (pump==null || pump.Wait(300)) { ready.Dispose(); alive.Dispose(); }
    }
}

