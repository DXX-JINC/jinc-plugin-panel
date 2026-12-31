using Jinc.Binary;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using System.Security.Principal;

namespace Jinc.Settings;

public sealed partial class PluginPanelView
{
    private const string BinaryWarning = "本地二进制插件可用当前用户权限读写文件并访问网络。签名只核对来源和文件完整性，不提供权限沙箱。设置页在设置进程内运行，常驻组件可随桌面启动。";

    private static void CheckBinaryUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException("请以普通用户运行设置后操作本地插件。");
        }
    }

    private static void ValidateBinaryPage(LocalPackage package)
    {
        CheckBinaryUser();
        var page = new PageContext(package);
        try { _ = page.Entry(typeof(StackPanel)); }
        finally { page.Unload(); }
    }

    private void BinarySection(string root, StackPanel list, TextBlock status, Action refresh, Microsoft.UI.WindowId window)
    {
        var control = new ResidentControl(root);
        var store = new BinaryStore(root, control);
        status.Text = "仅手动操作 .jincbin。官方组件（Official）及社区文字卡片仍从原入口安装。";
        list.Children.Add(Line(BinaryWarning));
        void ButtonFor(string title, Func<Task> action)
        {
            var button = new Button { Content = title };
            button.Click += async (_, _) =>
            {
                list.IsHitTestVisible = false;
                try
                {
                    CheckBinaryUser();
                    await action();
                }
                catch (Exception ex) { refresh(); status.Text = "操作未完成 · " + ex.GetBaseException().Message; }
                finally { list.IsHitTestVisible = true; }
            };
            list.Children.Add(button);
        }
        bool developer = store.DeveloperMode;
        ButtonFor(developer ? "关闭开发者模式并停用未签名插件" : "开启开发者模式（当前关闭）", async () =>
        {
            if (!developer && !await Confirm(list, "允许手动导入未签名二进制包？", BinaryWarning + "\n未签名包无法核实作者。")) return;
            ReleaseViews();
            await Task.Run(() => store.SetDeveloper(!developer));
            refresh();
        });
        ButtonFor("安装或更新本地二进制插件", async () =>
        {
            var picker = new FileOpenPicker(window);
            picker.FileTypeFilter.Add(".jincbin");
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            var package = await Task.Run(() => LocalPackage.InspectFile(file.Path, store.DeveloperMode));
            var m = package.Info;
            var x = package.Identity;
            bool unsigned = x.Trust == LocalTrust.LocalUnsigned;
            string text = $"{m.Name} · {m.Id} · {m.Version}\n{m.Kind} · {x.Trust}\n发布者自述 · {m.Publisher}\n公钥指纹 · {x.Fingerprint ?? "无签名"}\n入口 · {m.Entry} {m.EntryType}\n参数 · {string.Join(" ", m.Arguments)}\n包 SHA-256 · {x.PackageHash}\n\n{BinaryWarning}";
            if (!await Confirm(list, unsigned ? "警告 · 执行未签名代码？" : "确认安装并允许执行本地插件？", text)) return;
            ReleaseViews();
            await Task.Run(() => store.Install(package, x.PackageHash, unsigned, ValidateBinaryPage));
            refresh();
            status.Text = "已安装 · " + m.Id;
        });
        ButtonFor("刷新状态", () => { refresh(); return Task.CompletedTask; });
        foreach (var record in store.List().OrderBy(r => r.Removed).ThenBy(r => r.Name))
        {
            var x = record.Identity;
            string state = record.Removed ? "已卸载 · 保留数据" : !record.Enabled ? "已停用" :
                x.Kind == "resident" ? control.Status(x.Id) : "已启用";
            list.Children.Add(Line($"{record.Name} · {x.Version} · {state}\n{x.Id} · {x.Kind} · {x.Trust}\n{record.Publisher} · {x.Fingerprint ?? "未签名"}"));
            if (!record.Removed)
            {
                if (record.Enabled && x.Kind == "settings")
                {
                    var slot = new StackPanel();
                    ButtonFor("打开设置页", () =>
                    {
                        if (slot.Children.Count != 0) return Task.CompletedTask;
                        var package = store.Verified(record);
                        var context = new PageContext(package);
                        _opened.Add("local:" + x.Id, (context, slot));
                        var entry = context.Entry(typeof(StackPanel));
                        var view = (StackPanel?)entry.Invoke(null, [store.Data(x)]);
                        slot.Children.Add(view ?? throw new InvalidDataException("设置页返回空视图"));
                        return Task.CompletedTask;
                    });
                    list.Children.Add(slot);
                }
                ButtonFor(record.Enabled ? "停用" : "启用", async () =>
                {
                    ReleaseViews();
                    await Task.Run(() => store.Enable(record, !record.Enabled, ValidateBinaryPage));
                    refresh();
                });
                ButtonFor("卸载并保留数据", async () =>
                {
                    ReleaseViews();
                    await Task.Run(() => store.Uninstall(record));
                    refresh();
                });
            }
            ButtonFor("彻底删除此插件与数据", async () =>
            {
                if (!await Confirm(list, "不可撤销", "将删除 " + x.Id + " 的本地包、专用数据和日志。")) return;
                ReleaseViews();
                await Task.Run(() => store.Uninstall(record, true));
                refresh();
            });
        }
    }
}

