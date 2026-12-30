# 潮汐互联 · 免域名固定公网

**已在用临时公网？** 保持手机与电脑在线，不要解除配对。打开电脑的「潮汐设置 → 潮汐互联 → 连接方式 → 更改」，选择「免域名固定公网（workers.dev）」。选择只打开引导，不会发布或切换连接。

## 初次设置

1. 用同一 Cloudflare 账号打开 [Workers 和 Pages](https://dash.cloudflare.com/?to=/:account/workers-and-pages)，确认有 workers.dev 子域。没有就先按页面提示启用。在[隧道](https://dash.cloudflare.com/?to=/:account/tunnels)里选自己的隧道，把隧道令牌或 Windows 安装命令粘贴到潮汐第一个密码框。无需运行命令，也不用在 Tunnel 下新增域名路由。
2. 在 [API 令牌](https://dash.cloudflare.com/?to=/:account/settings/profile/api-tokens)中创建仅限该账号、短期有效的自定义令牌，权限为 **Workers Scripts 编辑**、**Connectivity Directory Admin**。粘贴到第二个密码框，在潮汐点 **创建并应用**。不要使用全局 API Key。两项都只填在电脑上，不发到聊天、手机或截图。
3. 看到新地址后，让手机打开潮汐，等显示「固定公网」并确认能刷新。完成后可撤销临时 **API 令牌**，不要撤销隧道的运行令牌。保留「重启后保持配对」和「随潮汐恢复服务」，在下次登录 Windows、潮汐启动且联网后即可恢复。

该按钮通过 Cloudflare 管理 API 创建一个 HTTP VPC Service 和一个公开的 Worker，使用随机同名标识，不改原 DNS 和原有隧道路由。Cloudflare 处理公网请求，接口仍由电脑执行配对、权限和会话检查。可能产生账号用量，详见 [Workers 限制](https://developers.cloudflare.com/workers/platform/limits/)。[Workers VPC](https://developers.cloudflare.com/workers-vpc/get-started/) 处于 Beta；电脑和手机网络都需要能访问该地址。

## 不用管理令牌，或复用地址

勾选「已有 workers.dev 地址，或手动配置」。已有对应 Worker 时直接填正式地址与隧道运行令牌，点「验证并应用」。如果使用自管的外部隧道，运行令牌可以留空。只使用自己掌控的 Worker。

手动新建：在 [Workers VPC](https://dash.cloudflare.com/?to=/:account/workers/vpc) 创建 HTTP 服务，选自己的隧道，目标 IP 为 `127.0.0.1`、HTTP 端口为 `48176`。在 Workers 和 Pages 新建 Worker，点引导中的「复制 Worker 代码」替换示例。绑定 **VPC Service**，变量名 **TIDE**，选择刚建的服务。部署后填正式地址 `https://名称.账号.workers.dev`，不要填预览链接、访问令牌或路径。

## 失败、重试与退出

- **管理接口 401/403**：核对令牌有效期、账号和上面两项权限。不能用隧道令牌代替 API 令牌。
- **入口 503**：核对是否绑定了 TIDE 服务；**502/530**：核对隧道、目标端口和域名是否生效。验证时本机互联服务须在线。手机网络也要单独核对。
- **已创建但未验证通过**：保留本页，稍后点「验证并应用」，不会重新创建 Worker。重新打开设置时，选择「已有地址」，使用控制台已有的正式地址。
- **切回临时地址**：在「连接方式」改回临时公网。切换只处理本机配置，不删除云端资源。若不再使用该入口，在控制台核对名称后停用对应 Worker，再移除不再使用的 VPC 服务。不要删除共用隧道。
- 创建和验证均由电脑发起。API 令牌不写入配置；成功时内置隧道的运行令牌仅由当前 Windows 用户加密保存。不会安装额外的 Windows 系统服务。

## 开发验证

- `node TideWorker/check.mjs`：内存模拟服务绑定，检查路径、请求体、重定向、凭据转发和缓存策略。
- `dotnet run --project TideWorker/qa/WorkerCheck.csproj -c Release`：用模拟 HTTP 处理器检查配置向导的管理请求。源码分目录时，使用 `-p:SettingsDir=完整设置源码目录/` 指定 WinUI 项目目录。需要本地已缓存的 .NET 依赖。
- `tide.mjs` 与 WinUI 的 `WorkerScript.Code` 必须同步。手机调用不经过管理 API。离线测试不等于真实账号部署或手机公网连通性测试。
