using System.IO.Compression;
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
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "JincBattery", "Jinc.Battery.exe"));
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
        if (requiredVersion != null && (version != requiredVersion || version <= BaseVersion ||
            Convert.ToHexString(SHA256.HashData(bytes)) != requiredHash))
        {
            throw new InvalidDataException("签名包版本或校验值与市场目录不符。");
        }
        if ((found == Panel && expected != Panel) || (expected != null && expected != found)) throw new InvalidDataException("请选择对应插件的更新包。");
        var package = new OptionalPackage(directory, found);
        bool disabled = package.Installed && !package.Enabled;
        if (package.Installed && !package.Legacy && version <= package.Current())
        {
            throw new InvalidDataException("已安装相同或更新的版本。");
        }
        Directory.CreateDirectory(directory);
        if (found.Id == "Battery")
        {
            string stage = package.Prefix + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            string backup = stage + ".old";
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
            if (hadOld) Directory.Move(package.Prefix, backup);
            try { Directory.Move(stage, package.Prefix); }
            catch
            {
                if (hadOld) Directory.Move(backup, package.Prefix);
                throw;
            }
        }
        else { Write(package.FileName, bytes); }
        File.Delete(package.Removed);
        package.SetEnabled(!disabled);
        return found;
    }

    internal void SetEnabled(bool enabled)
    {
        Directory.CreateDirectory(root);
        if (enabled) File.Delete(Disabled);
        else File.WriteAllText(Disabled, "");
    }

    internal void Remove()
    {
        Directory.CreateDirectory(root);
        if (spec.Id == "Battery")
        {
            File.Delete(Helper);
            File.Delete(Helper + ".sig");
            File.WriteAllText(Removed, "");
            foreach (string name in new[] { "LICENSE", "README.md", "TRADEMARK.md", "Jinc.Battery-source.zip" })
            {
                File.Delete(Path.Combine(Prefix, name));
            }
        }
        else { File.Delete(FileName); }
        File.Delete(Disabled);
    }
}
