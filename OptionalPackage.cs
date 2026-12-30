using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Jinc.Settings;

internal sealed record PluginSpec(string Id, string Title, string Digest, string? Entry);

internal sealed class OptionalPackage(string root, PluginSpec spec)
{
    internal static readonly PluginSpec Panel = new("PluginPanel", "插件面板", "", "Jinc.Settings.PluginPanelView");
    private string Prefix => Path.Combine(root, spec.Id);
    private string FileName => Prefix + ".jincplugin";
    private string Disabled => Prefix + ".disabled";
    private string Removed => Prefix + ".removed";
    private string Helper => Path.Combine(Prefix, "Jinc.Battery.exe");
    internal bool Legacy => spec.Id == "Battery" && !File.Exists(Removed) && !File.Exists(Helper)
        && File.Exists(Path.Combine(AppContext.BaseDirectory, new DirectoryInfo(AppContext.BaseDirectory).Name == "Runtime" ? "../.." : "..", "JincBattery", "Jinc.Battery.exe"));
    internal bool Installed => Legacy || (spec.Entry == null ? File.Exists(Helper) : File.Exists(FileName));
    internal bool Enabled => Installed && !File.Exists(Disabled) && !File.Exists(Removed);

    private static readonly Version BaseVersion = new(0, 2, 0);
    private const int HeaderSize = 142;
    private static Version CheckHeader(byte[] bytes, out PluginSpec spec)
    {
        if (bytes.Length < HeaderSize) throw new InvalidDataException("缺少签名。");
        string id = System.Text.Encoding.ASCII.GetString(bytes, 0, 8) switch
        {
            "JINC020B" => "Battery",
            "JINC020W" => "WishWall",
            "JINC020M" => "PluginPanel",
            "JINC020P" => "Extension",
            _ => throw new InvalidDataException("不支持的插件类型或接口版本。")
        };
        byte[] key = Convert.FromBase64String(PluginKey.Blob);
        using var signer = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = key[8..40], Y = key[40..72] }
        });
        if (!signer.VerifyData(bytes.AsSpan(0, 78), bytes.AsSpan(78, 64), HashAlgorithmName.SHA256))
        {
            throw new InvalidDataException("插件签名无效。");
        }
        if (id == "Extension")
        {
            string slug = System.Text.Encoding.ASCII.GetString(bytes, 46, 32).TrimEnd('\0');
            if (slug.Length == 0 || !char.IsAsciiLetterLower(slug[0]) ||
                slug.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'))
            {
                throw new InvalidDataException("扩展标识不合法。");
            }
            spec = new PluginSpec("ext-" + slug, slug, "", "Jinc.Settings.Entry");
        }
        else { spec = id == Panel.Id ? Panel : PluginCatalog.All.Single(item => item.Id == id); }
        return new Version(BitConverter.ToUInt16(bytes, 8), BitConverter.ToUInt16(bytes, 10), BitConverter.ToUInt16(bytes, 12));
    }

    private static byte[] Verify(string path, out PluginSpec match, out Version version)
    {
        using var input = File.OpenRead(path);
        if (input.Length is < 1 or > 4194304) throw new InvalidDataException("插件包大小无效。");
        byte[] bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        return VerifyBytes(bytes, out match, out version);
    }

    private static byte[] VerifyBytes(byte[] bytes, out PluginSpec match, out Version version)
    {
        if (bytes.Length is < 1 or > 4194304) throw new InvalidDataException("插件包大小无效。");
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (Array.Find(PluginCatalog.All, item => item.Digest == hash) is { } original)
        {
            version = BaseVersion;
            match = original;
            return bytes;
        }
        version = CheckHeader(bytes, out match);
        if (!SHA256.HashData(bytes.AsSpan(HeaderSize)).AsSpan().SequenceEqual(bytes.AsSpan(14, 32)) || version <= BaseVersion)
        {
            throw new InvalidDataException("插件内容或版本无效。");
        }
        return bytes;
    }

    internal static IEnumerable<PluginSpec> ListPlugins(string directory)
    {
        var items = PluginCatalog.All.ToList();
        if (Directory.Exists(directory))
        {
            foreach (string path in Directory.EnumerateFiles(directory, "ext-*.jincplugin"))
            {
                try
                {
                    Verify(path, out var item, out _);
                    if (item.Id.StartsWith("ext-", StringComparison.Ordinal) &&
                        Path.GetFileNameWithoutExtension(path).Equals(item.Id, StringComparison.Ordinal))
                    {
                        items.Add(item);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
                {
                    // Never load an extension without a valid signature.
                }
            }
        }
        return items.OrderByDescending(item => new OptionalPackage(directory, item).Installed);
    }

    internal Version Current()
    {
        if (spec.Entry != null && File.Exists(FileName))
        {
            Verify(FileName, out var found, out var version);
            return found == spec ? version : throw new InvalidDataException();
        }
        if (spec.Entry == null && File.Exists(Helper + ".sig"))
        {
            byte[] header = new byte[HeaderSize];
            using var input = File.OpenRead(Helper + ".sig");
            input.ReadExactly(header);
            var version = CheckHeader(header, out var found);
            using var exe = File.OpenRead(Helper);
            if (found != spec || !SHA256.HashData(exe).AsSpan().SequenceEqual(header.AsSpan(46, 32))) throw new InvalidDataException();
            return version;
        }
        return BaseVersion;
    }

    internal byte[] Read()
    {
        if (!Enabled) throw new InvalidOperationException();
        byte[] bytes = Verify(FileName, out var found, out var version);
        if (found != spec) throw new InvalidDataException();
        return version == BaseVersion ? bytes : bytes[HeaderSize..];
    }

    private static void Write(string path, byte[] bytes)
    {
        string temp = path + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal static PluginSpec Install(string directory, string source, PluginSpec? expected = null, Version? requiredVersion = null, string? requiredHash = null)
    {
        byte[] bytes = Verify(source, out var found, out var version);
        return Commit(directory, bytes, found, version, expected, requiredVersion, requiredHash);
    }

    internal static void InstallDownload(string directory, byte[] bytes, PluginSpec expected, Version requiredVersion, string requiredHash)
    {
        VerifyBytes(bytes, out var found, out var version);
        Commit(directory, bytes, found, version, expected, requiredVersion, requiredHash);
    }

    // Inspect the signed assembly without running its initializers.
    private static void CheckEntry(byte[] image, PluginSpec spec)
    {
        using var pe = new PEReader(new MemoryStream(image, writable: false));
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            if (metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name) != spec.Entry) continue;
            foreach (var method in type.GetMethods())
            {
                var m = metadata.GetMethodDefinition(method);
                if (metadata.GetString(m.Name) != "Create" ||
                    (m.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
                    m.Attributes.HasFlag(MethodAttributes.Static) == (spec == Panel)) { continue; }
                var signature = metadata.GetBlobReader(m.Signature);
                if (!signature.ReadSignatureHeader().IsGeneric &&
                    signature.ReadCompressedInteger() == (spec == Panel ? 2 : 1)) { return; }
            }
        }
        throw new InvalidDataException("插件入口与当前桌面不兼容，已保留原版本。");
    }

    private static PluginSpec Commit(string directory, byte[] bytes, PluginSpec found, Version version, PluginSpec? expected, Version? requiredVersion, string? requiredHash)
    {
        if (requiredVersion != null && (version != requiredVersion || version <= BaseVersion ||
            Convert.ToHexString(SHA256.HashData(bytes)) != requiredHash))
        {
            throw new InvalidDataException("签名包版本或校验值与市场目录不符。");
        }
        if ((found == Panel && expected != Panel) || (expected != null && expected != found)) throw new InvalidDataException("请选择对应插件的更新包。");
        if (found.Entry != null) CheckEntry(version == BaseVersion ? bytes : bytes[HeaderSize..], found);
        var package = new OptionalPackage(directory, found);
        bool disabled = package.Installed && !package.Enabled;
        if (package.Installed && !package.Legacy)
        {
            var current = package.Current();
            // Only the manual panel picker can reinstall a signed development build.
            bool repair = found == Panel && expected == Panel && requiredVersion == null && version == new Version(0, 2, 5);
            if (version < current || (version == current && !repair))
            {
                throw new InvalidDataException("已安装相同或更新的版本。");
            }
        }
        CheckPath(directory);
        Directory.CreateDirectory(directory);
        if (found.Id == "Battery")
        {
            string stage = package.Prefix + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            string backup = stage + ".old";
            try
            {
                bool hadOld = Directory.Exists(package.Prefix);
                using var zip = new ZipArchive(new MemoryStream(version == BaseVersion ? bytes : bytes[HeaderSize..]), ZipArchiveMode.Read);
                foreach (string name in new[] { "LICENSE", "README.md", "TRADEMARK.md", "Jinc.Battery-source.zip", "Jinc.Battery.exe" })
                {
                    using var stream = zip.GetEntry(name)!.Open();
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    Write(Path.Combine(stage, name), buffer.ToArray());
                }
                if (version != BaseVersion)
                {
                    using var exe = File.OpenRead(Path.Combine(stage, "Jinc.Battery.exe"));
                    if (!SHA256.HashData(exe).AsSpan().SequenceEqual(bytes.AsSpan(46, 32))) throw new InvalidDataException();
                    Write(Path.Combine(stage, "Jinc.Battery.exe.sig"), bytes[..HeaderSize]);
                }
                if (hadOld)
                {
                    CheckPath(package.Prefix);
                    Directory.Move(package.Prefix, backup);
                }
                try
                {
                    Directory.Move(stage, package.Prefix);
                    if (!File.Exists(package.Helper) || package.Current() != version)
                        throw new InvalidDataException("新版电量插件验证失败。");
                }
                catch
                {
                    if (!Directory.Exists(stage) && Directory.Exists(package.Prefix)) Directory.Move(package.Prefix, stage);
                    if (hadOld) Directory.Move(backup, package.Prefix);
                    throw;
                }
                if (hadOld) CleanBatteryFiles(backup);
            }
            finally { CleanBatteryFiles(stage); }
        }
        else { Write(package.FileName, bytes); }
        File.Delete(package.Removed);
        package.SetEnabled(!disabled);
        return found;
    }

    internal void SetEnabled(bool enabled)
    {
        CheckPath(root);
        Directory.CreateDirectory(root);
        if (enabled) File.Delete(Disabled);
        else Write(Disabled, []);
    }

    // Only remove files owned by this package. Never recurse through user directories.
    private static void CleanBatteryFiles(string folder)
    {
        try
        {
            if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (string name in new[] { "Jinc.Battery.exe", "Jinc.Battery.exe.sig", "LICENSE", "README.md", "TRADEMARK.md", "Jinc.Battery-source.zip" })
                File.Delete(Path.Combine(folder, name));
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void CheckPath(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
        {
            if (dir.LinkTarget != null || (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("插件路径包含链接，已停止操作。");
        }
    }

    private static bool ValidExtension(string id) =>
        id.Length is >= 5 and <= 36 && id.StartsWith("ext-", StringComparison.Ordinal) &&
        char.IsAsciiLetterLower(id[4]) && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    internal static IEnumerable<PluginSpec> Retained(string root)
    {
        CheckPath(root);
        foreach (var item in PluginCatalog.All)
        {
            var package = new OptionalPackage(root, item);
            if (!package.Installed && package.HasData) yield return item;
        }
        string data = Path.Combine(root, "Data");
        CheckPath(data);
        if (!Directory.Exists(data)) yield break;
        foreach (string dir in Directory.EnumerateDirectories(data, "ext-*"))
        {
            string id = Path.GetFileName(dir);
            if (ValidExtension(id) && !File.Exists(Path.Combine(root, id + ".jincplugin")))
                yield return new PluginSpec(id, id[4..], "", "Jinc.Settings.Entry");
        }
    }

    private string DataPath => Path.Combine(root, "Data", spec.Id);
    private static readonly string[] WallNames = ["drafts.json", "board.json"];
    private IEnumerable<string> WallFiles => WallNames.Select(n => Path.Combine(root, n));
    internal bool HasData => spec.Id == "WishWall" ? WallFiles.Any(File.Exists) :
        ValidExtension(spec.Id) && Directory.Exists(DataPath);

    // Enumerate only the dedicated extension tree. Refuse links before removing any files.
    private static void Collect(DirectoryInfo folder, List<FileSystemInfo> entries)
    {
        CheckPath(folder.FullName);
        foreach (var child in folder.EnumerateFileSystemInfos())
        {
            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("插件数据中含有链接，已停止清理。");
            if (child is DirectoryInfo nested) Collect(nested, entries);
            else entries.Add(child);
        }
        entries.Add(folder);
    }

    internal void Purge()
    {
        CheckPath(root);
        var entries = new List<FileSystemInfo>();
        if (spec.Id == "WishWall")
        {
            foreach (string name in WallFiles.Where(File.Exists))
            {
                var file = new FileInfo(name);
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("插件数据包含链接。");
                entries.Add(file);
            }
        }
        else if (ValidExtension(spec.Id) && Directory.Exists(DataPath)) { Collect(new DirectoryInfo(DataPath), entries); }
        if (Installed) Remove();
        if (Installed) throw new IOException("插件仍在使用，已保留数据。");
        foreach (var entry in entries)
        {
            CheckPath(Path.GetDirectoryName(entry.FullName)!);
            entry.Delete();
        }
        File.Delete(Disabled);
    }

    internal void Remove()
    {
        CheckPath(root);
        Directory.CreateDirectory(root);
        if (spec.Id == "Battery")
        {
            if (Directory.Exists(Prefix) && File.GetAttributes(Prefix).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("插件目录不能是链接。");
            if (Directory.Exists(Prefix)) File.Delete(Helper);
            CleanBatteryFiles(Prefix);
            Write(Removed, []);

        }
        else { File.Delete(FileName); }
        File.Delete(Disabled);
    }
}
