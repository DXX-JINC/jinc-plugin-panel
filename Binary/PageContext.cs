using System.Reflection;
using System.Runtime.Loader;

namespace Jinc.Binary;

public sealed class PageContext : AssemblyLoadContext
{
    readonly LocalPackage package;
    public PageContext(LocalPackage package) : base("local:" + package.Info.Id, true)
    {
        if (package.Info.Kind != "settings") throw new InvalidDataException("不是本地设置页");
        this.package = package;
    }
    private Assembly Read(int index)
    {
        using MemoryStream stream = new();
        package.CopyPayload(index, stream);
        stream.Position = 0;
        return LoadFromStream(stream);
    }
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Framework and UI types must retain identity in the host.
        var n = assemblyName.Name ?? throw new InvalidDataException();
        if (n is "System" or "netstandard" or "mscorlib" or "WinRT.Runtime" ||
            n.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase)) return null;
        int index = package.Info.Files.FindIndex(f => f.Name.Equals(n + ".dll", StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new FileNotFoundException("缺少插件依赖 " + n);
        return Read(index);
    }
    public MethodInfo Entry(Type expected)
    {
        var info = package.Info;
        var assembly = Read(info.Files.FindIndex(f => f.Name == info.Entry));
        var type = assembly.GetType(info.EntryType!, true)!;
        var method = type.GetMethod("Create", BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly,
            null, [typeof(string)], null);
        if (method == null || method.ContainsGenericParameters || method.ReturnType != expected ||
            method.GetParameters()[0].ParameterType != typeof(string))
            throw new InvalidDataException("API 1 需要 public static StackPanel Create(string dataDirectory)");
        foreach (var reference in assembly.GetReferencedAssemblies()) LoadFromAssemblyName(reference);
        return method;
    }
}

internal static class FileIndex
{
    internal static int FindIndex(this System.Collections.Immutable.ImmutableArray<PayloadFile> files, Func<PayloadFile,bool> check)
    {
        for (int i=0; i<files.Length; i++) if(check(files[i])) return i;
        return -1;
    }
}

