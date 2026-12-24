# OrbitDPS v1.0.1 管理后台

## Windows 本地验证

- 运行 AdminDemo.cmd，浏览器自动打开一个随机回环端口的 /admin 页面。四个临时房间共 30 个模拟角色，不读取游戏日志，重启即重置。按 Ctrl+C 停止演示。项目入口位于「开发工具/启动管理后台演示.cmd」。
- 想看本机测试版的真实房间，运行 Start.cmd 或 Demo.cmd 后打开 http://127.0.0.1:18769/admin 。旧版服务占用该端口时，先正常停止旧服务。这是另一组房间。原 /monitor 只读页仍保留。
- 本机模式不走 Access，带 --admin-local 或 --admin-demo 的进程仅用于可信电脑。其他本机进程也能调用管理接口，禁止转发到公网。两种参数均不能与 --public-host 共用。
- 在线数按角色计，席位包括离线保留角色。战斗数据取自房间当前快照，实时 DPS 和 RPS 为过去 30 秒有效输出除以 30。CPU 与常驻内存仅表示 OrbitServer，流量仅统计战斗 WebSocket 载荷，不含 HTTP、系统和 TLS 开销。
- 解散需要输入当前房间的八位编号，确认后结束该房间所有连接并清除房间持久化数据，无法恢复。操作不影响其他房间，服务日志记录 UTC、房间 ID 和管理员邮箱摘要。

## 公网配置（Ubuntu 24.04 标准部署）

先按版本对应的升级指南把玩家服务升级到 v1.0.1，验证玩家域名，保持管理站点默认关闭。以下步骤会再次重启两个服务，请预留停机时间。确保安装了 openssl、curl、util-linux、diffutils。

1. 在 Cloudflare Zero Trust 的 Access controls → Applications 创建 Self-hosted 应用。以 monitor.example.com 为例，只保护管理域名，路径留空，覆盖整个站点。添加 Allow 策略，Include → Emails 仅填写管理员完整邮箱。不要选择 Everyone、Bypass 或整个邮箱域名。选择 Cloudflare 身份登录并启用多因素认证，或通过 Integrations → Identity providers 添加 One-time PIN。务必确认有权限的邮箱与本机配置一致。
2. Settings 中记下团队域名，例如 myteam.cloudflareaccess.com。编辑应用，从 Additional settings 复制 Application Audience (AUD) Tag。不要用应用 ID 代替 AUD。
3. 在服务器解压目录执行 sudo bash admin.sh request monitor.example.com。脚本生成私钥并输出公开 CSR。重新执行同一命令会复用私钥。只复制 BEGIN CERTIFICATE REQUEST 到 END CERTIFICATE REQUEST 的内容，不要传出 origin.key。
4. 在网站 SSL/TLS → Origin Server → Create Certificate 中选择使用已有私钥和 CSR，粘贴 CSR。主机名仅保留本次管理域名，创建后复制 PEM 格式的源证书。记住到期日，提前手动续签。请勿把私钥或登录凭证贴进脚本。
5. 运行 sudo bash admin.sh enable，按提示输入 YES、团队域名（不含 https://）、64 位应用 AUD、单个允许的邮箱及源证书。只输入证书本身。脚本校验主机名、密钥匹配和 Caddy 配置，备份旧配置，追加独立站点并重启。需看到 Orbit admin enable OK。若失败，先检查两个服务和日志。不要重复手动追加站点。
6. 管理域名使用 Full (strict)，避免修改其他站点的策略。添加代理开启的 A 记录 monitor 指向源站公网 IP。不要覆盖玩家 DNS。管理站点禁用缓存、脚本改写和交互式防火墙挑战，无需公开 18769。浏览器必须经过 Cloudflare 访问，Origin CA 证书不受普通浏览器直接信任。
7. 用无痕浏览器确认未授权访问会跳转到 Access。管理员登录后核对数据，验证错误邮箱与玩家域名无法访问后台。仅用临时房间验证解散。登录过期时刷新页面。若出现 403，检查代理状态、访问策略、团队域名、受众、邮箱、时间及源站能否访问团队公钥。526 通常与源站证书或域名不匹配有关。
8. 只关闭后台可在原目录执行 sudo bash admin.sh disable。该命令只移除脚本管理的配置块并重启，保留证书与密钥。先确认后台不可用，再删除管理 DNS 和 Access 应用。配置备份位于 /var/backups/orbitdps/admin-*，请勿分享。要更换邮箱或证书，先 disable，再重新申请证书或使用有效的同域名证书并 enable。

后端校验 Caddy 的直接对端与 Cloudflare Access JWT，包括签名、颁发者、受众、有效期、类型与邮箱。请勿信任客户端自行提交的邮箱头。JWT 公钥从固定团队域名的 /cdn-cgi/access/certs 获取。未启用管理站点时不需要任何 Cloudflare 参数。

参考 [Access 应用](https://developers.cloudflare.com/learning-paths/clientless-access/access-application/create-access-app/)、[JWT 验证与 AUD](https://developers.cloudflare.com/cloudflare-one/access-controls/applications/http-apps/authorization-cookie/validating-json/)、[Origin CA](https://developers.cloudflare.com/ssl/origin-configuration/origin-ca/)。
