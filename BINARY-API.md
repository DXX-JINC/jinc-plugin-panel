# jinc 0.2.6 本地二进制扩展 API 1

## 安装与撤销
使用同版桌面和面板。在设置 → 插件 → 本地二进制插件选择 .jincbin。核对 ID、版本、入口、发布者和公钥指纹，确认后才允许执行。Official 沿用原 JINC 签名和市场入口。LocalPublisher 只证明作者持有对应密钥，显示名称可自填。LocalUnsigned 仅在手动开启开发者模式后允许，默认关闭。关闭开发者模式会停止未签名组件并阻止再次加载。社区文字卡片独立处理。

只安装可信代码。DLL 与设置程序共享进程，EXE 独立运行。两者可使用当前用户权限访问文件及网络。进程树管理不能限制恶意代码。设置页关闭时应自行取消定时器、线程及事件订阅，仍有引用时可能要重启设置才能完全释放。不要以管理员身份试用未知包。

通过同一入口手动更新，沿用 ID、类型、作者密钥和数据标识，提高版本号。运行中的组件先停止再切换，启动失败恢复旧记录。回滚不撤销插件自身的数据写入，数据格式变更应向后兼容并自行备份。更换作者先卸载，谨慎处理旧数据。卸载默认保留数据，确认彻底删除前请备份。本地包没有市场自动更新。

## 从源码构建
Windows x64，.NET 10 SDK、Windows App SDK 构建环境，在 Source 中运行 PowerShell。使用新输出文件名。开发密钥由当前用户的 Windows CNG 保存，author.json 记录 ID、指纹及公钥信息。export 只导出 SPKI 公钥，不提供私钥迁移。丢失密钥后无法用原作者身份更新。不要把开发身份文件放入插件或仓库。

~~~powershell
dotnet build jinc-binary-tool -c Release
dotnet build BinaryExamples/Page -c Release
dotnet publish BinaryExamples/Agent -c Release -r win-x64 --self-contained false -o ../agent
$dev = Resolve-Path ./jinc-binary-tool/bin/Release/net10.0-windows/JincDev.exe
& $dev new ../author.json
$id = (Get-Content ../author.json -Raw | ConvertFrom-Json).Id
& $dev export $id ../author.spki
$page = (Get-Item BinaryExamples/Page/bin/Release/*/win-x64/Example.Page.dll).DirectoryName
& $dev pack $id BinaryExamples/Page/manifest.json $page ../page.jincbin Example.Page.dll
& $dev pack $id BinaryExamples/Agent/manifest.json ../agent ../agent.jincbin Example.Agent.exe Example.Agent.dll Example.Agent.deps.json Example.Agent.runtimeconfig.json
& $dev verify ../page.jincbin
& $dev verify ../agent.jincbin
~~~

仅列明要打包的平铺文件。开发调试可将 pack 后的 $id 换成 --unsigned，验证需用 verify --allow-unsigned。常驻示例依赖 x64 .NET 10 运行时。scripts/test-binary-tool.ps1 用临时开发身份测试以上流程。

## 编写插件
复制 BinaryExamples 下相应的 manifest.json。使用独立的命名空间 ID，Api 为 1。打包时自动填入 PublicKey 与 Files，签名覆盖清单和各文件哈希。DataId 是标识符，不接收路径。

* settings 使用 open / unload。EntryType 指定公开类型，提供 public static Microsoft.UI.Xaml.Controls.StackPanel Create(string dataDirectory)。宿主在 UI 线程调用，返回新的控件树。沿用宿主 WinUI 程序集。
* resident 使用 enabled / stdin。Entry 是包内 EXE。宿主在 Arguments 后追加 --jinc-id 和 --jinc-data 及对应值。使用分配的数据目录，运行目录会被替换。标准输出只传协议，每条消息换行并刷新。就绪输出 JINC/1 READY，收到 STATUS 回复 JINC/1 OK，收到 STOP 或输入关闭时保存并退出。无响应将被终止，反复崩溃停止重启。桌面退出时进程树随宿主结束。

## 维护
jinc-binary 为公共源码。修改后运行 scripts/sync-binary.ps1，同步独立面板和桌面副本并分别构建。


## 清单与常见错误

字段以两个 manifest.json 为准。Id 为两个小写段组成的 author.plugin，每段 2–31 个字符，首字符为字母，其余可用字母、数字和短横线。Name 是显示名称，Version 使用三段数字，Publisher 由作者填写。Entry 必须精确对应文件名，常驻组件 EntryType 为 null。Arguments 为参数数组。组件数据目录由宿主按 Id 和 DataId 隔离。

JINCBIN1 后是 4 字节小端清单长度、64 字节 P1363 签名、UTF-8 清单和按 Files 排列的文件。作者使用 ECDSA P-256 和 SHA-256 签署魔数、长度与清单原始字节。PublicKey 为 Base64 SPKI，未签名时为 null 且签名全零。Files 每项含 Name、Size、Sha256（大写十六进制）。清单不超过 64 KiB，至多 128 文件，单文件不超过 32 MiB，整包不超过 128 MiB。

| 现象 | 处理 |
| --- | --- |
| 作者或标识变化 | 核对原密钥 ID、DataId 和类型，不要用新作者覆盖保留数据 |
| 清单或摘要错误 | 从干净输出目录重新打包，签名后不要修改包 |
| 找不到设置页入口 | 核对命名空间、公开静态 Create 方法、WinUI 版本和依赖文件 |
| 常驻自检失败 | 先确认桌面已启动及运行时齐备，再检查 BinaryV1/Logs/插件ID/host.log 和标准输入输出协议 |
| 未签名包被拒绝 | 仅在可信测试环境临时开启开发者模式。退出管理员权限后再操作 |
| 存在中断操作 | 关闭设置并重启桌面触发恢复。保留记录和日志，不手动删除正在运行的组件目录 |
