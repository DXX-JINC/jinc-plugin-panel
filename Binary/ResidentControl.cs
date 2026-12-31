using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.Versioning;
using System.Text;
using System.Globalization;

namespace Jinc.Binary;

[SupportedOSPlatform("windows")]
public sealed class ResidentControl : IResidentControl
{
    private readonly BinaryStore store;
    private static readonly string[] Locations = ["../..", "..", "."];
    private readonly string core;


    public ResidentControl(string pluginRoot, string? ownerExecutable = null)
    {

        store = new BinaryStore(pluginRoot, this);
        var baseDir = AppContext.BaseDirectory;
        core = ownerExecutable ?? Locations
            .Select(dir => Path.GetFullPath(Path.Combine(baseDir, dir, "Jinc.exe")))
            .FirstOrDefault(File.Exists) ?? "";
    }

    private static void CheckUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("本地二进制插件只允许普通用户运行");
    }

    private string Token(string id)
    {
        LocalPackage.CheckNames(id,"main");
        return @"Local\Jinc.Component." + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(store.Root.ToUpperInvariant() + "|" + id)));
    }

    private static EventWaitHandle Signal(string name) =>
        new(false, EventResetMode.ManualReset, name);
    private static bool Signalled(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var h)) return false;
        using (h) return h.WaitOne(0);
    }

    private string LogFolder(string id) => Path.Combine(store.Root, "Logs", id);
    private void Log(string id, string message)
    {
        try
        {
            var file = BinaryStore.Guard(Path.Combine(BinaryStore.Folder(LogFolder(id)), "host.log"));
            string line = DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" "+message+Environment.NewLine;
            var last = File.Exists(file) ? new FileInfo(file).Length : 0;
            var previous = last is > 0 and < 65536 ? File.ReadAllText(file) : "";
            BinaryStore.Atomic(file, f=>f.Write(Encoding.UTF8.GetBytes(previous+line)));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public string Status(string id)
    {
        string token = Token(id);
        if (Signalled(token+".ready")) return "运行中";
        if (Signalled(token+".running")) return "启动或重试中";
        var file = BinaryStore.Guard(Path.Combine(LogFolder(id), "host.log"));
        if (!File.Exists(file) || new FileInfo(file).Length > 70000) return "未运行";
        return "已停止 · "+File.ReadLines(file).LastOrDefault();
    }

    private bool Matches(Process process)
    {
        try
        {
            return !process.HasExited && process.SessionId == Process.GetCurrentProcess().SessionId &&
                !string.IsNullOrEmpty(core) && string.Equals(process.MainModule?.FileName,core,StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    private int Owner()
    {
        if (string.IsNullOrEmpty(core)) throw new IOException("未找到当前桌面程序");
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(core));
        try
        {
            return candidates.Where(Matches).OrderBy(p=>p.StartTime).FirstOrDefault()?.Id ??
                throw new InvalidOperationException("请先启动 jinc 桌面");
        }
        finally { foreach (var p in candidates) p.Dispose(); }
    }

    public void Start(Record entry) => StartFor(entry, Owner());

    public void StartFor(Record entry, int owner)
    {
        CheckUser();
        string token = Token(entry.Identity.Id);
        if (Signalled(token+".running")) throw new IOException("已有该 ID 的常驻实例");
        using var ready = Signal(token+".ready");
        ready.Reset();
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory
        };
        info.ArgumentList.Add("--binary-agent");
        info.ArgumentList.Add(owner.ToString(CultureInfo.InvariantCulture));
        info.ArgumentList.Add(entry.Identity.Id);
        info.ArgumentList.Add(entry.Identity.PackageHash);
        using var worker = Process.Start(info) ?? throw new IOException("无法启动常驻宿主");
        for (int i=0; i<140; i++)
        {
            if (worker.HasExited) throw new IOException("组件未通过启动自检 · "+Status(entry.Identity.Id));
            if (ready.WaitOne(100)) return;
        }
        try { StopComponent(entry.Identity.Id); }
        finally
        {
            if (!worker.WaitForExit(1500)) { worker.Kill(); worker.WaitForExit(3000); }
        }
        throw new TimeoutException("常驻组件启动超时");
    }

    public void StopComponent(string id)
    {
        var token = Token(id);
        if (!EventWaitHandle.TryOpenExisting(token+".stop",out var stop)) return;
        using (stop) stop.Set();
        for (int i=0; i<120; i++)
        {
            if (!Signalled(token+".running")) return;
            Thread.Sleep(100);
        }
        throw new TimeoutException("组件未释放运行锁，已停止替换");
    }

    public int Dispatch(string[] args)
    {
        CheckUser();
        if (args.Length is not (2 or 4) || !int.TryParse(args[1],out var pid)) return 2;
        using var owner = Process.GetProcessById(pid);
        if (!Matches(owner)) return 3;
        if (args.Length==2 && args[0]=="--binary-restore")
        {
            store.Recover();
            foreach (var r in store.List().Where(r=>r.Enabled && r.Identity.Kind=="resident"))
            {
                if (owner.HasExited) break;
                try { StartFor(r, pid); }
                catch (Exception e) { Log(r.Identity.Id,"自动恢复失败 "+e.GetType().Name); }
            }
            return 0;
        }
        if (args.Length!=4 || args[0]!="--binary-agent") return 4;
        return Run(owner,args[2],args[3]);
    }

    private int Run(Process owner,string id,string digest)
    {
        string token = Token(id);
        using var mutex = new Mutex(false,token+".single");
        try { if (!mutex.WaitOne(0)) return 5; } catch (AbandonedMutexException) { }
        using var stop = Signal(token+".stop");
        using var running = Signal(token+".running");
        using var ready = Signal(token+".ready");
        using var maintenance = Signal(@"Local\Jinc.Host.Stop."+Environment.ProcessId);
        stop.Reset();
        running.Set();
        try
        {
            var record = store.Find(id);
            if (record==null || record.Identity.PackageHash!=digest || record.Identity.Kind!="resident") return 6;
            bool Stopping() => owner.HasExited || stop.WaitOne(0) || maintenance.WaitOne(0)
                || (record.Identity.Trust==LocalTrust.LocalUnsigned && !store.DeveloperMode);
            var pkg=store.Verified(record);
            string data=store.Data(record.Identity);
            string folder=Path.Combine(store.Root,"Run",id);
            BinaryStore.ClearRun(folder);
            BinaryStore.Managed(folder);
            try
            {
                for (int i=0;i<pkg.Info.Files.Length;i++)
                {
                    var file=pkg.Info.Files[i];
                    using var dest=new FileStream(Path.Combine(folder,file.Name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    pkg.CopyPayload(i,dest);
                }
                string exe=BinaryStore.Guard(Path.Combine(folder,pkg.Info.Entry));
                var args=pkg.Info.Arguments.Concat(["--jinc-id",id,"--jinc-data",data]).ToArray();
                for (int attempt=0;attempt<3 && !Stopping();attempt++)
                {
                    if (store.Find(id)!=record) return 7;
                    foreach(var file in pkg.Info.Files)
                    {
                        using var bytes=File.OpenRead(BinaryStore.Guard(Path.Combine(folder,file.Name)));
                        if (bytes.Length!=file.Size || Convert.ToHexString(SHA256.HashData(bytes))!=file.Sha256)
                            throw new InvalidDataException("组件文件已变化");
                    }
                    using var child=new JobChild();
                    child.Start(exe,args,folder);
                    Log(id,"启动 PID "+child.Pid+" 尝试 "+(attempt+1));
                    bool ok=false;
                    for(int i=0;i<50 && !Stopping() && !child.Exited;i++)
                        if(child.Ready(100)) { ok=child.Healthy(); break; }
                    if (!ok)
                    {
                        child.Stop();
                        Log(id,"启动自检失败");
                        return 8;
                    }
                    ready.Set();
                    int tick=0;
                    while(!Stopping() && !child.Exited)
                    {
                        if (++tick%100==0 && !child.Healthy()) break;
                        stop.WaitOne(100);
                    }
                    ready.Reset();
                    bool graceful=child.Stop();
                    if (Stopping())
                    {
                        Log(id,graceful ? "正常停止" : "响应超时，已结束进程树");
                        return 0;
                    }
                    Log(id,"异常退出或健康检查失败");
                    stop.WaitOne(300*(attempt+1));
                }
                if (!Stopping()) Log(id,"已达到三次启动上限");
                return 9;
            }
            finally { BinaryStore.ClearRun(folder); }
        }
        catch (Exception ex) { Log(id,"宿主错误 "+ex.GetType().Name); return 10; }
        finally
        {
            ready.Reset();
            running.Reset();
            mutex.ReleaseMutex();
        }
    }
}

