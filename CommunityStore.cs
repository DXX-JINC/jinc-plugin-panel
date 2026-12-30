using System.Text;
using Jinc.Community;
namespace Jinc.Settings;

internal sealed record LocalCard(Package Current, Package? Previous, bool Enabled, string[] Allowed, bool Removed = false);
internal sealed record CardState(Dictionary<string, LocalCard> Items, byte[]? Feed = null);
internal sealed class CommunityStore
{
    private readonly string _dir;
    private readonly string _path;
    private readonly string _stamp;
    internal CardState State;
    internal Catalog? Market;
    internal static byte[] ReadFile(string filePath, int max)
    {
        using var file = File.OpenRead(filePath);
        Format.Require(file.Length > 0 && file.Length <= max, "文件大小不符合要求");
        byte[] b = new byte[file.Length]; file.ReadExactly(b); return b;
    }
    private static void Safe(string directory)
    {
        for (DirectoryInfo? i = new(directory); i != null; i = i.Parent)
            if (i.Exists) Format.Require(!i.Attributes.HasFlag(FileAttributes.ReparsePoint), "社区目录不支持链接");
    }
    internal CommunityStore(string root)
    {
        _dir = Path.Combine(root, "Community"); _path = Path.Combine(_dir, "state-v1.json");
        Safe(_dir);
        byte[] data = File.Exists(_path) ? ReadFile(_path, 4194304) : [];
        _stamp = Format.Hash(data);
        State = data.Length == 0 ? new([]) : Format.Decode<CardState>(data);
        foreach (var (id, row) in State.Items)
        {
            Format.Require(Format.Validate(row.Current).Plugin.Id == id, "ID 不一致");
            if (row.Previous != null) Format.Require(Format.Validate(row.Previous).Plugin.Id == id && row.Previous.Author == row.Current.Author, "回退包不匹配");
        }
        if (State.Feed != null)
        {
            try { Market = Format.Verify(State.Feed, Convert.FromBase64String(PluginKey.Blob)); }
            catch (InvalidDataException) { Market = null; }
        }
    }
    internal void Accept(byte[] b)
    {
        var c = Format.Verify(b, Convert.FromBase64String(PluginKey.Blob));
        if (State.Feed != null)
        {
            int revision = Format.Decode<Catalog>(State.Feed[142..]).Revision;
            Format.Require(c.Revision > revision || b.SequenceEqual(State.Feed), "目录版本过旧或冲突");
        }
        State = State with { Feed = b }; Market = c;
        foreach (string id in c.Revoked) if (State.Items.TryGetValue(id, out var row)) State.Items[id] = row with { Enabled = false };
        Save();
    }
    internal void Install(Package pkg, string[] allowed)
    {
        var m = Format.Validate(pkg).Plugin;
        State.Items.TryGetValue(m.Id, out var old);
        Format.Require(old == null || old.Current.Author == pkg.Author, "发布者不同，请先核实来源");
        Format.Require(old == null || old.Removed || Version.Parse(m.Version) > Version.Parse(old.Current.Plugin.Version), "需更高版本");
        Format.Require(allowed.All(a => m.Cards.Any(c => c.Surface == a)), "权限无效");
        State.Items[m.Id] = new(pkg, old?.Removed == true ? null : old?.Current, old == null || old.Removed || old.Enabled, allowed);
        Save();
    }
    internal void Save()
    {
        Safe(_dir); Directory.CreateDirectory(_dir); Safe(_dir);
        using var guard = new Mutex(false, @"Local\JincCommunityWriterV1");
        try { Format.Require(guard.WaitOne(0), "正在写入，请稍后刷新"); } catch (AbandonedMutexException) { }
        try
        {
            Format.Require(_stamp == Format.Hash(File.Exists(_path) ? ReadFile(_path, 4194304) : []), "列表已变化，请刷新");
            byte[] bytes = Format.Bytes(State); Format.Require(bytes.Length <= 4194304, "已达到社区容量上限");
            string[] revoked = State.Feed == null ? [] : Format.Decode<Catalog>(State.Feed[142..]).Revoked;
            foreach (var (id, r) in State.Items) Format.Require(!r.Enabled || !revoked.Contains(id), "该插件已被撤销");
            void Write(string dest, byte[] content)
            {
                string tmp = Path.Combine(_dir, Guid.NewGuid() + ".tmp");
                try
                {
                    using (var f = new FileStream(tmp, FileMode.CreateNew)) { f.Write(content); f.Flush(true); }
                    File.Move(tmp, dest, true);
                }
                finally { File.Delete(tmp); }
            }
            var old = new Dictionary<string, byte[]>();
            try
            {
                foreach (string surface in Format.Channels)
                {
                    var cards = State.Items.Values.Where(i => !i.Removed && i.Enabled && i.Allowed.Contains(surface)).SelectMany(i => i.Current.Plugin.Cards).Where(c => c.Surface == surface).Select(c => c.Text);
                    string text = string.Join(" · ", cards);
                    Format.Require(text.Length <= 160, "该位置文字超过 160 字，请先关闭部分卡片");
                    string file = Path.Combine(_dir, surface + ".txt");
                    if (File.Exists(file))
                    {
                        Format.Require(!File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) && new FileInfo(file).Length <= 320, "显示文件异常");
                        old[file] = File.ReadAllBytes(file);
                    }
                    else
                    {
                        old[file] = [];
                    }

                    Write(file, Encoding.Unicode.GetBytes(text));
                }
                Write(_path, bytes);
            }
            catch { foreach (var pair in old) Write(pair.Key, pair.Value); throw; }
        }
        finally { guard.ReleaseMutex(); }
    }
}
