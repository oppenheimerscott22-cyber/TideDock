# 潮汐坞 · TideDock 2.7.0

Windows 11 x64 原生桌面坞。WPF 主程序、WinUI 3 设置、C++ 合成层与任务栏恢复进程。无需 Windhawk。MIT。

## 安装与恢复

在 [Releases](https://github.com/oppenheimerscott22-cyber/TideDock/releases) 下载 TideDock-Setup-2.7.0-win-x64.exe。安装包未签名，可对照 SHA256SUMS.txt 校验。升级前在托盘退出旧版并恢复系统任务栏，选择原安装根目录。安装程序可选桌面快捷方式、登录自启。不要同时运行其他接管任务栏的工具。

- 每块屏幕独立计算可用宽度。先扩展胶囊，再缩小图标。悬停放大、同应用窗口预览、托盘图标靠近抬起。
- 点击电池，在点击点上方打开设置面板。四个内置面板与系统原生界面并非逐控件等效。
- Ctrl+Alt+F10 暂停接管；也可从开始菜单退出并恢复 Windows 任务栏。原生 Explorer 继续运行。
- 全局应用毛玻璃**默认关闭**。右键坞中的应用 → 此应用毛玻璃；设置 → 玻璃与兼容可开启全局或管理排除名单。仅处理前台合适的窗口。
- 自绘窗口按能力选择系统背景或后方模糊层。保留已有 Acrylic，分层窗口不修改透明度。WPS、Office 仅尝试标题区背衬。程序完全不透明的内容区看不到后方材质。高对比度、全屏、工具弹窗等不尝试强制透明。
- 设置与运行日志保存在安装根目录的 data 中，不包含在源码或安装包。可选本地智能体状态读取默认关闭。卸载前先退出；如需保留配置请备份 data。

## 构建

建议使用全新工作目录，Windows 11 x64、Visual Studio C++ x64 工具及 Windows SDK、.NET 10 SDK、PowerShell 7.6。安装包还需要 Inno Setup 6；TideDock.iss 的 Notices 路径对应 .NET 10.0.11 和项目锁定的 Windows App SDK 包，升级运行库时同步核对。

```powershell
pwsh -NoProfile -File .\Build.ps1 -Test -Setup
# 可选：在未锁定、可切换前台的交互式桌面，使用独立测试窗口验证材质撤销
pwsh -NoProfile -STA -File .\qa\Test-Frost260.ps1
```

输出为 app 和 release。测试覆盖布局、不同 DPI 下的托盘与电池位置、动画端点、毛玻璃策略和自绘窗口分类。分类测试不代表每款第三方软件都已完成视觉验收。
