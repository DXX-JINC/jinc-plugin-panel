using System.Reflection;
using System.Runtime.Loader;
using Microsoft.UI.Xaml.Controls;

namespace Jinc.Settings;

public sealed partial class PluginPanelView
{
    private readonly Dictionary<string, (AssemblyLoadContext Context, StackPanel Slot)> _opened = new(StringComparer.Ordinal);

    private void ReleaseViews()
    {
        foreach (var (context, slot) in _opened.Values)
        {
            var view = slot.Children.FirstOrDefault();
            slot.Children.Clear();
            try { (view as IDisposable)?.Dispose(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally { context.Unload(); }
        }
        _opened.Clear();
    }

    public StackPanel Create(string root, Microsoft.UI.WindowId windowId)
    {
        var panel = new StackPanel { Spacing = 12 };
        var status = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        var install = new Button { Content = "安装本地插件" };
        var list = new StackPanel { Spacing = 12 };
        var section = new ComboBox { MinWidth = 152 };
        foreach (string title in new[] { "已安装", "插件市场", "可用更新", "残留数据", "开发者", "本地二进制插件" }) section.Items.Add(title);
        section.SelectedIndex = 0;
        var market = new StackPanel { Spacing = 8 };
        var marketHost = new ContentControl { Content = market, HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        var listHost = new ContentControl { Content = list, HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        var checkMarket = new Button { Content = "检查插件市场" };
        var cancel = new Button { Content = "取消", IsEnabled = false };
        var progress = new ProgressBar { Maximum = 100, Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
        var info = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        string autoFile = Path.Combine(root, "market-auto.enabled");
        var auto = new CheckBox { Content = "打开设置时自动检查并更新已启用的插件和面板", IsChecked = File.Exists(autoFile) };
        string mirrorFile = Path.Combine(root, "market-mirrors.txt");
        string[] mirrors = [];
        try { mirrors = MirrorSources.Load(mirrorFile); }
        catch (Exception) { info.Text = "无法读取备用地址，暂时只使用 GitHub。"; }
        var mirrorBox = new TextBox
        {
            Header = "备用 HTTPS 目录（可选，每行一个，最多两个）",
            AcceptsReturn = true,
            Text = string.Join(Environment.NewLine, mirrors),
            MaxLength = 2052,
            PlaceholderText = "留空仅使用 GitHub，勿填写密码或令牌"
        };
        var saveMirrors = new Button { Content = "保存并检查线路" };
        var options = new StackPanel { Spacing = 8 };
        options.Children.Add(new TextBlock
        {
            Text = "优先使用 GitHub，响应慢或连接失败时自动尝试备用源。仅填写可信的镜像目录。清空并保存可关闭备用源。",
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
        });
        options.Children.Add(mirrorBox);
        options.Children.Add(saveMirrors);
        var routes = new Expander { Header = "插件下载线路", Content = options, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        var route = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        bool offline = false;
        string preferred = MarketItem.Primary;
        var feed = new List<MarketItem>();
        var running = new Version(0, 2, 6);
        var currentPanel = new Version(running.Major, running.Minor, running.Build);
        CancellationTokenSource? pending = null;
        cancel.Click += (_, _) => pending?.Cancel();
        panel.Unloaded += (_, _) => { pending?.Cancel(); ReleaseViews(); };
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
            if (section.SelectedIndex is not (1 or 2)) return;
            foreach (var item in feed.OrderByDescending(x => new OptionalPackage(root, x.Spec).Installed))
            {
                try
                {
                    if (!Available(item, false)) continue;
                    bool installed = new OptionalPackage(root, item.Spec).Installed;
                    if (installed != (section.SelectedIndex == 2)) continue;
                    string verb = installed ? "在线更新" : "在线安装";
                    var button = new Button { IsEnabled = !offline, Content = $"{(offline ? "缓存" : verb)}  ·  {item.Spec.Title}  {item.Version}" };
                    button.Click += async (_, _) => await RunMarket(item, false);
                    market.Children.Add(button);
                }
                catch (Exception) { market.Children.Add(new TextBlock { Text = item.Spec.Title + " 本地校验异常，请先修复。" }); }
            }
        }
        async Task RunMarket(MarketItem? selected, bool automatic)
        {
            if (pending != null || (selected != null && offline)) return;
            using var operation = new CancellationTokenSource();
            pending = operation;
            routes.IsEnabled = section.IsEnabled = checkMarket.IsEnabled = marketHost.IsEnabled = install.IsEnabled = auto.IsEnabled = listHost.IsEnabled = false;
            cancel.IsEnabled = true;
            progress.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            progress.IsIndeterminate = true;
            int count = 0;
            bool restart = false;
            string used = "";
            try
            {
                if (selected == null)
                {
                    info.Text = "正在获取插件市场目录…";
                    var snapshot = await MarketItem.RefreshAsync(root, mirrors, operation.Token);
                    feed = snapshot.Items;
                    preferred = snapshot.Source;
                    offline = snapshot.Offline;
                    route.Text = snapshot.Description;
                    operation.Token.ThrowIfCancellationRequested();
                    Refresh();
                    if (offline) { info.Text = "连接失败，已暂停在线更新。"; return; }
                    info.Text = $"已刷新目录，共 {feed.Count - 1} 个普通插件。";
                    if (!automatic) return;
                }
                foreach (var item in feed)
                {
                    if (selected != null && selected != item) continue;
                    if (!Available(item, automatic)) continue;
                    info.Text = $"正在下载 {item.Spec.Title} {item.Version}…";
                    progress.IsIndeterminate = false;
                    progress.Value = 0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var reporter = new Progress<double>(v =>
                    {
                        if (pending != operation) return;
                        if (v == 0) clock.Restart();
                        progress.Value = v;
                        info.Text = item.Spec.Title + " · " + MirrorSources.Transfer((int)v, item.Size, clock.Elapsed);
                    });
                    used = await item.ApplyFromAsync(root, preferred, mirrors, reporter, operation.Token);
                    count++;
                    restart |= item.Spec == OptionalPackage.Panel;
                }
                info.Text = count == 0 ? "没有需要更新的已启用项目。" : $"已完成 {count} 项安装或更新。下载线路 {used}";
            }
            catch (OperationCanceledException) { info.Text = operation.IsCancellationRequested ? "已取消后续下载。" : "网络超时，请重试。"; }
            catch (HttpRequestException) { info.Text = "下载线路暂时不可用，仍可使用本地安装。"; }
            catch (Exception ex) { info.Text = "未完成全部操作。" + ex.Message; }
            finally
            {
                pending = null;
                routes.IsEnabled = section.IsEnabled = checkMarket.IsEnabled = marketHost.IsEnabled = install.IsEnabled = auto.IsEnabled = listHost.IsEnabled = true;
                cancel.IsEnabled = false;
                progress.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                if (count > 0) Refresh();
                if (restart) info.Text += " 关闭并重新打开设置以加载新面板。";
            }
        }
        saveMirrors.Click += async (_, _) =>
        {
            try
            {
                string[] next = MirrorSources.Parse(mirrorBox.Text);
                MirrorSources.Save(mirrorFile, next);
                mirrors = next;
                preferred = MarketItem.Primary;
                feed.Clear();
                route.Text = "";
                Refresh();
                await RunMarket(null, false);
            }
            catch (Exception ex) { info.Text = ex.Message; }
        };
        checkMarket.Click += async (_, _) =>
        {
            if (section.SelectedIndex is not (1 or 2)) section.SelectedIndex = 2;
            await RunMarket(null, false);
        };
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
        async Task ConfirmRemoval(PluginSpec spec, OptionalPackage package, bool retained)
        {
            try
            {
                var confirm = new ContentDialog
                {
                    XamlRoot = panel.XamlRoot,
                    Title = (retained ? "清理数据 · " : "卸载 · ") + spec.Title,
                    Content = retained ? "将永久删除该插件保留的本地数据，无法撤销。" :
                        "保留数据后，重新安装可继续使用原设置。彻底卸载会永久删除该插件的本地数据，包括未提交的草稿。请先保存编辑。",
                    PrimaryButtonText = retained ? "永久删除" : "卸载并保留数据",
                    SecondaryButtonText = retained ? "" : "彻底卸载",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Close
                };
                var result = await confirm.ShowAsync();
                if (result == ContentDialogResult.None) return;
                if (retained && package.Installed) throw new IOException("插件已重新安装，请刷新页面。");
                if (retained || result == ContentDialogResult.Secondary) package.Purge();
                else package.Remove();
                Refresh();
                status.Text = retained ? "已清理所选插件的数据。" : package.HasData ? "已卸载。个人设置可在「残留数据」中清理。" : "已卸载。";
            }
            catch (Exception ex) { Refresh(); status.Text = "操作未完成。" + ex.GetBaseException().Message; }
        }
        void Refresh()
        {
            try { ShowSection(); }
            catch (Exception ex) { status.Text = "读取插件目录失败。" + ex.GetBaseException().Message; }
        }
        void ShowSection()
        {
            status.Text = "选择配套的 .jincplugin 文件安装。停用或卸载前请先保存编辑。";
            ShowMarket();
            ReleaseViews();
            list.Children.Clear();
            if (section.SelectedIndex == 5)
            {
                BinarySection(root, list, status, Refresh, windowId);
                return;
            }
            try { CommunitySection(root, section.SelectedIndex, list, status, Refresh, mirrors, windowId); }
            catch (Exception e) { list.Children.Add(Line("社区数据读取失败 · " + e.Message)); }
            if (section.SelectedIndex == 4) return;
            if (section.SelectedIndex == 3)
            {
                status.Text = "仅列出已卸载插件保留的本地数据。清理后无法恢复。";
                foreach (var retained in OptionalPackage.Retained(root))
                {
                    var item = new OptionalPackage(root, retained);
                    var clean = new Button { Content = "清理数据  ·  " + retained.Title };
                    clean.Click += async (_, _) => await ConfirmRemoval(retained, item, true);
                    list.Children.Add(clean);
                }
                if (list.Children.Count == 0) status.Text = "未发现已卸载插件的保留数据。";
                return;
            }
            if (section.SelectedIndex == 2)
            {
                status.Text = feed.Count == 0 ? "点击「检查插件市场」获取可用更新。" :
                    market.Children.Count == 0 ? "当前目录中没有可用更新。" : "仅显示已安装插件和面板的可用更新。";
                return;
            }
            if (section.SelectedIndex == 1)
            {
                status.Text = "点击「检查插件市场」获取在线安装包，也可使用本地签名包。";
                list.Children.Add(ProjectLink("插件许愿墙 · 提交建议", "https://github.com/DXX-JINC/jinc-plugins/issues/new?template=plugin-request.md", status));
                list.Children.Add(new TextBlock { Text = "AirFlash 隔空播放 · 暂未接入" });
                AddProject(list, "Ding-Kyoma/AirFlash");
            }
            foreach (var spec in OptionalPackage.ListPlugins(root))
            {
                var package = new OptionalPackage(root, spec);
                if (package.Installed != (section.SelectedIndex == 0)) continue;
                if (!package.Installed && feed.Any(x => x.Spec.Id == spec.Id)) continue;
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
                            if (_opened.ContainsKey(spec.Id)) return;
                            var context = new AssemblyLoadContext(spec.Id, isCollectible: true);
                            _opened.Add(spec.Id, (context, slot));
                            var assembly = context.LoadFromStream(new MemoryStream(bytes, writable: false));
                            var create = assembly.GetType(entryName, true)!.GetMethod("Create", BindingFlags.Static | BindingFlags.Public)!;
                            string data = spec.Id == "WishWall" ? root : Path.Combine(root, "Data", spec.Id);
                            OptionalPackage.CheckPath(data);
                            Directory.CreateDirectory(data);
                            slot.Children.Add((StackPanel)create.Invoke(null, [data])!);
                        }
                        catch (Exception ex)
                        {
                            if (_opened.Remove(spec.Id, out var failed)) failed.Context.Unload();
                            status.Text = ex.GetBaseException().Message;
                        }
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
                    var remove = new Button { Content = "卸载…" };
                    remove.Click += async (_, _) => await ConfirmRemoval(spec, package, false);
                    actions.Children.Add(remove);
                }
                list.Children.Add(actions);
                list.Children.Add(slot);
            }
            if (section.SelectedIndex == 0 && list.Children.Count == 0)
                status.Text = "还没有安装插件。请切换到「插件市场」或安装本地插件。";
        }
        async Task PickAsync(PluginSpec? expected)
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(windowId);
                picker.FileTypeFilter.Add(".jincplugin");
                var result = await picker.PickSingleFileAsync();
                if (result == null) return;
                if (expected == null && new FileInfo(result.Path).Length <= 32768)
                {
                    byte[] bytes = CommunityStore.ReadFile(result.Path, 32768);
                    if (!System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 5)).StartsWith("JINC0"))
                    {
                        if (await Preview(panel, root, bytes)) { section.SelectedIndex = 0; Refresh(); status.Text = "已安装，请重新打开相应菜单查看。"; }
                        return;
                    }
                }
                var selected = OptionalPackage.Install(root, result.Path, expected);
                section.SelectedIndex = 0;
                Refresh();
                status.Text = selected.Title + " 已安装，原有启停状态已保留。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        install.Click += async (_, _) => await PickAsync(null);
        void AddProject(StackPanel parent, string project)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var check = new Button { Content = "检查上游版本" };
            var info = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            row.Children.Add(ProjectLink("查看项目", "https://github.com/" + project, status));
            row.Children.Add(check);
            row.Children.Add(ProjectLink("发行页", "https://github.com/" + project + "/releases", status));
            parent.Children.Add(row);
            parent.Children.Add(info);
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                info.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                info.Text = "正在检查上游发布…";
                try
                {
                    info.Text = await UpstreamRelease.Check(project);
                }
                catch (Exception) { info.Text = "暂时无法读取发布信息，请检查网络或点击“查看项目”。"; }
                finally { check.IsEnabled = true; }
            };
        }
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toolbar.Children.Add(checkMarket);
        toolbar.Children.Add(install);
        toolbar.Children.Add(cancel);
        section.SelectionChanged += (_, _) => { info.Text = ""; Refresh(); };
        panel.Children.Add(section);
        panel.Children.Add(toolbar);
        panel.Children.Add(auto);
        panel.Children.Add(routes);
        panel.Children.Add(route);
        panel.Children.Add(progress);
        panel.Children.Add(info);
        panel.Children.Add(marketHost);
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
        Refresh();
        return panel;
    }
}
