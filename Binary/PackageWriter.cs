using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Jinc.Binary;

public static class PackageWriter
{
    public static LocalPackage Write(Manifest template, string source, IEnumerable<string> fileNames,
        string destination, ECDsa? developer)
    {
        if (!destination.EndsWith(".jincbin",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("输出必须为 .jincbin");
        var files = ImmutableArray.CreateBuilder<PayloadFile>();
        using MemoryStream payload = new();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string name in fileNames)
        {
            if(files.Count >= 128 || !LocalPackage.SafeFile(name) || !known.Add(name) ||
                !Allowed(name)) throw new InvalidDataException("不支持的文件名或类型");
            using var f=File.OpenRead(BinaryStore.Guard(Path.Combine(source,name)));
            if(f.Length is <=0 or >33554432 || payload.Length+f.Length>LocalPackage.MaxBytes)
                throw new InvalidDataException("包内容过大");
            byte[] bytes=new byte[f.Length];
            f.ReadExactly(bytes);
            files.Add(new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
            payload.Write(bytes);
        }
        var m=template with { Files=files.ToImmutable(), PublicKey=developer==null?null:
            Convert.ToBase64String(developer.ExportSubjectPublicKeyInfo()) };
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(m);
        if(json.Length>LocalPackage.MaxManifest || payload.Length+json.Length+76>LocalPackage.MaxBytes)
            throw new InvalidDataException("超出包长度限制");
        byte[] prefix = new byte[12+json.Length];
        "JINCBIN1"u8.CopyTo(prefix);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(8),json.Length);
        json.CopyTo(prefix,12);
        byte[] sig=developer?.SignData(prefix,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation) ?? new byte[64];
        using MemoryStream output=new();
        output.Write(prefix);
        output.Write(sig);
        payload.Position=0;
        payload.CopyTo(output);
        output.Position=0;
        var pkg=LocalPackage.Inspect(output,developer==null);
        using var target=new FileStream(BinaryStore.Guard(destination),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Position=0;
        output.CopyTo(target);
        return pkg;
    }

    private static bool Allowed(string name) =>
        name.EndsWith(".deps.json",StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".runtimeconfig.json",StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(name).ToUpperInvariant() is ".EXE" or ".DLL" or ".PRI" or ".PNG" or ".ICO" or ".MD";
}
