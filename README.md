# OrbitDPS

EVE Online 国际服舰队的实时伤害与主动远程维修排行榜。Windows 客户端读取本机中英文战斗日志，支持多角色、悬浮窗、个人高亮和精简榜单。Linux 服务端维护多个独立房间，支持房主转让、移除、恢复及邀请轮换。

[下载 v1.0.2 正式版](https://github.com/xiaosage664/OrbitDPS/releases/tag/v1.0.2) · [Windows 使用说明](Unified/README.md) · [服务端升级及回滚](Deploy/Upgrade-1.0.2.md) · [管理后台](Deploy/Admin.md) · [快速开始](#快速开始)

## v1.0.2 更新

- 保持协议 2。新版客户端和服务端通过已有连接通知房主转让，未协商通知能力时沿用旧逻辑。
- 一键更新核验签名清单。旧版本首次升级仍使用原校验，详见[发行签名与备份](Deploy/Signing.md)。
- IPv6 来源按 /64 共享限额。管理员可指定可信 Cloudflare 网段，查看数据库提交耗时、全量检查点大小与房主查询次数。

## 界面演示

### 伤害榜与远程维修榜

同一场模拟战斗进行到 7 分 30 秒时，舰队打出了 **11,126 DPS**，同时提供了 **4,663 RPS** 的远程维修。点击「趋势」可以对照舰队和本机的表现，金色曲线代表本机所有参战角色的合计值。

<p align="center">
  <a href="docs/screenshots/damage.png"><img src="docs/screenshots/damage.png" width="48%" alt="实时伤害榜，蓝色曲线为舰队 DPS，金色曲线为本机 DPS"></a>
  <a href="docs/screenshots/repair.png"><img src="docs/screenshots/repair.png" width="48%" alt="主动远程维修榜，绿色曲线为舰队 RPS，金色曲线为本机 RPS"></a>
</p>

### 精简悬浮窗与多角色置顶

精简窗默认显示舰队前 10 名。打开「置顶自己」后，本机角色按累计量从高到低排在顶部，左侧保留舰队名次。图中排在第 11 名的 Polaris 也能和 Nova、Vega 一起显示。

<p align="center">
  <a href="docs/screenshots/compact.png"><img src="docs/screenshots/compact.png" width="48%" alt="精简窗按实时 DPS 降序显示前十名，蓝色行标出本机角色"></a>
  <a href="docs/screenshots/pinned.png"><img src="docs/screenshots/pinned.png" width="48%" alt="开启置顶自己后，排名第 2、5、11 的三个本机角色集中显示在顶部"></a>
</p>

### 网页管理后台

管理员可以查看 CPU、内存和上下行流量，按房间核对在线人数、已占席位和实时计分。下图来自本机演示，4 个模拟房间共有 30 个角色在线。

[![OrbitDPS 管理后台的资源曲线和房间列表，包含交战中、已暂停和准备中三种状态](docs/screenshots/admin.png)](docs/screenshots/admin.png)

想自己试用？下载 [Windows 本机联测版](https://github.com/xiaosage664/OrbitDPS/releases/download/v1.0.2/Orbit-Local-v1.0.2-win-x64.zip)，解压后运行 `Demo.cmd` 体验双窗口计分，或运行 `AdminDemo.cmd` 查看模拟后台。无需启动 EVE。

## v1.0.2 正式版

- 客户端按通信协议检查兼容性，支持 v0.9.7、v1.0.0 与 v1.0.2 服务端。v1.0.0 客户端可继续连接新版服务。
- 设置中可以清理旧更新、恢复可用的上一版本。启动后自动跳过正在使用的文件，保留原始安装和用户设置。
- 本机房间控制页显示实际空房期限。源码使用 VERSION 统一发布版本，解决方案为 OrbitDPS.slnx。

### 界面和计分

- 新增全场和近 5 分钟趋势图，支持舰队与本机伤害、维修数据和战绩回顾。
- 主榜与精简榜点击实时、平均或累计列即可排序，再点同一列在降序 ↓ 与升序 ↑ 之间切换。置顶角色仍按累计量降序排列。
- 从 v1.0.0 起，服务端回收离线满 5 分钟的席位，保留已产生的舰队累计量。连续无人在线满 5 分钟自动解散房间。
- 首次使用可选安装版或便携版，附带离线手册 Manual.html。Windows 程序未做代码签名。

### 更新已有客户端

公网版在启动时和每 6 小时检查一次 GitHub 正式版。打开「设置」可以手动检查或停用自动检查。发现新版后，先离开房间，再点「一键更新」。客户端会校验安装包并启动新窗口。更新检查会连接 GitHub，使用公开的仓库地址和客户端版本，不附带玩家或房间信息。

v0.9.8 和 v1.0.0 可直接一键更新，较早版本请手动下载。服务器可独立升级，离线席位和空房回收需要 v1.0.0 或更新的服务端。

## 快速开始

| 用途 | 文件 | 如何启动 |
| --- | --- | --- |
| Windows x64 安装版 | Orbit-Setup-v1.0.2-win-x64.exe | 安装到当前用户，打开 OrbitDPS |
| 管理员部署 | Orbit-Server-v1.0.2-linux-x64.tar.gz | 按 [Ubuntu 部署指南](Deploy/README.md) 配置独立服务器 |
| 舰队成员 | Orbit-Client-v1.0.2-win-x64.zip | 完整解压，双击 Public.cmd，填写服务器域名 |
| 单机模拟 | Orbit-Local-v1.0.2-win-x64.zip | 完整解压，双击 Demo.cmd 打开两个模拟窗口 |

从 [Releases](https://github.com/xiaosage664/OrbitDPS/releases) 下载程序和 SHA256.txt。所有示例域名都是占位符，项目不提供公共服务器。每个用户均可开房，参与者需使用同一服务端。请从可信来源获取配置，只填域名，不加协议、端口或路径。

1. 打开客户端，点击「检查连接」，登录游戏并选择角色。
2. 选择「创建房间」并复制邀请，队员在自己的客户端粘贴邀请加入。
3. 房主点击「开始」统一计时。实时 DPS 采用最近 30 秒的有效伤害除以 30，平均 DPS 使用舰队统一的有效计时。暂停期间不计时、不计伤害。
4. 要保留房间请点「暂离」。确认离开会解散房间。详见 [客户端说明](Unified/README.md)。

## 运行边界

- 当前版本适合可信舰队自建联测。未接入游戏账号认证，角色名和伤害由客户端上报。不要依赖榜单结算有价值的奖励。
- 客户端发送角色名、连接凭证、时间、伤害与维修批次，不上传原始日志。服务端能接触连接来源及统计内容，管理员应妥善保管数据库和密钥。
- 默认每房最多 256 席，服务总计 640 个连接。部署时只对外开放反向代理，勿公开应用端口。实际公网体验取决于线路、带宽和实例资源。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK、PowerShell 7 和 tar，打包还需要 NSIS 3。确认可访问 NuGet。进入仓库根目录运行以下命令。

~~~powershell
./build-unified.ps1
./build-linux.ps1
./build-release.ps1
~~~

第一个脚本生成 Windows 统一客户端、联测服务和测试程序，包含两房间负载测试。第二个脚本交叉构建 Linux x64 独立服务并下载校验 Caddy。第三个脚本在干净的 out/v1.0.2 下生成安装版、便携版、本机包和 SHA256.txt。可在 Unified/server.txt 中预填可信域名，手动保存的同版本设置优先。

## 许可证

IdentityModel 依赖的许可见 [Microsoft IdentityModel](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/blob/dev/LICENSE)。本项目原创代码采用 [MIT](LICENSE) 协议。Caddy、.NET、SQLite 及其他依赖沿用各自许可，参见发行包中的声明和 [SQLite 相关许可](Central/SQLite-NOTICES.txt)。Core/ShipNames.txt 中的舰船名称来自 CCP EVE Online 静态数据，相关权利归 CCP 所有。本项目是非官方独立工具，游戏和商标权利归其各自权利人所有。
