using System.Security.Cryptography;
using System.Text.Json;

namespace Jinc.Settings;

internal sealed record MarketItem(PluginSpec Spec, Version Version, Uri Url, int Size, string Hash)
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(35)
    };
    internal const string Catalog = "https://raw.githubusercontent.com/DXX-JINC/jinc-plugins/main/catalog.json";

    internal static List<MarketItem> Parse(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException("请升级面板以读取新版市场目录。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<MarketItem>();
        void Add(JsonElement entry, bool panel)
        {
            string id = entry.GetProperty("id").GetString() ?? "";
            if (!seen.Add(id) || seen.Count > 128 || panel != (id == "PluginPanel") ||
                entry.GetProperty("platform").GetString() != "win-x64") { throw new InvalidDataException("市场项目标识或平台无效。"); }
            var spec = panel ? OptionalPackage.Panel : Array.Find(PluginCatalog.All, p => p.Id == id);
            if (spec == null)
            {
                if (!id.StartsWith("ext-", StringComparison.Ordinal) || id.Length is < 5 or > 36 ||
                    !char.IsAsciiLetterLower(id[4]) || id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'))
                {
                    throw new InvalidDataException("不支持此扩展类型。");
                }
                spec = new PluginSpec(id, id[4..], "", "Jinc.Settings.Entry");
            }
            string number = entry.GetProperty("version").GetString() ?? "";
            if (!System.Version.TryParse(number, out var version) || version.Major > 65535 || version.Minor > 65535 || version.Build is < 0 or > 65535 || version.Revision != -1 || version.ToString() != number || version <= new Version(0, 2, 0))
                throw new InvalidDataException("市场版本号无效。");
            string repo = panel ? "jinc-plugin-panel" : "jinc-plugins";
            string url = $"https://github.com/DXX-JINC/{repo}/releases/download/v{number}/{id}-{number}.jincplugin";
            string hash = entry.GetProperty("sha256").GetString()?.ToUpperInvariant() ?? "";
            int size = entry.GetProperty("size").GetInt32();
            if (entry.GetProperty("url").GetString() != url || hash.Length != 64 || !hash.All(Uri.IsHexDigit) || size is <= 142 or > 4194304)
                throw new InvalidDataException("下载地址或文件信息不符合要求。");
            result.Add(new MarketItem(spec, version, new Uri(url), size, hash));
        }
        Add(root.GetProperty("panel"), true);
        foreach (var item in root.GetProperty("plugins").EnumerateArray()) Add(item, false);
        return result;
    }

    private static async Task<byte[]> Download(Uri url, int limit, IProgress<double>? progress, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TimeSpan.FromSeconds(25));
        for (int redirects = 0; redirects <= 3; redirects++)
        {
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timer.Token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var next = response.Headers.Location;
                if (next == null || !next.IsAbsoluteUri || next.Scheme != "https" || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                {
                    throw new InvalidDataException("下载跳转地址未获允许。");
                }
                url = next;
                continue;
            }
            if ((int)response.StatusCode is 403 or 429) throw new IOException("当前线路暂时限制访问，请稍后重试。");
            if (!response.IsSuccessStatusCode) throw new IOException($"当前线路返回 {(int)response.StatusCode}，请稍后重试。");
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("下载文件过大。");
            using var stream = await response.Content.ReadAsStreamAsync(timer.Token);
            using var output = new MemoryStream();
            byte[] buffer = new byte[32768];
            int count;
            while ((count = await stream.ReadAsync(buffer, timer.Token)) > 0)
            {
                if (output.Length + count > limit) throw new InvalidDataException("下载文件超出声明大小。");
                output.Write(buffer, 0, count);
                progress?.Report(output.Length * 100d / limit);
            }
            return output.ToArray();
        }
        throw new IOException("下载重定向次数过多。");
    }

    internal const string Primary = "https://raw.githubusercontent.com/DXX-JINC/jinc-plugins/main";
    internal sealed record Snapshot(List<MarketItem> Items, string Source, string Description, bool Offline);

    internal static async Task<Snapshot> RefreshAsync(string root, string[] mirrors, CancellationToken token,
        Func<Uri, int, IProgress<double>?, CancellationToken, Task<byte[]>>? transport = null)
    {
        string cache = Path.Combine(root, "Cache", "catalog-v1.json");
        async Task<byte[]> Read(string address, CancellationToken ct)
        {
            byte[] bytes = await (transport ?? Download)(new Uri(address + "/catalog.json"), 262144, null, ct).ConfigureAwait(false);
            if (bytes.Length > 262144) throw new InvalidDataException("目录过大。");
            _ = Parse(bytes);
            return bytes;
        }
        try
        {
            var (data, selected, latency) = await MirrorSources.SelectAsync(Primary, mirrors, Read, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string description = $"{MirrorSources.Label(selected)} · {latency} ms";
            try { MirrorSources.Write(cache, data); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                description += " · 无法保存缓存";
            }
            return new Snapshot(Parse(data), selected, description, false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or IOException
            or OperationCanceledException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            if (!File.Exists(cache) || new FileInfo(cache).Length > 262144)
                throw new IOException("未取得有效的市场目录，仍可使用本地安装。", ex);
            token.ThrowIfCancellationRequested();
            return new Snapshot(Parse(File.ReadAllBytes(cache)), Primary,
                $"离线目录 · {File.GetLastWriteTime(cache):yyyy-MM-dd HH:mm} · 仅供浏览，联网刷新后再安装。", true);
        }
    }

    internal async Task<string> ApplyFromAsync(string root, string preferred, string[] mirrors,
        IProgress<double> progress, CancellationToken token,
        Func<Uri, int, IProgress<double>?, CancellationToken, Task<byte[]>>? transport = null)
    {
        string[] sources = [preferred, Primary, .. mirrors];
        var (content, source) = await MirrorSources.DownloadAsync(sources, async address =>
        {
            var url = address == Primary ? Url : new Uri(address + "/" + Url.Segments[^1]);
            progress.Report(0);
            byte[] bytes = await (transport ?? Download)(url, Size, progress, token).ConfigureAwait(false);
            if (bytes.Length != Size || Convert.ToHexString(SHA256.HashData(bytes)) != Hash)
                throw new InvalidDataException("下载不完整或文件校验失败。");
            return (Bytes: bytes, Source: url.Host);
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Install(root, content);
        return source;
    }

    internal void Install(string root, byte[] bytes)
    {
        if (bytes.Length != Size || Convert.ToHexString(SHA256.HashData(bytes)) != Hash)
            throw new InvalidDataException("下载不完整或文件校验失败。");
        OptionalPackage.InstallDownload(root, bytes, Spec, Version, Hash);
    }
}
