namespace Jinc.Settings;

internal static class UpstreamRelease
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(12)
    };
    private static readonly Dictionary<string, (DateTimeOffset Until, string Result)> Cache = [];

    internal static async Task<string> Check(string project)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(project, out var hit) && hit.Until > DateTimeOffset.UtcNow)
                return hit.Result + "（缓存）";
        }

        var latest = new Uri($"https://github.com/{project}/releases/latest");
        using var request = new HttpRequestMessage(HttpMethod.Get, latest);
        request.Headers.UserAgent.ParseAdd("JincDesktop/0.2");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        string result = Describe(project, response);
        lock (Cache)
            Cache[project] = (DateTimeOffset.UtcNow.AddMinutes((int)response.StatusCode is 403 or 429 ? 1 : 5), result);
        return result;
    }

    internal static string Describe(string project, HttpResponseMessage response)
    {
        if ((int)response.StatusCode is 403 or 429)
            return "GitHub 暂时限制访问，请稍后再试或打开“发行页”。";
        if ((int)response.StatusCode == 404)
            return "未找到公开发行页，请点“查看项目”确认。";
        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
            || response.Headers.Location is not Uri location)
        {
            throw new InvalidDataException();
        }
        var root = new Uri($"https://github.com/{project}/releases/");
        var target = new Uri(new Uri(root, "latest"), location);
        if (!root.IsBaseOf(target) && target != new Uri(root.AbsoluteUri.TrimEnd('/')))
            throw new InvalidDataException();
        if (target.AbsolutePath.TrimEnd('/') == root.AbsolutePath.TrimEnd('/'))
            return "未找到最新正式版，可打开“发行页”查看预发布版本。";
        string prefix = root.AbsolutePath + "tag/";
        if (!target.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException();
        string tag = Uri.UnescapeDataString(target.AbsolutePath[prefix.Length..]);
        if (tag.Length is 0 or > 128 || tag.Any(char.IsControl)) throw new InvalidDataException();
        return $"{project} 上游最新正式版为 {tag}。更新 jinc 插件请点“检查插件市场”。";
    }
}
