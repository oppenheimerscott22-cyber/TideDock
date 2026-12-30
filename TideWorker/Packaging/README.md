# 将潮汐互联随桌面安装

此目录只负责组装 Windows x64 互联服务，**不创建云端资源**。初次安装没有设备凭据、连接地址或自动恢复开关；用户在桌面端发起连接后才进入配对流程。手机 APK 仍独立签名、分发。

## 构建前

- Windows x64，PowerShell 7.2+，.NET 10 SDK，.NET Framework 4.x 编译器及 Inno Setup 6。主工程自身若指定更高版本，以主工程为准。
- 工作区应包含当前的 `TideWake\TideWake.csproj`、`Start-TideWake.ps1`、`WindowView` 及源代码。不要以旧的 LinkRelease 发布快照代替它。
- 提供已钉住的 Windows x64 cloudflared 2026.12.2，SHA-256 为 `6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264`。默认从 `LinkRelease\stage\TideLink\cloudflared.exe` 读取，也可用 `-CloudflaredPath` 明确指定审核后的文件。缺失或摘要不符即中止。安装器不下载、不执行安装命令。
- `-LicenseDirectory` 默认使用 `LinkRelease\source\licenses` 中带摘要校验的 `cloudflared-LICENSE.txt`、`Apache-2.0.txt` 和 `TideLink-MIT.txt`。其他运行时声明从 NuGet 缓存按实际发布版本提取。

## 可直接接入的步骤

将这一行放在桌面 `TideDock.iss` 最末尾（现有 `[Code]` 最后一个 `end;` 之后）：

```pascal
#include AddBackslash(TideLinkPackaging) + "TideLink.iss"
```

在主工程正常完成桌面、设置、顶部岛的发布和版本校验后，用下面的 ISCC 调用替换原来的调用。保留原有的成品校验和签名流程。`$source` 是 TideDock 源码根目录，`$workspace` 是包含 TideWake 和 TideWorker 的工作区，`$buildRoot` 是已存在的隔离构建目录。

```powershell
$pack = Join-Path $workspace 'TideWorker\Packaging'
$stage = Join-Path $buildRoot ('link-' + [guid]::NewGuid().ToString('N'))
& "$pack\Stage-TideLink.ps1" -Destination $stage -SourceRoot $workspace -DesktopSource $source
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
& $iscc "/DTideLinkPackaging=$pack" "/DTideLinkStage=$stage" "$source\TideDock.iss"
if ($LASTEXITCODE) { throw 'TideDock + Link setup failed' }
```

只编译互联载荷、测试导入时，用下列命令代替正式 ISCC 调用。测试安装器的 `InitializeSetup` 直接返回 false，不会执行安装。

```powershell
& $iscc "/DTideLinkPackaging=$pack" "/DTideLinkStage=$stage" "/O$buildRoot" "$pack\Test-TideLink.iss"
if ($LASTEXITCODE) { throw 'Compile-only check failed' }
```

## 安装与维护边界

- 每次使用新的 staging 目录。仅构建干净的代码快照。清单 `TideLink.Files.iss` 枚举每个文件并在编译期验证 SHA-256；没有兜底通配符。不要发布 `work`、测试安装器或开发机安装目录。
- `%LOCALAPPDATA%\TideWake\app` 放自包含的 TideWake、TideWindow 及运行时。根目录只增加启动脚本和内置连接器；许可放在桌面安装路径的 `Notices\TideLink`。不创建新的 Windows 服务、计划任务、自动启动项、配对或权限文件。
- 保留宿主的 `CloseApplications=no`、`RestartApplications=no`、`MergeDuplicateFiles=yes`。Inno 对相同载荷只存一份；不把独立更新的服务目录与桌面目录用硬链接绑定。服务按现有设置启动，安装本身不运行它。
- 如果遇到未标记的独立安装、路径重定向或占用中的服务，载荷整体跳过并写安装日志。先关闭互联服务再执行受管更新；升级独立版需由用户自行处理。不会自动接管已有的手动配置。
- 验证完整版本还需在干净的 Windows x64 账户中试装，检查首次启动未开放公网、首次配对及卸载行为。仅编译通过不等于已完成新机实测。
