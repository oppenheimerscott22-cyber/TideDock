# 潮汐互联 0.8.0 · 公开测试

独立的 Windows x64 ↔ Android ARM64 互联组件。不是潮汐桌面整包更新。使用临时公网隧道，无需注册 Cloudflare 或购买域名。

## 第一次使用

1. Windows 11 x64：完整解压 Windows ZIP 到固定目录，运行 TideLink.exe。无需另装桌面版或管理员权限。若已有本地开发版互联服务，请使用原入口，不要同时启动。Windows 可执行文件未作 Authenticode 签名。
2. 点「开启互联」创建互联网入口，待隧道就绪后点「扫码配对」。二维码两分钟有效，只给自己的手机扫描。仅支持一部当前配对的手机，新配对会替换旧配对。
3. Android 10+ ARM64：安装 APK，首次打开在「互联设置」中扫码。已配对手机可查询支持的应用状态、唤起应用；传输文件和同步对话分别授权。手机端的「手机 DSH」在当前聊天页内切换。模型服务自身的登录与设备配对相互独立。
4. Windows 点「允许对话同步」。手机重开应用会更新列表，或在「对话同步」点「立即同步」→「查看会话」。选择电脑 Codex 或电脑 DSH，点「会话」。正文点开加载；不是将手机聊天导入原生 Codex 数据库。电脑 DSH 的压缩会话需要 zstd.exe，非默认安装可在 %LOCALAPPDATA%\TideWake\paths\zstd.txt 单独写入其完整路径。第三方智能体需本机已安装并自行登录。
5. 可选开启「同时同步手机 DSH 对话到电脑」。开启后包含已有的主会话和后续可见文字，保存于 %LOCALAPPDATA%\TideWake\Link\History。自动过滤可能遗漏敏感内容。撤销不会自动删除两端已接收的副本。
6. 「允许共享」单独授权文件和记忆接力，最长 8 小时；请勿将私密文件放入共享目录。仅授权同步不会打开全部文件访问。电脑任务按本机授权设置确认。

## 重连与隐私

- 需要每次登录 Windows 自动上线时，勾选「登录 Windows 时自动开启互联」，不要移动程序目录。关闭窗口仅收至托盘；右击托盘可退出。电脑完全关机或手机应用被系统停止时不进行同步。重启后需登录 Windows、打开手机应用并联网。
- 通过 Cloudflare 临时隧道转发服务请求，ntfy.sh 接收加密的临时地址，不接收聊天正文或配对凭证。二者是外部网络服务，可能受限或失效。不是局域网直连，不保证离线或永久可用。
- 若出现 530 / Tunnel not found，先停止再重新开启电脑互联，等待新地址被手机识别，无需先解除配对。「解除配对」会使原配对失效；清除应用数据或重装也可能需要重新扫码。
- 已在使用内部测试版的用户请勿同时安装公开版：不同包名不共享登录状态，且可能同时注册 DSH 回调。APK 为独立发布签名，非上游签名。
- 电脑端按索引的置顶和近期活动时间排序，缺少索引时回退到文件修改时间。单次打开较长会话仅返回近期可见文字（最多 2,000 条、约 70 万字符），不传工具输出、附件和隐藏推理。不同机器的桌面分组和插件排序可能有差异。

## 构建说明

- Windows：.NET 10 SDK，dotnet publish TideWake -c Release -r win-x64 --self-contained true -o dist/app；用 .NET Framework 4.8 的 csc.exe 编译 LinkRelease/Console.cs（/codepage:65001 /t:winexe /platform:x64），引用 System.Drawing、System.Windows.Forms 和 QRCoder 1.7.0 的 net40 DLL。将 TideLink.exe、QRCoder.dll 和 cloudflared.exe 置于 dist 根目录。cloudflared 版本 2026.12.2，程序内校验 SHA-256。测试：dotnet run --project TideLinkCheck -c Release -r win-x64 --self-contained。
- Android：本项目为非官方修改版，基于 jackwener/DSH-Android 0.3.11。自备原版 arm64 APK（校验值见 mobile.py）、对应源码及 LICENSE、Apktool 3.0.3、ZXing core、JDK 17、Android SDK 34 及 Build Tools 36.0.0。将 base.apk、DSH-Android-*/LICENSE、apktool.jar、zxing.jar 放入 DSH-Review，使用 apktool d -s base.apk -o full 解包，运行 prepare.py，然后运行 LinkRelease/mobile.py 并使用自己的发布证书签署 aligned.apk。签名材料不随源码分发。
- TideLink 自有代码按 MIT 授权。DSH-Android、ZXing、cloudflared 及 .NET 组件遵循各自许可证，见 licenses 和 APK 内的 NOTICE。公开包不附个人配置、会话、开发签名密钥或隧道凭据。
