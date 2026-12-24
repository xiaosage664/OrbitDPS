# OrbitDPS

EVE Online 国际服舰队的实时伤害与主动远程维修排行榜。Windows 客户端读取本机中英文战斗日志，支持多角色、悬浮窗、个人高亮和精简榜单。Linux 服务端维护多个独立房间，支持房主转让、移除、恢复及邀请轮换。

## v0.9.8 客户端更新

公网版在启动时和每 6 小时检查一次 GitHub 正式版。打开「设置」可以手动检查或停用自动检查。发现新版后，先离开房间，再点「一键更新」。客户端会校验安装包并启动新窗口。更新检查会连接 GitHub，使用公开的仓库地址和客户端版本，不附带玩家或房间信息。

**使用 v0.9.7 的玩家请手动下载一次新版客户端。服务端继续使用 [v0.9.7](../../releases/tag/v0.9.7)，无需升级。** 服务器部署和管理后台见[管理员配置](Deploy/Admin.md)。

## 快速开始

| 用途 | 文件 | 如何启动 |
| --- | --- | --- |
| 管理员部署 | Orbit-Server-v0.9.7-linux-x64.tar.gz | 按 [Ubuntu 部署指南](Deploy/README.md) 配置独立服务器 |
| 舰队成员 | Orbit-Client-v0.9.8-win-x64.zip | 完整解压，双击 Public.cmd，填写服务器域名 |
| 单机模拟 | Orbit-Local-v0.9.8-win-x64.zip | 完整解压，双击 Demo.cmd 打开两个模拟窗口 |

从 [Releases](../../releases) 下载程序和 SHA256.txt。所有示例域名都是占位符，项目不提供公共服务器。每个用户均可开房，参与者需使用同一服务端。请从可信来源获取配置，只填域名，不加协议、端口或路径。

1. 打开客户端，点击「检查连接」，登录游戏并选择角色。
2. 选择「创建房间」并复制邀请，队员在自己的客户端粘贴邀请加入。
3. 房主点击「开始」统一计时。实时 DPS 采用最近 30 秒的有效伤害除以 30，平均 DPS 使用舰队统一的有效计时。暂停期间不计时、不计伤害。
4. 要保留房间请点「暂离」。确认离开会解散房间。详见 [客户端说明](Unified/README.md)。

## 运行边界

- 当前版本适合可信舰队自建联测。未接入游戏账号认证，角色名和伤害由客户端上报。不要依赖榜单结算有价值的奖励。
- 客户端发送角色名、连接凭证、时间、伤害与维修批次，不上传原始日志。服务端能接触连接来源及统计内容，管理员应妥善保管数据库和密钥。
- 默认每房最多 256 席，服务总计 640 个连接。部署时只对外开放反向代理，勿公开应用端口。实际公网体验取决于线路、带宽和实例资源。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK、PowerShell 7 和 tar，确认可访问 NuGet。进入仓库根目录运行以下命令。

~~~powershell
./build-unified.ps1
./build-linux.ps1
~~~

第一个脚本生成 Windows 统一客户端、联测服务和测试程序，包含两房间负载测试。第二个脚本交叉构建 Linux x64 独立服务并下载校验 Caddy。Windows 产物位于 out/v0.9.8，Linux 服务端产物位于 out/v0.9.7。可在 Unified/server.txt 中预填可信域名，手动保存的同版本设置优先。

## 许可证

IdentityModel 依赖的许可见 [Microsoft IdentityModel](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/blob/dev/LICENSE)。本项目原创代码采用 [MIT](LICENSE) 协议。Caddy、.NET、SQLite 及其他依赖沿用各自许可，参见发行包中的声明和 [SQLite 相关许可](Central/SQLite-NOTICES.txt)。Core/ShipNames.txt 中的舰船名称来自 CCP EVE Online 静态数据，相关权利归 CCP 所有。本项目是非官方独立工具，游戏和商标权利归其各自权利人所有。
