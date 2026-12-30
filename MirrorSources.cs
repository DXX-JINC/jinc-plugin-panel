using System.Diagnostics;

namespace Jinc.Settings;

// Source roots are supplied by the user. No third-party proxy receives a request by default.
internal static class MirrorSources
{
    internal static string[] Parse(string text)
    {
        var result = new List<string>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length > 1024 || line.Any(char.IsControl) || line.Contains('\\') ||
                !Uri.TryCreate(line, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            {
                throw new InvalidDataException("请填写可信的 HTTPS 目录，不能包含账号、参数或片段。");
            }
            string root = uri.AbsoluteUri.TrimEnd('/');
            if (!result.Contains(root)) result.Add(root);
            if (result.Count > 2) throw new InvalidDataException("最多设置两个备用地址，每行一个。");
        }
        return [.. result];
    }

    internal static string[] Load(string file)
    {
        if (!File.Exists(file)) return [];
        if (new FileInfo(file).Length > 8192) throw new InvalidDataException("备用源配置过大。");
        return Parse(File.ReadAllText(file));
    }

    internal static void Write(string file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    internal static void Save(string file, string[] roots) =>
        Write(file, System.Text.Encoding.UTF8.GetBytes(string.Join("\n", roots)));

    internal static string Label(string root) => new Uri(root).Host;

    // Prefer the primary. When it stalls, race only the small metadata files.
    internal static async Task<(T Data, string Root, long Milliseconds)> SelectAsync<T>(
        string primary, string[] backups, Func<string, CancellationToken, Task<T>> read, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var probeToken = stop.Token;
        async Task<(T Data, string Root, long Milliseconds)> Probe(string root)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                var data = await read(root, probeToken).ConfigureAwait(false);
                return (data, root, clock.ElapsedMilliseconds);
            }
            catch when (probeToken.IsCancellationRequested) { throw new OperationCanceledException(probeToken); }
        }
        var tasks = new List<Task<(T Data, string Root, long Milliseconds)>>();
        try
        {
            token.ThrowIfCancellationRequested();
            var first = Probe(primary);
            tasks.Add(first);
            if (backups.Length == 0) return await first.ConfigureAwait(false);
            await Task.WhenAny(first, Task.Delay(1500, stop.Token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (first.IsCompletedSuccessfully) return await first.ConfigureAwait(false);
            foreach (string root in backups.Distinct())
                if (root != primary) tasks.Add(Probe(root));
            while (tasks.Count > 0)
            {
                var next = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(next);
                token.ThrowIfCancellationRequested();
                try { return await next.ConfigureAwait(false); }
                catch (Exception ex) when (tasks.Count > 0 && ex is HttpRequestException or IOException or OperationCanceledException
                    or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException
                    or FormatException or System.Security.Cryptography.CryptographicException)
                { }
            }
            throw new IOException("更新源不可用。");
        }
        finally
        {
            stop.Cancel();
            foreach (var task in tasks)
                if (!task.IsCompletedSuccessfully) _ = ObserveAsync(task);
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception) { /* A different probe won, or the user cancelled. */ }
    }

    internal static async Task<T> DownloadAsync<T>(IEnumerable<string> roots,
        Func<string, Task<T>> read, CancellationToken token)
    {
        string[] candidates = [.. roots.Distinct()];
        for (int i = 0; i < candidates.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            try { return await read(candidates[i]).ConfigureAwait(false); }
            catch (Exception ex) when (i + 1 < candidates.Length && !token.IsCancellationRequested &&
                ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
            { }
        }
        throw new IOException("没有可用的下载源。");
    }

    internal static string Transfer(int percent, long size, TimeSpan elapsed)
    {
        if (percent <= 0 || elapsed.TotalSeconds <= 0) return "正在连接…";
        double rate = size * (percent / 100d) / elapsed.TotalSeconds;
        double left = elapsed.TotalSeconds * (100 - percent) / percent;
        return $"{percent}% · {rate / 1024:F0} KB/s · 约 {Math.Ceiling(left):F0} 秒";
    }
}
