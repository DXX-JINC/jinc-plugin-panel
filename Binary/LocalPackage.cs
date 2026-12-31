using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Jinc.Binary;

// Official packages are intentionally outside this type system.
public enum LocalTrust { LocalPublisher = 1, LocalUnsigned = 2 }
public sealed record PayloadFile(string Name, int Size, string Sha256);
public sealed record Manifest(string Id, string Name, string Version, string Kind, string Entry,
    string? EntryType, ImmutableArray<string> Arguments, string Publisher, string? PublicKey,
    int Api, string DataId, string Start, string Stop, ImmutableArray<PayloadFile> Files);

public sealed record Installed(string Id, string Kind, string Version, LocalTrust Trust,
    string? Fingerprint, string PackageHash, string DataId);

public sealed partial class LocalPackage
{
    public const int MaxBytes = 128 * 1024 * 1024;
    public const int MaxManifest = 65536;
    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 6
    };
    private readonly byte[] _snapshot;
    public Manifest Info { get; }
    public Installed Identity { get; }

    private LocalPackage(byte[] snapshot, Manifest m, string? fingerprint)
    {
        _snapshot = snapshot;
        Info = m;
        Identity = new(m.Id, m.Kind, m.Version,
            fingerprint is null ? LocalTrust.LocalUnsigned : LocalTrust.LocalPublisher,
            fingerprint, Digest(snapshot), m.DataId);
    }

    private static string Digest(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));
    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    public static LocalPackage InspectFile(string path, bool developerMode = false)
    {
        string full = Path.GetFullPath(path);
        Require(Path.GetExtension(full).Equals(".jincbin", StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(@"\\", StringComparison.Ordinal)
            && !full[Path.GetPathRoot(full)!.Length..].Contains(':'), "请选择本地 .jincbin 文件");
        for (FileSystemInfo? current = new FileInfo(full); current != null;
            current = current is FileInfo file ? file.Directory : ((DirectoryInfo)current).Parent)
        {
            Require(!current.Attributes.HasFlag(FileAttributes.ReparsePoint), "不接受链接或重解析点");
        }
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Inspect(stream, developerMode);
    }

    internal static LocalPackage Inspect(Stream input, bool developerMode = false)
    {
        // Read a bounded snapshot once. Never reopen the original path after validation.
        Require(input.CanRead && input.CanSeek && input.Position == 0, "需要完整的可定位文件");
        long length = input.Length;
        Require(length is > 76 and <= MaxBytes, "包长度无效");
        byte[] data = new byte[(int)length];
        input.ReadExactly(data);
        Require(input.ReadByte() == -1, "文件在读取时发生变化");
        Require(data.AsSpan(0, 8).SequenceEqual("JINCBIN1"u8), "不是本地二进制插件");
        int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8, 4));
        Require(size is > 0 and <= MaxManifest && 76 + size < data.Length, "清单长度无效");
        Manifest m;
        try
        {
            m = JsonSerializer.Deserialize<Manifest>(data.AsSpan(12, size), Strict)
                ?? throw new InvalidDataException("缺少清单");
        }
        catch (JsonException ex) { throw new InvalidDataException("清单格式无效", ex); }
        ValidateManifest(m);
        var fingerprint = VerifyAuthor(m.PublicKey, data.AsSpan(0, 12 + size), data.AsSpan(12 + size, 64), developerMode);
        int offset = 76 + size;
        int entry = -1, entryLength = 0;
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var file in m.Files)
        {
            if (file is null) throw new InvalidDataException("文件项为空");
            Require(SafeFile(file.Name) && names.Add(file.Name), "不安全或重复的文件名");
            Require(file.Size is > 0 and <= 33554432 && file.Size <= data.Length - offset, "文件长度无效");
            Require(file.Sha256 == Digest(data.AsSpan(offset, file.Size)), "文件哈希不匹配");
            if (file.Name == m.Entry) { entry = offset; entryLength = file.Size; }
            offset += file.Size;
        }
        Require(offset == data.Length && entry >= 0, "尾部多余数据或入口不存在");
        CheckEntry(data, entry, entryLength, m);
        return new LocalPackage(data, m, fingerprint);
    }

    private static string? VerifyAuthor(string? spki, ReadOnlySpan<byte> signed,
        ReadOnlySpan<byte> signature, bool developerMode)
    {
        if (spki is null)
        {
            Require(!signature.ContainsAnyExcept((byte)0), "无公钥却包含签名");
            Require(developerMode, "仅开发者模式允许未签名二进制包");
            return null;
        }
        try
        {
            Require(spki.Length == 124, "作者公钥长度无效");
            byte[] bytes = Convert.FromBase64String(spki);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(bytes, out int read);
            Require(read == bytes.Length && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7"
                && Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) == spki, "需要标准 P-256 公钥");
            Require(key.VerifyData(signed, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation), "作者签名错误");
            return Digest(bytes);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        { throw new InvalidDataException("作者公钥或签名无效", ex); }
    }

    private static bool Label(string? s, int limit) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= limit && !Pattern1().IsMatch(s);

    private static bool Reserved(string s) =>
        Pattern2().IsMatch(s);
    internal static bool SafeFile(string name) =>
        Pattern3().IsMatch(name)
        && !Reserved(name.Split('.')[0]) && !name.Contains("..", StringComparison.Ordinal);

    internal static void CheckNames(string id, string dataId)
    {
        Require(Pattern4().IsMatch(id)
            && !Reserved(id.Split('.')[0]), "无效或保留的插件 ID");
        Require(Pattern5().IsMatch(dataId) && !Reserved(dataId), "无效数据标识");
    }

    internal void SaveTo(Stream destination) => destination.Write(_snapshot);

    private static void ValidateManifest(Manifest m)
    {
        Require(m.Api == 1, "不兼容的 API");
        CheckNames(m.Id, m.DataId);
        Require(Label(m.Name, 64) && Label(m.Publisher, 64), "名称或作者无效");
        Require(Version.TryParse(m.Version, out var v) && v.Build >= 0 && v.Revision < 0
            && v.ToString() == m.Version, "版本必须为 x.y.z");
        Require(!m.Files.IsDefaultOrEmpty && m.Files.Length <= 128 && !m.Arguments.IsDefault
            && m.Arguments.Length <= 32 && m.Arguments.All(a => Label(a, 256)), "参数或文件列表无效");
        Require(SafeFile(m.Entry), "入口路径无效");
        if (m.Kind == "settings")
        {
            Require(m.Entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && m.EntryType is { Length: <= 160 }
                && Pattern6().IsMatch(m.EntryType)
                && m.Arguments.IsEmpty && m.Start == "open" && m.Stop == "unload", "设置页入口无效");
        }
        else
        {
            Require(m.Kind == "resident" && m.Entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && m.EntryType is null && m.Start == "enabled" && m.Stop == "stdin", "常驻入口无效");
        }
    }

    private static void CheckEntry(byte[] data, int start, int size, Manifest m)
    {
        using var pe = new PEReader(new MemoryStream(data, start, size, false));
        var headers = pe.PEHeaders;
        Require(headers.PEHeader != null && (m.Kind == "settings" ? headers.IsDll : headers.IsExe && !headers.IsDll), "入口 PE 类型错误");
        bool managed = headers.CorHeader is { } cor && cor.Flags.HasFlag(CorFlags.ILOnly)
            && !cor.Flags.HasFlag(CorFlags.Requires32Bit);
        Require(headers.CoffHeader.Machine == Machine.Amd64 ||
            (headers.CoffHeader.Machine == Machine.I386 && managed), "入口架构不兼容");
        if (m.Kind == "resident")
        {
            Require(headers.PEHeader!.AddressOfEntryPoint != 0, "缺少可执行入口");
            return;
        }
        Require(managed && pe.HasMetadata, "设置页必须是托管程序集");
        var reader = pe.GetMetadataReader();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            if (type.Attributes.HasFlag(TypeAttributes.Public) && (!type.Attributes.HasFlag(TypeAttributes.Abstract) || type.Attributes.HasFlag(TypeAttributes.Sealed))
                && reader.GetString(type.Namespace) + "." + reader.GetString(type.Name) == m.EntryType) return;
        }
        throw new InvalidDataException("未找到公开入口类型");
    }

    // Only for copies to host-owned staging files. No extraction paths are taken from callers here.
    public void CopyPayload(int index, Stream destination)
    {
        var file = Info.Files[index];
        int offset = 76 + BinaryPrimitives.ReadInt32LittleEndian(_snapshot.AsSpan(8, 4));
        for (int i = 0; i < index; ++i) offset += Info.Files[i].Size;
        destination.Write(_snapshot.AsSpan(offset, file.Size).ToArray());
    }

    public void CheckInstall(Installed? previous, bool developerMode, bool manual,
        string? confirmedHash, bool unsignedWarningAccepted)
    {
        Require(manual && confirmedHash == Identity.PackageHash, "必须手动确认当前包");
        if (Identity.Trust == LocalTrust.LocalUnsigned)
            Require(developerMode && unsignedWarningAccepted, "需要开发者模式及本次未签名风险确认");
        if (previous is null) return;
        Require(previous.Id == Identity.Id && previous.Kind == Identity.Kind
            && previous.DataId == Identity.DataId, "插件标识、类型或数据标识变化");
        Require(previous.Trust == Identity.Trust && previous.Fingerprint == Identity.Fingerprint,
            "信任级别或密钥变化，请核实作者后卸载重装");
        Require(Version.Parse(Identity.Version) > Version.Parse(previous.Version), "更新版本必须更高");
    }
    [GeneratedRegex(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")]
    private static partial Regex Pattern1();
    [GeneratedRegex(@"\A(?:CON|AUX|PRN|NUL|COM[0-9]|LPT[0-9])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern2();
    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,94}[a-zA-Z0-9_-]\z")]
    private static partial Regex Pattern3();
    [GeneratedRegex(@"\A(?!(?:jinc|official|vitro|fengjin|battery|wishwall|pluginpanel)\.)[a-z][a-z0-9-]{1,30}\.[a-z][a-z0-9-]{1,30}\z")]
    private static partial Regex Pattern4();
    [GeneratedRegex(@"\A[a-z][a-z0-9-]{0,30}\z")]
    private static partial Regex Pattern5();
    [GeneratedRegex(@"\A[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+\z")]
    private static partial Regex Pattern6();
}
