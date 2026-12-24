# Orbit Server v1.0.2 · 本机多房间验证版

本页介绍默认本机模式。Linux 公网模式请参阅 [部署说明](../Deploy/README.md)，需配置 --public-host 和本机反向代理。

## 实时监控

服务启动后可用 http://127.0.0.1:18769/monitor 查看进程 CPU、常驻内存、房间、在线角色和榜单流量。页面不提供管理凭证或玩家信息。

## 手动开房

1. Windows 项目目录双击「开发工具/启动多房间测试.cmd」。如果使用单独下载的服务包，解压后运行 OrbitServer.exe，打开 http://127.0.0.1:18769/ 。保持终端和管理标签页开启。
2. 在管理页连续点两次「创建房间」。每张卡片显示房间编号、状态、已占席位、在线人数、总伤害和最近 30 秒 DPS。管理权限只保存在该浏览器标签页，刷新可恢复，关闭可能丢失。
3. 复制 A 房邀请，打开「启动本机测试版.cmd」，选择角色，粘贴邀请，点击加入。在同一台电脑上再运行一个客户端，使用 B 房邀请。客户端与服务端使用同一个版本。
4. 回到控制页分别开始、暂停、继续、结束、重置。邀请只允许加入，不能控制。重新生成邀请后现有连接保留，重新连接需要使用新邀请。角色可在不同房间重名，同一房间中离线角色的席位保留 5 分钟。
5. 关闭房间用「解散」，停止全部服务在终端按 Ctrl+C。服务重启会恢复未过期房间，已有本机战绩不受影响。没有任何在线角色的房间默认 5 分钟后清理，清理周期最长 1 秒。

## 保存与恢复

- 固定端口默认使用 %LOCALAPPDATA%\OrbitFleetDps\Server\<端口>。可以通过 --data "完整目录路径" 指定独立目录。--port 0 且未指定 --data 时使用临时内存模式。GET /healthz 返回 persistent 和本次启动恢复数量 recovered。
- SQLite 启用 WAL 和 FULL 同步。控制操作在返回成功前提交。席位和伤害约每 65 毫秒批量提交，确认消息等待事务完成。角色变化、操作切换及定期检查点将增量合并。服务退出后在线标记清零，重连按原角色身份接续。
- 数据库中的房间内容由 ASP.NET Core Data Protection 加密，Windows 下密钥受当前用户 DPAPI 保护。房间编号和行序号可见。不要单独复制数据库或删除 keys。停服备份整个目录，恢复时使用原 Windows 账户和原服务端口。备份还原不会延长房间有效期。
- 单个目录只允许一个服务进程。若数据损坏、版本不匹配或密钥不可用，先保留整个原目录并检查权限，避免用空库覆盖。写入失败时停止服务，防止继续确认未落盘的数据。
- 已解散房间从数据库删除。过期检查沿用房主 10 分钟、空房 5 分钟和最长 24 小时。重启不刷新这三个期限。运行中按实际时间计时，暂停和已结束的房间保持原时长。

## 无需游戏的验证

双击「开发工具/验证双满编.cmd」，工具会单独启动临时服务并自动停止。验证持久化重启、统一客户端通信、同名角色隔离、控制权限、轮换邀请、重连、清理以及并发满编。临时服务首次启动用 4 秒空房超时，不影响手动服务。

从源码构建使用 PowerShell 7 运行 ./build-central.ps1。需要 .NET 10 SDK 与 Windows x64 运行包。统一客户端用 build-unified.ps1 构建。测试命令也可以单独执行，最后一个参数可选。

```powershell
out/v1.0.2/Tools/Checks.exe multi out/v1.0.2/Server/OrbitServer.exe 120 out/v1.0.2/Client/Orbit.dll
```

另可执行 out/v1.0.2/Tools/Checks.exe restart out/v1.0.2/Server/OrbitServer.exe，在临时目录验证正常停服、重复上报、重启过期、重复启动和损坏拒绝。--stop-on-stdin 仅供重定向标准输入的本地测试进程使用。

运行 out/v1.0.2/Tools/Checks.exe proxy out/v1.0.2/Server/OrbitServer.exe 可使用临时回环服务验证 Cloudflare 来源、配额隔离和 TCP/TLS 诊断。公网无效邀请与管理凭证失败的限额按还原后的来源计算，本机模式保持原行为。

## 范围与配置

本机模式只监听 IPv4 回环地址，使用 127.0.0.1 而非 localhost，拒绝其他 Host。所有本机程序都能发起开房请求。不要通过隧道、端口转发或代理公开此测试版。公网模式支持按来源限流，尚未实现账号认证。

- 房主超时参数 --owner-timeout 默认 600 秒，管理页或桌面端的授权请求续期。最长 24 小时，空房和房主失联以先到者为准。停机时间计入超时。
- 统一客户端每个 Agent 同时只能持有一个房间。浏览器兼容模式可开多房。全服务每分钟最多 12 次创建尝试，每 10 秒最多 1280 次连接尝试、3000 次接管查询。无效邀请或席位被拒超过 24 次 / 10 秒后，失败响应延迟 1.5 秒。无效管理凭证每 10 秒前 24 次返回 403，随后返回 429。每房每 10 秒最多 30 次授权操作（含心跳，解散除外）。
- 运行 out/v1.0.2/Tools/Checks.exe guards out/v1.0.2/Server/OrbitServer.exe 可用独立临时端口验证防护和缩短后的超时。

- 默认参数为 --port 18769 --rooms 8 --connections 640 --idle-seconds 300。端口 0 会动态分配，--open 在 Windows 上启动默认浏览器。每房 256 席，全局连接上限包含握手，并非支持 8 个同时满编房间的承诺。
- 管理页通过 POST /rooms 创建房间，通过 POST /rooms/{id}/{action} 发送 status、start、pause、resume、end、reset、rotate、close。POST 要求 X-Orbit 请求头为 1，房间操作额外要求房主 Bearer 凭证。健康检查 GET /healthz。管理凭证与邀请均不要公开。
- 新版客户端使用 /fleet 路径与原来的片段邀请，服务端按首次握手携带的邀请分配房间。仍然是客户端自报伤害，未验证游戏身份。
- Portable 目录面向具备 ASP.NET Core 10 运行时的系统，使用 dotnet OrbitServer.dll 启动，仍限本机。Windows 压测不等同于 Linux、跨境线路或公网实测。

## v1.0.2 后台回归

参见 [管理后台](../Deploy/Admin.md)。在仓库根目录执行 dotnet run --project AdminChecks -c Release，使用临时签名密钥和模拟的团队公钥端点测试授权，不连接真实 Cloudflare。构建 Windows 版本后运行 node AdminChecks/integration.cjs 验证服务入口隔离和持久化。浏览器测试需要 Node.js 22+、playwright-core 和 Edge，运行 node AdminChecks/browser.cjs，可通过 EDGE_PATH 指定浏览器。所有测试只使用临时房间。
