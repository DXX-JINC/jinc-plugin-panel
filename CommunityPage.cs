using Jinc.Community;
using Microsoft.UI.Xaml.Controls;
using CardPackage = Jinc.Community.Package;
namespace Jinc.Settings;

public sealed partial class PluginPanelView
{
    private static string Surface(string id) => id switch { "menu" => "系统菜单", "control" => "控制中心", "dock" => "Dock 右键", "widget" => "便笺 @jinc", _ => "插件设置" };
    private static TextBlock Line(string text) => new() { Text = text, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
    private static string Credit(CardPackage pkg) => pkg.PublicKey == null ? "未签名 · 无法核实作者" : "开发者签名 · SHA256 " + pkg.Author;
    private static async Task<bool> Confirm(StackPanel host, string title, string message)
    {
        var dialog = new ContentDialog { Title = title, Content = message, XamlRoot = host.XamlRoot, PrimaryButtonText = "确认", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    private static async Task<bool> Preview(StackPanel host, string root, byte[] bytes)
    {
        var pkg = await CardWorker.Check(bytes);
        var store = new CommunityStore(root);
        var m = pkg.Plugin;
        var checks = new Dictionary<string, CheckBox>();
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Line($"{m.Id}  {m.Version} · {m.License}\n{Credit(pkg)}\n仅展示文字。请核实来源并选择允许的位置。"));
        store.State.Items.TryGetValue(m.Id, out var old);
        foreach (var card in m.Cards)
        {
            var box = new CheckBox { Content = Surface(card.Surface) + " · " + card.Text, IsChecked = old?.Allowed.Contains(card.Surface) ?? false };
            checks.Add(card.Surface, box); body.Children.Add(box);
        }
        var dialog = new ContentDialog { Title = "安装社区插件 · " + m.Name, Content = new ScrollViewer { Content = body, MaxHeight = 360 }, XamlRoot = host.XamlRoot, PrimaryButtonText = "安装", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        store.Install(pkg, [.. checks.Where(p => p.Value.IsChecked == true).Select(p => p.Key)]); return true;
    }
    private static void CommunitySection(string root, int tab, StackPanel host, TextBlock status, Action refresh, string[] mirrors, Microsoft.UI.WindowId window)
    {
        var s = new CommunityStore(root);
        void Add(string label, Func<Task> action)
        {
            var b = new Button { Content = label };
            b.Click += async (_, _) => { b.IsEnabled = false; try { await action(); refresh(); } catch (Exception e) { refresh(); status.Text = e.GetBaseException().Message; } finally { b.IsEnabled = true; } };
            host.Children.Add(b);
        }
        if (tab == 4)
        {
            status.Text = "开发者 · 卡片 API 1";
            host.Children.Add(Line("使用 Jinc Studio 创建或导入 manifest.json。通过「安装本地插件」检查包和授权。未签名包仅供本地使用。桌面便笺中输入 @jinc 显示卡片。"));
            host.Children.Add(Line("插件存储 · " + Path.Combine(root, "Community")));
        }
        if (tab is 1 or 2 or 4)
        {
            host.Children.Add(Line("社区市场 · " + (s.Market == null ? "暂无有效审核目录" : "修订 " + s.Market.Revision + " · 有效至 " + s.Market.Expires.LocalDateTime.ToShortDateString())));
            Add("检查社区更新", async () =>
            {
                using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 1048576 };
                foreach (string? url in mirrors.Prepend("https://raw.githubusercontent.com/DXX-JINC/jinc-plugins/main"))
                {
                    try { byte[] b = await client.GetByteArrayAsync(url.TrimEnd('/') + "/catalog-v2.jincplugin"); s.Accept(b); return; } catch (Exception) { }
                }
                throw new IOException("没有获取到有效的社区目录，保留原有数据。");
            });
            Add("导入离线审核目录", async () =>
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window); picker.FileTypeFilter.Add(".jincplugin");
                var result = await picker.PickSingleFileAsync(); if (result != null) s.Accept(CommunityStore.ReadFile(result.Path, 1048576));
            });
            foreach (var pkg in s.Market?.Entries ?? [])
            {
                var m = pkg.Plugin;
                bool installed = s.State.Items.TryGetValue(m.Id, out var item) && !item.Removed;
                if (tab == 4 || installed != (tab == 2) || (installed && Version.Parse(item!.Current.Plugin.Version) >= Version.Parse(m.Version))) continue;
                Add($"已审核 · {m.Name}  {m.Version} · " + (installed ? "更新" : "安装"), async () => await Preview(host, root, Format.Bytes(pkg)));
            }
            return;
        }
        foreach (var (id, row) in s.State.Items)
        {
            if (row.Removed != (tab == 3)) continue;
            var pkg = row.Current; var m = pkg.Plugin;
            bool approved = s.Market?.Entries.Any(x => Format.Bytes(x).SequenceEqual(Format.Bytes(pkg))) == true;
            host.Children.Add(Line($"{m.Icon}  {m.Name} · {m.Version} · {(row.Removed ? "已移除" : row.Enabled ? "已启用" : "已停用")} · {Format.Bytes(row).Length} B\n{id} · {(approved ? "市场已审核" : "本地")} · {Credit(pkg)}"));
            Task Update(LocalCard next) { s.State.Items[id] = next; s.Save(); return Task.CompletedTask; }
            if (!row.Removed)
            {
                foreach (var card in m.Cards)
                {
                    bool allowed = row.Allowed.Contains(card.Surface);
                    if (allowed && row.Enabled && card.Surface == "settings")
                    {
                        host.Children.Add(Line("插件 · " + card.Text.Replace("{time}", DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)));
                    }
                    Add(Surface(card.Surface) + (allowed ? " · 撤销" : " · 授权") + "  " + card.Text, () => Update(row with { Allowed = allowed ? [.. row.Allowed.Where(x => x != card.Surface)] : [.. row.Allowed, card.Surface] }));
                }
                Add(row.Enabled ? "停用" : "启用", () => Update(row with { Enabled = !row.Enabled }));
                if (row.Previous is { } prev)
                {
                    Add("回退到 " + prev.Plugin.Version, async () =>
                {
                    if (await Confirm(host, "回退社区插件", id + " · 回退后请重新授权。")) await Update(row with { Current = prev, Previous = null, Allowed = [] });
                });
                }

                Add("卸载并保留配置", () => Update(row with { Removed = true, Enabled = false, Previous = null }));
            }
            Add("彻底移除", async () => { if (await Confirm(host, "清除插件与配置？", id)) { s.State.Items.Remove(id); s.Save(); } });
        }
    }
}
