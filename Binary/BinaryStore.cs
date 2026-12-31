using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jinc.Binary;

public sealed record Record(Installed Identity, string Name, string Publisher, bool Enabled, bool Removed = false);

public interface IResidentControl
{
    void Start(Record entry);
    void StopComponent(string id);
}

public sealed partial class BinaryStore
{
    private readonly string root;
    private readonly IResidentControl? host;
    internal string Root => root;
    public BinaryStore(string pluginRoot, IResidentControl? host = null)
    {
        root = Path.Combine(Path.GetFullPath(pluginRoot), "BinaryV1");
        this.host = host;
        Guard(root);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            RequireMarker(root);
    }

    private static void RequireMarker(string directory)
    {
        string file = Guard(Path.Combine(directory, ".jinc-binary-v1"));
        if (!File.Exists(file) || new FileInfo(file).Length != 1 || File.ReadAllText(file) != "1")
            throw new InvalidDataException("无法确认本地插件目录归属");
    }

    internal static string Managed(string directory)
    {
        Folder(directory);
        if (!Directory.EnumerateFileSystemEntries(directory).Any())
        {
            using var flag = new FileStream(Path.Combine(directory, ".jinc-binary-v1"), FileMode.CreateNew);
            flag.WriteByte(49);
        }
        RequireMarker(directory);
        return directory;
    }

    internal static string Guard(string path)
    {
        path = Path.GetFullPath(path);
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("拒绝访问链接或重解析点");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }

    internal static string Folder(string path)
    {
        Guard(path);
        Directory.CreateDirectory(path);
        return Guard(path);
    }

    internal static void Atomic(string path, Action<FileStream> write)
    {
        Folder(Path.GetDirectoryName(path)!);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try { write(f); f.Flush(true); }
            catch { f.Dispose(); File.Delete(tmp); throw; }
        }
        try { File.Move(tmp, Guard(path), true); }
        finally { File.Delete(tmp); }
    }

    private string Marker => Guard(Path.Combine(root, "developer.enabled"));
    public bool DeveloperMode => File.Exists(Marker) && new FileInfo(Marker).Length == 1 && File.ReadAllBytes(Marker) is [1];
    public void SetDeveloper(bool enabled)
    {
        using var mode = Lock("mode");
        if (enabled) { Atomic(Marker, s => s.WriteByte(1)); return; }
        File.Delete(Marker);
        List<Exception> errors = [];
        foreach (var entry in List().Where(x => x.Identity.Trust == LocalTrust.LocalUnsigned && x.Enabled))
        {
            try { Change(entry, entry with { Enabled = false }, null, null); }
            catch (Exception ex) { errors.Add(ex); }
        }
        if (errors.Count != 0) throw new AggregateException("已关闭开发者模式，部分停用操作需要重试", errors);
    }

    private FileStream Lock(string key)
    {
        Managed(root);
        string file = Path.Combine(Folder(Path.Combine(root, "Locks")), key + ".lock");
        try { return File.Open(Guard(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException("该插件正在操作，请稍后重试", ex); }
    }

    private string State(string id)
    {
        LocalPackage.CheckNames(id, "main");
        return Guard(Path.Combine(root, "Records", id + ".json"));
    }

    private string Bundle(Installed x)
    {
        LocalPackage.CheckNames(x.Id, x.DataId);
        if (!Pattern1().IsMatch(x.PackageHash)) throw new InvalidDataException("包摘要错误");
        return Guard(Path.Combine(root, "Packages", x.Id, x.PackageHash + ".jincbin"));
    }

    public string Data(Installed x)
    {
        LocalPackage.CheckNames(x.Id, x.DataId);
        return Folder(Path.Combine(Managed(Path.Combine(root, "Data", x.Id)), x.DataId));
    }

    private static Record Decode(string file, string id)
    {
        if (new FileInfo(Guard(file)).Length > 16384) throw new InvalidDataException("记录过大");
        var r = JsonSerializer.Deserialize<Record>(File.ReadAllBytes(file)) ?? throw new InvalidDataException();
        if (r.Identity.Id != id || (r.Removed && r.Enabled)) throw new InvalidDataException("安装记录损坏");
        LocalPackage.CheckNames(id, r.Identity.DataId);
        return r;
    }

    public Record? Find(string id)
    {
        string path = State(id);
        return File.Exists(path) ? Decode(path, id) : null;
    }

    public IEnumerable<Record> List()
    {
        string folder = Guard(Path.Combine(root, "Records"));
        if (!Directory.Exists(folder)) yield break;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
        {
            Record? r;
            try { r = Find(Path.GetFileNameWithoutExtension(file)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { continue; }
            if (r != null) yield return r;
        }
    }

    public LocalPackage Verified(Record r)
    {
        if (!r.Enabled || r.Removed || Find(r.Identity.Id) != r) throw new InvalidOperationException("插件已停用或已变化");
        var pkg = LocalPackage.InspectFile(Bundle(r.Identity), DeveloperMode);
        if (pkg.Identity != r.Identity || pkg.Info.Name != r.Name || pkg.Info.Publisher != r.Publisher)
            throw new InvalidDataException("插件和安装记录不一致");
        return pkg;
    }

    public void Install(LocalPackage pkg, string confirmedHash, bool warningAccepted, Action<LocalPackage>? validatePage = null)
    {
        string id = pkg.Info.Id;
        var previous = Find(id);
        if (previous?.Removed == true && (previous.Identity.Fingerprint != pkg.Identity.Fingerprint ||
            previous.Identity.Trust != pkg.Identity.Trust || previous.Identity.DataId != pkg.Identity.DataId))
            throw new InvalidOperationException("作者或数据标识变化，请先备份并清除旧配置");
        pkg.CheckInstall(previous?.Removed == true ? null : previous?.Identity, DeveloperMode, true, confirmedHash, warningAccepted);
        bool enable = previous == null || previous.Removed || previous.Enabled;
        Change(previous, new(pkg.Identity, pkg.Info.Name, pkg.Info.Publisher, enable), pkg, validatePage);
    }

    public void Enable(Record current, bool enabled, Action<LocalPackage>? validatePage = null)
    {
        if (current.Removed) throw new InvalidOperationException("插件已卸载");
        Change(current, current with { Enabled = enabled }, null, validatePage);
    }

    public void Uninstall(Record current, bool removeData = false)
    {
        Change(current, removeData ? null : current with { Removed = true, Enabled = false }, null, null);
    }

    private void Write(string id, Record? next)
    {
        if (next == null) File.Delete(State(id));
        else Atomic(State(id), s => JsonSerializer.Serialize(s, next));
    }

    private void Change(Record? before, Record? next, LocalPackage? candidate, Action<LocalPackage>? validatePage)
    {
        string id = (before ?? next!).Identity.Id;
        using var gate = Lock(id);
        if (Find(id) != before) throw new IOException("状态已变化，请刷新列表");
        bool resident = (next ?? before!).Identity.Kind == "resident";
        if (resident && host == null) throw new InvalidOperationException("常驻宿主未连接");
        if (next?.Enabled == true && next.Identity.Trust == LocalTrust.LocalUnsigned && !DeveloperMode)
            throw new InvalidOperationException("请先开启开发者模式");
        string journal = State(id) + ".pending";
        if (File.Exists(journal)) throw new IOException("存在中断的操作，请先恢复");
        if (next == null)
        {
            var data = Guard(Path.Combine(root, "Data", id));
            if (Directory.Exists(data)) RequireMarker(data);
        }
        if (candidate?.Identity.Trust == LocalTrust.LocalUnsigned && !DeveloperMode)
            throw new InvalidOperationException("开发者模式已关闭");
        Atomic(journal, s => JsonSerializer.Serialize(s, before));
        bool switching = false;
        try
        {
            if (candidate != null)
            {
                var path = Bundle(candidate.Identity);
                Atomic(path, candidate.SaveTo);
                if (LocalPackage.InspectFile(path, DeveloperMode).Identity != candidate.Identity)
                    throw new InvalidDataException("暂存验证失败");
                if (!resident && next?.Enabled == false)
                    (validatePage ?? throw new InvalidOperationException("缺少设置页校验入口"))(candidate);
            }
            switching = true;
            if (resident && before != null)
            {
                host!.StopComponent(id);
                ClearRun(Path.Combine(root, "Run", id));
            }
            Write(id, next);
            if (next?.Enabled == true)
            {
                var verified = Verified(next);
                if (resident) host!.Start(next);
                else if (validatePage != null) validatePage(verified);
                else throw new InvalidOperationException("缺少设置页校验入口");
            }
            File.Delete(journal);
        }
        catch (Exception error)
        {
            try
            {
                if (switching && resident) host!.StopComponent(id);
                if (switching) Write(id, before);
                if (switching && resident && before?.Enabled == true && (before.Identity.Trust == LocalTrust.LocalPublisher || DeveloperMode))
                    host!.Start(before);
                File.Delete(journal);
                if (candidate != null && candidate.Identity != before?.Identity) File.Delete(Bundle(candidate.Identity));
            }
            catch (Exception rollback) { throw new AggregateException("操作失败，恢复未完成", error, rollback); }
            throw;
        }
        if (before != null && (next == null || next.Removed || next.Identity != before.Identity))
            File.Delete(Bundle(before.Identity));
        if (next == null)
        {
            string data = Path.Combine(root, "Data", id);
            if (Directory.Exists(Guard(data))) { RequireMarker(data); RemoveOwnedTree(data); }
            var log = Guard(Path.Combine(root, "Logs", id, "host.log"));
            if (File.Exists(log)) File.Delete(log);
            foreach (var area in new[] { "Logs", "Packages" })
            {
                var dir = Guard(Path.Combine(root, area, id));
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
        }
    }

    public void Recover()
    {
        var records = Guard(Path.Combine(root, "Records"));
        if (!Directory.Exists(records)) return;
        foreach (string file in Directory.EnumerateFiles(records, "*.json.pending"))
        {
            string id = Path.GetFileName(file)[..^13];
            if (file != State(id) + ".pending") throw new InvalidDataException();
            using var gate = Lock(id);
            if (!File.Exists(Guard(file))) continue;
            if (new FileInfo(file).Length > 16384) throw new InvalidDataException("恢复记录过大");
            var abandoned = Find(id);
            string raw = File.ReadAllText(Guard(file));
            var old = raw.Trim() == "null" ? null : Decode(file, id);
            host?.StopComponent(id);
            Write(id, old);
            File.Delete(file);
            if (abandoned != null && abandoned.Identity != old?.Identity) File.Delete(Bundle(abandoned.Identity));
        }
    }

    internal static void ClearRun(string path)
    {
        if (!Directory.Exists(Guard(path))) return;
        if (Directory.EnumerateFileSystemEntries(path).Any()) RequireMarker(path);
        RemoveOwnedTree(path);
    }

    private static void RemoveOwnedTree(string path)
    {
        if (!Directory.Exists(Guard(path))) return;
        foreach (string child in Directory.EnumerateFileSystemEntries(path).OrderBy(f => Path.GetFileName(f)==".jinc-binary-v1"))
        {
            if (Directory.Exists(Guard(child))) RemoveOwnedTree(child);
            else File.Delete(child);
        }
        Directory.Delete(path, false);
    }
    [GeneratedRegex(@"\A[A-F0-9]{64}\z")]
    private static partial Regex Pattern1();
}
