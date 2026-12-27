# Microsoft Store / Windows 11 x64

只用 Microsoft Store 为 MSIX 分发包签名。GitHub 的 EXE 是另一种安装方式，商店发布不会为其追加签名。

## 构建

在干净的源码检出目录、Windows 11 x64、PowerShell 7.6、.NET 10 SDK、Visual Studio C++ 和 Windows SDK 下执行。先执行主项目的 Build.ps1 -Test。以下命令必须从仓库根目录执行。

```powershell
pwsh -NoProfile -STA -File .\Store\Pack.ps1 -Preview
```

预检包使用占位产品标识，只做 MakeAppx 清单校验、解包和程序文件哈希比对。不要上传预检包，不要将其视为已签名或已通过认证。正式构建使用 Partner Center 中保留的名称和产品标识，不是 Microsoft 账户、商店 ID 或账号口令：

```powershell
pwsh -NoProfile -STA -File .\Store\Pack.ps1 -IdentityName $IdentityName -Publisher $Publisher -PublisherDisplayName $PublisherDisplayName -DisplayName $ReservedName
```

产物在 release/store-*/ 目录。商店构建将坞配置放在包的 LocalFolder，用清单声明的 StartupTask 管理登录启动，默认关闭。启动项被系统策略禁用时，以 Windows 设置为准。不要同时运行独立安装版与商店版。主程序、守护进程和智能岛属于同一套件。

## 提交前检查

- 检查包标识、保留名称、发布者、版本号、x64 架构和语言。首次提交或更新时，确保前三段版本号满足商店要求，第四段保持 0。
- 在独立 Windows 11 x64 测试机上验证安装、升级、卸载、登录自启、四个独立窗口、双屏切换与退出恢复。运行 Windows 应用认证工具包。区分本地自测和商店审核结果。
- 使用实际软件截图，遮挡私人消息和账户信息。按实填写年龄分级、支持信息、受众与区域、隐私声明以及完整信任权限用途。提交前核查第三方品牌、商标和发行权限。商店包不含演示音乐。
- 审核通过前，不将网站 EXE 或预检包标为 Microsoft Store 认证版本。

## 商品页草案

**简述**：在屏幕上方查看 AI 任务，在底部管理应用和多屏窗口。两个模块可单独关闭。

**介绍**：潮汐桌面为 Windows 11 提供可伸缩的应用坞和任务岛。打开更多应用时，坞优先使用可用宽度。悬停可看窗口预览，拖动可跨屏放置。文件、开始、通知与日历、系统设置各有一个独立窗口。按 Ctrl + Alt + F10 可暂停底部接管。

任务岛可查看时间、性能、课表与备忘。启用本地记录读取后，支持的智能体可显示模型、输出速率与任务状态。取不到数据时保留空值。天气、消息识别和余额查询是可选服务，可能需要额外的客户端、语言包、账户或 API 密钥。云端截图识别可能产生第三方服务费用。

**隐私说明**：https://oppenheimerscott22-cyber.github.io/TideDock/#privacy

**支持与反馈**：https://github.com/oppenheimerscott22-cyber/TideDock/issues

**runFullTrust 说明**：套件通过桌面 Win32 接口枚举和预览窗口、获取显示器布局及托盘状态，在用户启用后管理任务栏可见性、窗口位置和原生玻璃背景。守护进程负责主程序异常退出时恢复任务栏。可选消息预览涉及用户可见窗口的画面；云端截图分析另设独立开关。无需管理员权限。

**审核路径**：启动后查看底部应用坞；从坞打开文件，在电池图标打开独立设置面板。单击时间打开通知与日历。从托盘进入设置中心关闭底部任务栏，检查系统任务栏恢复；退出全部组件后再卸载。基础功能不需要登录。
