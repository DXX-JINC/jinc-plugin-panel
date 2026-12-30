using System.Diagnostics;
using System.Runtime.InteropServices;
using Jinc.Community;
namespace Jinc.Settings;

internal static class CardWorker
{
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern bool ConvertStringSidToSidW(string text, out IntPtr sid);
    [DllImport("advapi32.dll")] private static extern bool SetTokenInformation(IntPtr token, int kind, ref Label label, int length);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] private struct Label { public IntPtr Sid; public uint Flags; }
    internal static int Run()
    {
        try
        {
            if (!OpenProcessToken(new IntPtr(-1), 0x80, out nint token)) return 2;
            try
            {
                if (!ConvertStringSidToSidW("S-1-16-4096", out nint sid)) return 2;
                try
                {
                    var label = new Label { Sid = sid, Flags = 32 };
                    if (!SetTokenInformation(token, 25, ref label, Marshal.SizeOf<Label>() + 12)) return 2;
                }
                finally { LocalFree(sid); }
            }
            finally { CloseHandle(token); }
            byte[] buf = new byte[32769];
            int n = Console.OpenStandardInput().ReadAtLeast(buf, buf.Length, false);
            Console.OpenStandardOutput().Write(Format.Bytes(Format.Read(buf[..n])));
            return 0;
        }
        catch { return 1; }
    }
    internal static async Task<Package> Check(byte[] bytes)
    {
        Format.Require(bytes.Length <= 32768, "插件包过大");
        using var proc = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--community-check")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        })!;
        using var timeout = new CancellationTokenSource(8000);
        using var kill = timeout.Token.Register(() => { try { proc.Kill(); } catch { } });
        using var output = new MemoryStream();
        var copy = proc.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
        await proc.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token); proc.StandardInput.Close();
        await Task.WhenAll(proc.WaitForExitAsync(timeout.Token), copy);
        Format.Require(proc.ExitCode == 0, proc.ExitCode == 2 ? "无法降低验证进程权限" : "插件格式、权限或签名错误");
        return Format.Read(output.ToArray());
    }
}
