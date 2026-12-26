# 潮汐坞 · TideDock

Windows 11 x64 的独立玻璃任务栏。应用与系统区装在同一枚胶囊里。**先让任务栏变长，屏幕放不下时才缩图标。**

## 2.1 预览版

- 多屏分别计算布局与 DPI；默认显示当前屏幕上的运行窗口，共享固定项。
- 悬停放大、窗口组预览、跨屏拖移。中键新开，右键出现玻璃菜单。
- 四格按钮打开 Windows 隐藏图标面板。右键系统区可切换托盘玻璃、文件窗口对比度修复等功能。
- WPF 负责交互，C++ / Windows Composition 提供实时背景模糊。材质参数参考 Windhawk 的 [LiquidGlass2](https://github.com/ramensoftware/windows-11-taskbar-styling-guide/tree/main/Themes/LiquidGlass2)，独立实现。无需安装 Windhawk。
- 这是任务栏项目，不含壁纸、顶部岛、Windhawk 插件或完整的系统主题替换。没有捆绑第三方软件。

## 从源码构建

Windows 11 x64、PowerShell 7.6、.NET 10 SDK、Visual Studio C++ 桌面开发工具及 Windows SDK。在可写目录下打开 PowerShell：

~~~powershell
pwsh -NoProfile -File .\Build.ps1
dotnet publish .\TideDock.csproj -c Release -r win-x64 --self-contained true -o .\app
pwsh -NoProfile -STA -File .\Test-Layout.ps1
pwsh -NoProfile -STA -File .\Test-Dock2.ps1
.\app\TideDock.exe
~~~

保留整个 app 目录。普通用户运行；先退出其他接管任务栏的程序。首次运行之前请看下方恢复方式。测试使用本机显示器和窗口列表，检查数随环境变化。

## 如何恢复 Windows 任务栏

**Ctrl + Alt + F10** 暂停接管。也可以再次运行 TideDock.exe 调出菜单，选择「退出并恢复 Windows 任务栏」。快捷键冲突时在同一登录会话中运行：

~~~powershell
.\app\TideDock.exe --pause
.\app\TideDock.exe --resume
.\app\TideDock.exe --quit
~~~

运行中暂时隐藏原任务栏，保留 Explorer。TideGuard 监听父进程心跳并尝试在异常时恢复。若遇兼容性问题，请暂停或退出；卸载前先取消登录启动并退出，再移除专用程序目录。

## 数据与兼容性

- 使用本机窗口标题、固定快捷方式、音频状态及系统托盘信息。活动联动会在本机读取 Codex、Claude Code、WorkBuddy 的会话日志以判断工作状态。关闭显示联动不等于停止所有读取。Antigravity 标签仅在相应本地状态可用时显示。
- 配置、状态和诊断日志存于 app 旁的 data 目录，不随项目发布。请勿公开自己的日志、会话文件或屏幕截图中的私人内容。
- 实验性托盘玻璃只在打开浮窗时对其矩形做一次内存取样，按图标轮廓临时裁剪原生浮窗，在其后合成玻璃。取样不保存到文件，不联网。遮挡、动态图标、不同系统版本、语言或 DPI 可能影响显示和点击；遇到异常请在右键菜单关闭「托盘玻璃」。高对比度下跳过托盘替换。
- 文件窗口修复仅针对资源管理器及有文件视图的系统对话框，前台切换或改变尺寸后触发一次重绘。深色模式下在这些窗口背后加入不接收输入的临时暗衬，不改文档颜色；不保证解决其他软件的强制透明。开始菜单、设置和通知中心仍由系统或原有主题提供。

MIT · 经项目作者授权，由 GPT（ChatGPT / Codex）整理并发布。本项目并非 OpenAI 或 Microsoft 官方产品。
