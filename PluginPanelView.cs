using System.Reflection;
using Microsoft.UI.Xaml.Controls;

namespace Jinc.Settings;

public sealed class PluginPanelView
{
    private static readonly HttpClient PluginUpdatesClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 1048576
    };
    private readonly Dictionary<string, Assembly> _pluginAssemblies = new(StringComparer.Ordinal);

    public StackPanel Create(string root, Microsoft.UI.WindowId windowId)
    {
        var panel = new StackPanel { Spacing = 12 };
        var status = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        var install = new Button { Content = "安装本地插件" };
        var list = new StackPanel { Spacing = 12 };
        var market = new StackPanel { Spacing = 8 };
        var marketHost = new ContentControl { Content = market, HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        var listHost = new ContentControl { Content = list, HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        var checkMarket = new Button { Content = "检查插件市场" };
        var cancel = new Button { Content = "取消", IsEnabled = false };
        var progress = new ProgressBar { Maximum = 100, Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
        var info = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        string autoFile = Path.Combine(root, "market-auto.enabled");
        var auto = new CheckBox { Content = "打开设置时自动检查并更新已启用的插件和面板", IsChecked = File.Exists(autoFile) };
        var feed = new List<MarketItem>();
        var running = typeof(PluginPanelView).Assembly.GetName().Version!;
        var currentPanel = new Version(running.Major, running.Minor, running.Build);
        CancellationTokenSource? pending = null;
        cancel.Click += (_, _) => pending?.Cancel();
        panel.Unloaded += (_, _) => pending?.Cancel();
        auto.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(root);
                if (auto.IsChecked == true) File.WriteAllText(autoFile, "1");
                else File.Delete(autoFile);
                info.Text = auto.IsChecked == true ? "下次加载面板时生效。不会自动安装新插件。" : "已关闭自动更新。";
            }
            catch (Exception ex) { auto.IsChecked = File.Exists(autoFile); info.Text = ex.Message; }
        };
        bool Available(MarketItem item, bool automatic)
        {
            var target = new OptionalPackage(root, item.Spec);
            if (automatic && (!target.Enabled || target.Legacy)) return false;
            if (item.Spec == OptionalPackage.Panel && item.Version <= currentPanel) return false;
            return !target.Installed || target.Legacy || target.Current() < item.Version;
        }
        void ShowMarket()
        {
            market.Children.Clear();
            foreach (var item in feed.OrderByDescending(x => new OptionalPackage(root, x.Spec).Installed))
            {
                try
                {
                    if (!Available(item, false)) continue;
                    bool installed = new OptionalPackage(root, item.Spec).Installed;
                    string verb = installed ? "在线更新" : "在线安装";
                    var button = new Button { Content = $"{verb}  ·  {item.Spec.Title}  {item.Version}" };
                    button.Click += async (_, _) => await RunMarket(item, false);
                    market.Children.Add(button);
                }
                catch (Exception) { market.Children.Add(new TextBlock { Text = item.Spec.Title + " 本地校验异常，请先修复。" }); }
            }
        }
        async Task RunMarket(MarketItem? selected, bool automatic)
        {
            if (pending != null) return;
            using var operation = new CancellationTokenSource();
            pending = operation;
            checkMarket.IsEnabled = marketHost.IsEnabled = install.IsEnabled = auto.IsEnabled = listHost.IsEnabled = false;
            cancel.IsEnabled = true;
            progress.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            progress.IsIndeterminate = true;
            int count = 0;
            bool restart = false;
            try
            {
                if (selected == null)
                {
                    info.Text = "正在获取插件市场目录…";
                    feed = await MarketItem.Fetch(operation.Token);
                    operation.Token.ThrowIfCancellationRequested();
                    ShowMarket();
                    info.Text = $"市场收录 {feed.Count - 1} 个普通插件。可安装或更新的项目共 {market.Children.Count} 个。";
                    if (!automatic) return;
                }
                foreach (var item in feed)
                {
                    if (selected != null && selected != item) continue;
                    if (!Available(item, automatic)) continue;
                    info.Text = $"正在下载 {item.Spec.Title} {item.Version}…";
                    progress.IsIndeterminate = false;
                    progress.Value = 0;
                    var reporter = new Progress<double>(v => { if (pending == operation) progress.Value = v; });
                    await item.Apply(root, reporter, operation.Token);
                    _pluginAssemblies.Remove(item.Spec.Id);
                    count++;
                    restart |= item.Spec == OptionalPackage.Panel;
                }
                info.Text = count == 0 ? "没有需要更新的已启用项目。" : $"已完成 {count} 项安装或更新。";
            }
            catch (OperationCanceledException) { info.Text = operation.IsCancellationRequested ? "已取消后续下载。" : "网络超时，请重试。"; }
            catch (HttpRequestException) { info.Text = "暂时无法连接 GitHub。仍可使用本地安装。"; }
            catch (Exception ex) { info.Text = "未完成全部操作。" + ex.Message; }
            finally
            {
                pending = null;
                checkMarket.IsEnabled = marketHost.IsEnabled = install.IsEnabled = auto.IsEnabled = listHost.IsEnabled = true;
                cancel.IsEnabled = false;
                progress.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                if (count > 0) Refresh();
                if (restart) info.Text += " 关闭并重新打开设置以加载新面板。";
            }
        }
        checkMarket.Click += async (_, _) => await RunMarket(null, false);
        bool checkedOnce = false;
        panel.Loaded += async (_, _) =>
        {
            if (checkedOnce || auto.IsChecked != true) return;
            checkedOnce = true;
            await RunMarket(null, true);
        };
        void Change(Action action)
        {
            try { action(); Refresh(); }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        void Refresh()
        {
            status.Text = "选择配套的 .jincplugin 文件安装。停用或卸载前请先保存编辑。";
            ShowMarket();
            list.Children.Clear();
            foreach (var spec in OptionalPackage.ListPlugins(root))
            {
                var package = new OptionalPackage(root, spec);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var slot = new StackPanel();
                string state = !package.Installed ? "未安装" : package.Enabled ? "已启用" : "已停用";
                if (package.Legacy) { state += "（兼容旧版）"; }
                else if (package.Installed)
                {
                    try { state += " · " + package.Current(); }
                    catch (Exception) { state = "校验失败，请卸载后重新安装"; }
                }
                list.Children.Add(new TextBlock { Text = $"{spec.Title}  ·  {state}", FontSize = 16 });
                if (spec.Id == "Battery")
                {
                    list.Children.Add(new TextBlock { Text = "基于 Octans，仅补充设备电量，开关会在下次轮询时生效。Windows 基础读数保留。" });
                }
                if (spec.Id == "Battery") AddProject(list, "s0ng1v/Octans");
                if (!package.Installed) continue;
                if (package.Enabled && spec.Entry is string entryName)
                {
                    var open = new Button { Content = "打开" };
                    open.Click += (_, _) =>
                    {
                        if (slot.Children.Count > 0) return;
                        try
                        {
                            byte[] bytes = package.Read();
                            if (!_pluginAssemblies.TryGetValue(spec.Id, out var assembly))
                            {
                                assembly = Assembly.Load(bytes);
                                _pluginAssemblies.Add(spec.Id, assembly);
                            }
                            var create = assembly.GetType(entryName, true)!.GetMethod("Create", BindingFlags.Static | BindingFlags.Public)!;
                            string data = spec.Id == "WishWall" ? root : Path.Combine(root, "Data", spec.Id);
                            Directory.CreateDirectory(data);
                            slot.Children.Add((StackPanel)create.Invoke(null, [data])!);
                        }
                        catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
                    };
                    actions.Children.Add(open);
                }
                var update = new Button { Content = "本地更新" };
                update.Click += async (_, _) => await PickAsync(spec);
                actions.Children.Add(update);
                var toggle = new Button { Content = package.Enabled ? "停用" : "启用" };
                toggle.Click += (_, _) => Change(() => package.SetEnabled(!package.Enabled));
                actions.Children.Add(toggle);
                if (!package.Legacy)
                {
                    var remove = new Button { Content = "卸载并保留数据" };
                    remove.Click += (_, _) => Change(package.Remove);
                    actions.Children.Add(remove);
                }
                list.Children.Add(actions);
                list.Children.Add(slot);
            }
        }
        async Task PickAsync(PluginSpec? expected)
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(windowId);
                picker.FileTypeFilter.Add(".jincplugin");
                var result = await picker.PickSingleFileAsync();
                if (result == null) return;
                var selected = OptionalPackage.Install(root, result.Path, expected);
                _pluginAssemblies.Remove(selected.Id);
                Refresh();
                status.Text = selected.Title + " 已安装，原有启停状态已保留。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        install.Click += async (_, _) => await PickAsync(null);
        void AddProject(StackPanel parent, string project)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var check = new Button { Content = "检查更新" };
            var info = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            row.Children.Add(ProjectLink("查看项目", "https://github.com/" + project, status));
            row.Children.Add(check);
            parent.Children.Add(row);
            parent.Children.Add(info);
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                info.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                info.Text = "正在检查上游发布…";
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{project}/releases/latest");
                    request.Headers.UserAgent.ParseAdd("JincDesktop/0.2");
                    using var response = await PluginUpdatesClient.SendAsync(request);
                    if ((int)response.StatusCode is 403 or 429)
                    {
                        info.Text = "GitHub 暂时限制了请求。请稍后重试，或点“查看项目”查看 Releases。";
                        return;
                    }
                    response.EnsureSuccessStatusCode();
                    using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                    info.Text = $"{project} 上游最新发布为 {tag}。桌面插件需使用单独适配的签名包。";
                }
                catch (Exception) { info.Text = "暂时无法读取发布信息，请检查网络或点击“查看项目”。"; }
                finally { check.IsEnabled = true; }
            };
        }
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toolbar.Children.Add(checkMarket);
        toolbar.Children.Add(install);
        toolbar.Children.Add(cancel);
        panel.Children.Add(toolbar);
        panel.Children.Add(auto);
        panel.Children.Add(progress);
        panel.Children.Add(info);
        panel.Children.Add(marketHost);
        panel.Children.Add(ProjectLink("插件许愿墙 · 提交建议", "https://github.com/DXX-JINC/jinc-plugins/issues/new?template=plugin-request.md", status));
        panel.Children.Add(status);
        panel.Children.Add(listHost);
        static Button ProjectLink(string title, string url, TextBlock message)
        {
            var link = new Button { Content = title };
            link.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { message.Text = ex.Message; }
            };
            return link;
        }
        panel.Children.Add(new TextBlock { Text = "AirFlash 隔空播放 · HomePod 支持尚在计划中" });
        AddProject(panel, "Ding-Kyoma/AirFlash");
        Refresh();
        return panel;
    }
}
