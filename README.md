# jinc 插件面板

jinc 桌面的 WinUI 插件管理组件。可以查看已安装插件、安装本地包、启用或停用插件、保留数据卸载，以及查看 Octans 和 AirFlash 的上游发布版本。面板与桌面分别维护版本号。

**当前源码版本为 0.2.3。** 面板需要支持“更新面板”的 jinc 桌面宿主。只显示“安装本地插件”的早期 0.2.0 测试版需要先更新宿主。面板无法独立启动。

## 使用

1. 在桌面设置的“插件”页选择“更新面板”，打开维护者发布的面板签名包。切换前请保存未提交的编辑。
2. 普通插件使用“安装本地插件”，已安装的插件使用“本地更新”。停用状态会在兼容更新后保留。
3. 要撤回外部面板，选择“恢复内置版”。这会移除外部面板，保留普通插件和数据。

“检查上游版本”查询对应项目的 GitHub Releases。上游版本与 jinc 适配包各自编号。查询结果缓存 5 分钟，访问受限时缓存 1 分钟。可点“发行页”直接查看。AirFlash 链接用于跟踪上游，面板本身不提供 HomePod 投送。

## 项目致谢

感谢每一位为 jinc 桌面及其插件提供帮助的原项目开发者、维护者和贡献者。你们公开的源码、文档和设备测试经验，让我们能在已有成果上继续开发。

- **[Vitro Desktop](https://github.com/shiyi-0x7f/vitro-desktop)** · 感谢 [拾壹0x7f](https://github.com/shiyi-0x7f) 和所有贡献者。jinc 桌面及这套插件面板都建立在你们的工作之上。
- **[Atrium Desktop](https://github.com/wynter-yaxley/atrium-desktop)** · 感谢 [wynter-yaxley](https://github.com/wynter-yaxley) 和所有贡献者分享桌面交互设计、源码与测试。
- **[Octans](https://github.com/s0ng1v/Octans)** · 感谢 [s0ng1v](https://github.com/s0ng1v) 和所有贡献者持续完善外设支持。Jinc Battery 基于 Octans 的命令行版本开发，为桌面补充外设电量信息。
- **[AirFlash](https://github.com/Ding-Kyoma/AirFlash)** · 感谢 [Ding-Kyoma](https://github.com/Ding-Kyoma) 和所有贡献者分享 Windows 上的 AirPlay 音频投送实现。jinc 已提供项目和版本查询入口，HomePod 投送仍在接入计划中。

欢迎前往这些项目的主页，给开发者点亮一颗 Star，或分享你的设备测试结果。

## 在线插件市场

0.2.2 用户可点“检查插件市场”更新。更早版本请使用“更新面板”手动安装 0.2.3。目录位于 [jinc-plugins](https://github.com/DXX-JINC/jinc-plugins)，只显示适用的新版或可安装项目。面板自身更新后请重新打开设置。检查市场不等于检查上游项目。

自动更新默认关闭。开启后，面板首次加载时尝试更新已启用且非旧版兼容的项目和面板。不会自动安装新项目，停用项可以手动更新。下载可取消，已完成的项目保留。切换或更新前请保存编辑。

仅接受指定仓库的 Windows x64 发行包。目录提供三段版本、文件长度和 SHA-256。安装时还要匹配内置公钥的签名、组件标识和签名版本。单包上限 4 MiB。更多说明见 SECURITY.md。

## 从源码构建

使用 Windows x64 和 global.json 指定的 .NET 10 SDK 补丁系列。首次还原需要 NuGet 包源或已填充的本机缓存。

~~~powershell
dotnet restore PluginPanel.csproj --locked-mode
dotnet build PluginPanel.csproj -c Release --no-restore
~~~

输出位于 `bin/Release/net10.0-windows10.0.26100.0/win-x64/PluginPanel.dll`。构建结果是 DLL，安装入口只接受签名包。原始 DLL 改名后无法安装。仓库提供宿主验签用的公开密钥及首版电量和许愿墙包的兼容校验值，不包含发布私钥。维护者在独立环境中审核 DLL 并签名。

## 接口和兼容性

- 面板包类型为 `JINC020M`，入口为 `Jinc.Settings.PluginPanelView` 的公开实例方法 `StackPanel Create(string root, Microsoft.UI.WindowId windowId)`。
- 独立设置页包类型为 `JINC020P`，入口为 `Jinc.Settings.Entry` 的 `public static StackPanel Create(string dataDirectory)`。扩展标识由 1 至 32 个小写英文字母、数字或短横线组成，首字符必须为字母。更新时应保持标识不变。
- 同一接口下的面板布局、排序和检查逻辑可以单独更新。新增系统级操作或更改加载接口可能需要同步更新桌面宿主。
- 面板与设置页扩展在设置进程中运行，没有权限沙箱。详见[安全与隐私](SECURITY.md)。

## 来源与许可证

维护者为 [JINC（DXX-JINC）](https://github.com/DXX-JINC)。本组件从 jinc 桌面拆分，源自拾壹0x7f 的 [Vitro Desktop](https://github.com/shiyi-0x7f/vitro-desktop/commit/323300a5cb17310794d2c67fb9a09a7b8f1f19ce)。2026-12-27 的修改包括独立面板、插件管理、签名包识别与上游版本检查。

本项目使用 [GNU AGPL-3.0-only](LICENSE)。保留[原作者和 Atrium Desktop 的版权、许可及致谢](ACKNOWLEDGMENTS.md)。致谢文件中提及的完整桌面资源并未随此仓库分发。另见[构建依赖](DEPENDENCIES.md)和[贡献指南](CONTRIBUTING.md)。
