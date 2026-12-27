# 潮汐桌面 · Tide Desktop 1.0

[项目主页](https://oppenheimerscott22-cyber.github.io/) · [官网与下载](https://oppenheimerscott22-cyber.github.io/TideDock/) · [版本与校验文件](https://github.com/oppenheimerscott22-cyber/TideDock/releases/latest)

一套 Windows 11 x64 桌面工具，一个安装包和设置中心。顶部 Tide Island 与底部 Tide Dock 独立运行，任一模块均可关闭。无需 Windhawk。MIT。

## 安装、升级和退出

1. [下载 Windows 11 x64 安装包](https://github.com/oppenheimerscott22-cyber/TideDock/releases/download/v1.0/TideDesktop-Setup-1.0-win-x64.exe)。EXE 未签名，请核对发布页 SHA256SUMS.txt。正式版显示为 1.0，商店包内部使用 3.0.2.0 以维持更新顺序。
2. 升级前退出潮汐坞并恢复系统任务栏。如果以前安装过独立 AI-Island，请先退出并关闭旧岛的登录启动。新版不会强行接管其他进程。旧版潮汐坞可原目录升级。
3. 安装时可选桌面快捷方式和登录自启。设置 → 常规设置分别控制顶部岛和底部坞。设置 → 顶部智能岛提供展开、性能、课表和用量入口。
4. Ctrl+Alt+F10 临时暂停底部接管；通过托盘或开始菜单退出整个套件并恢复 Windows 任务栏。卸载前先退出。配置在安装目录 data 和当前用户的本地应用数据 AI-Island 目录，卸载前可备份。

## 交互

- 顶部：时间、性能、天气、日程、课表、用量与重置日历；智能体活动拆分为独立可点的玻璃胶囊。可显示本机能取得的模型和速率；缺少计数时不推算。
- 底部：各屏独立布局，先延长胶囊后缩小图标。托盘靠近抬起、窗口组预览和电池弹窗定位。文件、开始、通知与日历、系统设置各开独立窗口，不共享切换顶栏。关闭其中一个不会关闭其他窗口。开始和通知是临时浮窗，失焦后自动收起。它们并非系统控件的逐项复制。
- 文件：最多七个目录标签，支持当前文件夹搜索、复制路径和转到资源管理器。Shift + 单击坞中的文件图标使用原生入口。
- 开始：搜索应用、常用应用、账户与电源设置。通知与日历：媒体控制、月历、快捷设置；Win + N 仍可查看系统通知。点击电池打开设置面板，自动避开屏幕边缘，具体选项由 Windows 打开。
- 悬停放大范围 5%–35%，窗口预览等待 150–900 毫秒。预览支持滚轮切换和跨屏拖放。双击桌面空白处可切换图标显隐。
- 毛玻璃：全局默认关闭。右键坞中应用可单独开启。自绘窗口按能力选择系统材质或后方模糊层，不改整窗透明度。WPS 与 Office 仅尝试标题区背衬。全不透明内容可能看不到毛玻璃。高对比度与全屏不强制透明。

## 隐私与外部服务

公开包不分发账号、密钥、日志、课程表、聊天记录或旧版配置。下列后台功能在全新安装时默认关闭。打开用量、日历、课表等页面属于主动调用。

- 智能体联动：在本机读取 Codex、WorkBuddy、Claude Code 等会话状态，可能在岛上显示任务结果摘要。联动时由岛负责监听，向坞仅发送应用标识与忙闲、完成标记。关闭岛时底部按选项自行读取。不安装外部全局 hooks。
- 消息预览：开启后读取微信和 QQ 通知与可见窗口，默认用 Windows 本地 OCR，需要对应语言支持。截图上传是独立开关，默认关闭。开启云端识别后，微信和 QQ 的窗口截图会发往 DeepSeek，可能包含私人信息并产生费用；只在有权处理这些内容时启用。
- 余额：按需访问 DeepSeek 和阿里云，账本保留在本机。可通过 DEEPSEEK_API_KEY、ALIBABA_CLOUD_ACCESS_KEY_ID、ALIBABA_CLOUD_ACCESS_KEY_SECRET 提供自己的配置；也兼容岛已有配置，不从其他应用迁移密钥。视觉模型需支持图像输入。
- 天气使用气象局、Open-Meteo 等联网服务，自动模式可通过 IP 估计地区。日历按需查询公开重置记录及本机客户端的账户用量。未配置第三方 CLI 时，相关数据可能缺失。可选的 agy.exe 与 zstd.exe 不随包发布，需自行放到 app/Island/tools。不会捆绑个人辅助程序、第三方字体或音乐。

## 构建与验收

Windows 11 x64、Visual Studio C++ x64 与 Windows SDK、.NET 10 SDK、PowerShell 7.6。安装包需要 Inno Setup 6。使用全新工作目录。TideDock.iss 中许可路径对应 .NET 10.0.11 和项目指定的 Windows App SDK 版本。

```powershell
pwsh -NoProfile -File .\Build.ps1 -Test -Setup
# 可选：前台焦点测试，需可交互桌面
pwsh -NoProfile -STA -File .\qa\Test-Frost260.ps1
```

输出 app 和 release。自测覆盖分裂布局、任务状态、托盘、动画、DPI、毛玻璃策略与文档保护，不代表每款第三方应用或云服务均已实测。主程序保留 TideDock.exe 文件名以便升级。顶部为独立 WPF 子进程，设置为 WinUI 3。
