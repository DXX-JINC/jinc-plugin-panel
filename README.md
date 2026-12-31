# jinc 插件面板 0.2.6

**[jinc 桌面 0.2.6](https://github.com/DXX-JINC/jinc-desktop/releases/tag/v0.2.6) 已内置本版面板。** 如果你使用旧版桌面，请先升级桌面。面板不能单独启动。

[面板发行页](https://github.com/DXX-JINC/jinc-plugin-panel/releases/tag/v0.2.6) · [插件市场](https://github.com/DXX-JINC/jinc-plugins/) · [上架审核](https://github.com/DXX-JINC/jinc-plugins/blob/main/REVIEW.md)

## 使用社区卡片

1. 打开 **设置 → 插件 → 安装本地插件**，选择社区卡片的 `.jincplugin` 文件。
2. 核对作者、内容和展示位置。只勾选希望展示的位置，再确认安装。选择桌面便笺后，在一张便笺中输入 `@jinc`。
3. 在“已安装”中可撤销单个位置的授权、停用或删除卡片。若保留了上一版，可回退并重新授权。
4. 点击“检查社区更新”获取已审核的目录，再自行确认安装。离线时可选择“导入离线审核目录”。

卡片 API 1 只支持文字展示，不执行第三方 DLL 或 EXE。未签名卡片无法核实作者。开发者可以自行分发卡片，进入社区市场须经维护者审核。

## 管理面板和官方插件

1. 在桌面设置的“插件”页选择“更新面板”，打开维护者发布的面板签名包。切换前请保存未提交的编辑。
2. 普通插件使用“安装本地插件”，已安装的插件使用“本地更新”。停用状态会在兼容更新后保留。
3. 要撤回外部面板，选择“恢复内置版”。这会移除外部面板，保留普通插件和数据。

“检查上游版本”查询对应项目的 GitHub Releases。上游版本与 jinc 适配包各自编号。查询结果缓存 5 分钟，访问受限时缓存 1 分钟。可点“发行页”直接查看。AirFlash 链接用于跟踪上游，面板本身不提供 HomePod 投送。

## 管理插件和个人数据

- “已安装”只显示已装插件，包含已停用的项目。停用电量插件后，下一次轮询生效。
- “插件市场”提供可安装项目和上游信息。“可用更新”显示目录中与本机匹配的新版插件和面板。点击“检查插件市场”刷新目录。
- “卸载并保留数据”会留下个人设置。“残留数据”可单独清理已卸载扩展的专用目录以及许愿墙的本地草稿和仓库配置。
- “彻底卸载”会永久删除上述数据，无法撤销。已发布到 GitHub 的内容不会受影响。为防止旧版内置电量工具自动重新启用，卸载时会留下空的 Battery.removed 标记。
- 新版电量插件校验完成后，面板会清理这次更新生成的旧文件。早期面板留下的历史备份可以在桌面的存储管理中检查。

## 项目致谢

感谢每一位为 jinc 桌面及其插件提供帮助的原项目开发者、维护者和贡献者。你们公开的源码、文档和设备测试经验，让我们能在已有成果上继续开发。

- **[Vitro Desktop](https://github.com/shiyi-0x7f/vitro-desktop)** · 感谢 [拾壹0x7f](https://github.com/shiyi-0x7f) 和所有贡献者。jinc 桌面及这套插件面板都建立在你们的工作之上。
- **[Atrium Desktop](https://github.com/wynter-yaxley/atrium-desktop)** · 感谢 [wynter-yaxley](https://github.com/wynter-yaxley) 和所有贡献者分享桌面交互设计、源码与测试。
- **[Octans](https://github.com/s0ng1v/Octans)** · 感谢 [s0ng1v](https://github.com/s0ng1v) 和所有贡献者持续完善外设支持。Jinc Battery 基于 Octans 的命令行版本开发，为桌面补充外设电量信息。
- **[AirFlash](https://github.com/Ding-Kyoma/AirFlash)** · 感谢 [Ding-Kyoma](https://github.com/Ding-Kyoma) 和所有贡献者分享 Windows 上的 AirPlay 音频投送实现。jinc 已提供项目和版本查询入口，HomePod 投送仍在接入计划中。

欢迎前往这些项目的主页，给开发者点亮一颗 Star，或分享你的设备测试结果。

## 在线插件市场

官方插件使用“检查插件市场”，社区卡片使用“检查社区更新”。旧版目录保留兼容面板信息。桌面 0.2.6 用户不需要安装旧面板。官方插件目录位于 [jinc-plugins](https://github.com/DXX-JINC/jinc-plugins)，只显示适用的新版或可安装项目。面板自身更新后请重新打开设置。检查市场不等于检查上游项目。

以下自动更新和下载规则适用于官方组件。自动更新默认关闭。开启后，面板首次加载时尝试更新已启用且非旧版兼容的项目和面板。不会自动安装新项目，停用项可以手动更新。下载可取消，已完成的项目保留。切换或更新前请保存编辑。

### 插件下载线路

默认只连接 GitHub。展开“插件下载线路”可填写最多两个可信的 HTTPS 目录，每行一个。点击“保存并检查线路”后生效。清空后保存可关闭。主源较慢或失败时会自动尝试备用源，界面显示实际线路和目录请求时间。安装包逐条线路下载，显示平均速度和预计剩余时间。不能在地址中写入登录信息、查询参数或片段。

镜像目录应直接提供 catalog.json 与其中列出的原名 .jincplugin 文件。目录内的 url 字段仍须保留官方 GitHub 地址。版本检查、项目主页和第三方上游发行页仍使用 GitHub。没有预置第三方代理。无法获取有效目录时，最近一次成功读取的目录仅供浏览，不会从离线缓存安装或自动更新。

仅接受符合指定仓库路径规范的 Windows x64 发行包。目录提供三段版本、文件长度和 SHA-256。安装时还要匹配内置公钥的签名、组件标识和签名版本。单包上限 4 MiB。更多说明见 SECURITY.md。

## 从源码构建

使用 Windows x64 和 global.json 指定的 .NET 10 SDK 补丁系列。首次还原需要 NuGet 包源或已填充的本机缓存。

~~~powershell
dotnet restore PluginPanel.csproj --locked-mode
dotnet build PluginPanel.csproj -c Release --no-restore
~~~

输出位于 `bin/Release/net10.0-windows10.0.26100.0/win-x64/PluginPanel.dll`。构建结果是 DLL，面板更新入口只接受官方签名包。原始 DLL 改名后无法安装。仓库提供宿主验签用的公开密钥及首版电量和许愿墙包的兼容校验值，不包含发布私钥。维护者在独立环境中审核 DLL 并签名。

## 接口和兼容性

- 面板包类型为 `JINC020M`，入口为 `Jinc.Settings.PluginPanelView` 的公开实例方法 `StackPanel Create(string root, Microsoft.UI.WindowId windowId)`。
- 独立设置页包类型为 `JINC020P`，入口为 `Jinc.Settings.Entry` 的 `public static StackPanel Create(string dataDirectory)`。扩展标识由 1 至 32 个小写英文字母、数字或短横线组成，首字符必须为字母。更新时应保持标识不变。
- 同一接口下的面板布局、排序和检查逻辑可以单独更新。新增系统级操作或更改加载接口可能需要同步更新桌面宿主。
- 面板与设置页扩展在设置进程中运行，没有权限沙箱。详见[安全与隐私](SECURITY.md)。

## 来源与许可证

维护者为 [JINC（DXX-JINC）](https://github.com/DXX-JINC)。本组件从 jinc 桌面拆分，源自拾壹0x7f 的 [Vitro Desktop](https://github.com/shiyi-0x7f/vitro-desktop/commit/323300a5cb17310794d2c67fb9a09a7b8f1f19ce)。2026-12-27 的修改包括独立面板、插件管理、签名包识别与上游版本检查。

本项目使用 [GNU AGPL-3.0-only](LICENSE)。保留[原作者和 Atrium Desktop 的版权、许可及致谢](ACKNOWLEDGMENTS.md)。致谢文件中提及的完整桌面资源并未随此仓库分发。另见[构建依赖](DEPENDENCIES.md)和[贡献指南](CONTRIBUTING.md)。


## 本地二进制插件
[本地二进制扩展与信任规则](BINARY-API.md)。示例和开发工具命令适用于完整源码工作区。官方市场仍仅接受 JINC 签名。
