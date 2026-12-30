using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
namespace Jinc.Community;

public record Card(string Surface, string Text);
public record Manifest(string Id, string Name, string Version, string License, string Icon, Card[] Cards, int Api = 1);
public record Package(Manifest Plugin, string? PublicKey = null, string? Signature = null)
{
    [JsonIgnore] public string Author => PublicKey == null ? "unsigned" : Format.Hash(Convert.FromBase64String(PublicKey));
}
public record Catalog(int Revision, DateTimeOffset Expires, Package[] Entries, string[] Revoked);
public static partial class Format
{
    public static readonly string[] Channels = ["menu", "dock", "control", "widget", "settings"];
    public static readonly JsonSerializerOptions Options = new() { MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static T Decode<T>(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 });
        static void Check(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>();
                foreach (var prop in e.EnumerateObject()) { Require(names.Add(prop.Name), "重复字段"); Check(prop.Value); }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in e.EnumerateArray()) Check(item);
            }
        }
        Check(doc.RootElement);
        return JsonSerializer.Deserialize<T>(bytes, Options) ?? throw new InvalidDataException("空文件");
    }
    public static byte[] Bytes<T>(T obj) => JsonSerializer.SerializeToUtf8Bytes(obj, Options);
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    public static void Require(bool value, string reason) { if (!value) throw new InvalidDataException(reason); }
    private static bool Clean(string s, int max) => !string.IsNullOrWhiteSpace(s) && s.Length <= max && !ControlChars().IsMatch(s);
    public static bool ValidId(string id) => id != null && Identifier().IsMatch(id);
    public static Package Validate(Package pkg)
    {
        var m = pkg.Plugin;
        Require(m.Api == 1 && ValidId(m.Id) && Clean(m.Name, 48) && Clean(m.License, 96) && Clean(m.Icon, 4), "无效的 ID、名称、许可、图标或 API");
        Require(Version.TryParse(m.Version, out var v) && v.Build >= 0 && v.Revision == -1 && v.ToString() == m.Version, "版本需为 x.y.z");
        Require(m.Cards.Length is >= 1 and <= 5 && m.Cards.All(c => Channels.Contains(c.Surface) && Clean(c.Text, 64)) && m.Cards.Select(c => c.Surface).Distinct().Count() == m.Cards.Length, "不支持的权限、重复卡片或文字超长");
        if (pkg.PublicKey == null) { Require(pkg.Signature == null, "缺少公钥"); return pkg; }
        using var key = ECDsa.Create();
        byte[] pub = Convert.FromBase64String(pkg.PublicKey);
        key.ImportSubjectPublicKeyInfo(pub, out int used);
        Require(used == pub.Length && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7" && key.VerifyData(Bytes(m), Convert.FromBase64String(pkg.Signature!), HashAlgorithmName.SHA256), "开发者签名错误");
        return pkg;
    }
    public static Package Pack(Manifest m, ECDsa? developer = null) => Validate(developer == null ? new(m) : new(m, Convert.ToBase64String(developer.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(developer.SignData(Bytes(m), HashAlgorithmName.SHA256))));
    public static Package Read(byte[] bytes) { Require(bytes.Length <= 32768, "超过 32 KiB"); return Validate(Decode<Package>(bytes)); }
    public static byte[] Header(string magic, Version v, byte[] data)
    {
        byte[] b = new byte[data.Length + 142]; Encoding.ASCII.GetBytes(magic).CopyTo(b, 0);
        int i = 8; foreach (int x in new[] { v.Major, v.Minor, v.Build }) { BitConverter.GetBytes(checked((ushort)x)).CopyTo(b, i); i += 2; }
        SHA256.HashData(data).CopyTo(b, 14); data.CopyTo(b, 142); return b;
    }
    public static byte[] Review(Catalog c)
    {
        Require(c.Revision > 0 && c.Expires > DateTimeOffset.UtcNow && c.Entries.Length <= 256 && c.Revoked.All(ValidId), "审核目录版本、有效期或撤销项无效");
        var ids = c.Revoked.ToHashSet();
        foreach (var pkg in c.Entries) Require(Validate(pkg).PublicKey != null && ids.Add(pkg.Plugin.Id), "市场仅接受独立签名且 ID 唯一的插件");
        byte[] bytes = Header("JINC025C", new(0, 2, 5), Bytes(c)); Require(bytes.Length <= 1048576, "目录超过 1 MiB"); return bytes;
    }
    public static Catalog Verify(byte[] b, byte[] blob)
    {
        Require(b.Length is > 142 and <= 1048576 && b.AsSpan(0, 8).SequenceEqual("JINC025C"u8) && SHA256.HashData(b.AsSpan(142)).AsSpan().SequenceEqual(b.AsSpan(14, 32)), "目录损坏");
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = blob[8..40], Y = blob[40..72] } });
        Require(key.VerifyData(b.AsSpan(0, 78), b.AsSpan(78, 64), HashAlgorithmName.SHA256), "目录未经市场授权");
        var c = Decode<Catalog>(b[142..]); Review(c); return c;
    }

    [GeneratedRegex(@"\A(?!(?:jinc|vitro|fengjin|microsoft)\.)[a-z][a-z0-9-]{1,30}\.[a-z][a-z0-9-]{1,30}\z")]
    private static partial Regex Identifier();
    [GeneratedRegex(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")]
    private static partial Regex ControlChars();
}
