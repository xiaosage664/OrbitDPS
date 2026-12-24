# OrbitDPS v1.0.2 · Linux x64 部署指南

本包供小范围联测，包含 .NET 10 独立运行包、SQLite 和 Caddy 2.11.9。无需 Windows 房主开服。服务器自行维护多个房间，任何连接者均能申请开房。尚无账号认证，凭证与限流无法防止伪造伤害或分布式滥用。先邀请可信队员，观察资源与流量再扩大范围。

## 管理员实时监控

新版可选独立的 Cloudflare Access 管理站点，默认关闭。详见 [后台说明](Admin.md)。原有只读接口保留。

服务端只在回环入口提供只读监控。Linux 管理员可在自己电脑运行 `ssh -N -L 127.0.0.1:18770:127.0.0.1:18769 user@SERVER_IP`，保持连接并访问 http://127.0.0.1:18770/monitor 。不要将监控路径或 18769、18770 暴露到公网。约每秒采样，保留最近 60 次。CPU 占比按 OrbitServer 可用核数归一化，内存为该进程常驻集，榜单下行为应用数据，不含系统、Caddy 或 TLS 流量。连接数统计在线角色。

## 从 v0.9.7、v1.0.0 或 v1.0.1 升级

[完整下载、校验、升级与回滚步骤](https://github.com/xiaosage664/OrbitDPS/blob/main/Deploy/Upgrade-1.0.2.md)

新版健康检查的 serverVersion 是实际服务版本。为兼容 v1.0.0 客户端，version 保留 1.0.0。wireVersion 和 minWireVersion 表示支持的协议范围，目前均为 2。请保留 Linux 包内的 VERSION 文件供部署脚本校验。

使用 SSH 或云控制台上传本版 Linux 包至主目录。先比对 SHA256.txt 中的哈希，确认无人在战斗。以下为升级现有安装的命令。域名替换为自己的玩家入口。

~~~bash
sha256sum ~/Orbit-Server-v1.0.2-linux-x64.tar.gz
mkdir -p ~/orbit-update-102
cd ~/orbit-update-102
tar -xzf ~/Orbit-Server-v1.0.2-linux-x64.tar.gz
sudo bash update.sh
sudo systemctl is-active orbitdps orbitproxy
curl -fsS https://rooms.example.com/healthz
~~~

确认 serverVersion 为 1.0.2、status 为 ok，登录原管理后台并用两位玩家验证。空房满 5 分钟解散，单个离线席位满 5 分钟释放，重新开服不会续期。升级后不要将新版数据库直接给旧版服务使用。

在空目录解压新版并执行 sudo bash update.sh，保留原有 18769 端口、Caddyfile、域名和数据库。不要重复运行 install.sh。原版 Caddyfile 已覆盖 X-Orbit-Source 为 {remote_host}，升级时不要把它换成用户提交的头。若网关曾自行修改，先确认保留此设置，并允许 CF-Connecting-IP、CF-Connecting-IPv6 透传。只允许本机可信服务访问后端。建议玩家先更新到 v1.0.2，再更换服务端。已启用的管理后台沿用原来的域名、证书和 Access 设置。不要在战斗期间升级。

检查 /healthz 中 serverVersion 和 route。橙云正常回源显示 cloudflare，直连显示 direct。此接口不返回玩家 IP。若启用了缓存规则，应排除 /healthz、/rooms、/rooms/* 和 /fleet，允许 WebSocket，避免对客户端接口使用浏览器交互式验证。

仅当 Caddy 对端属于内置 [Cloudflare IPv4](https://www.cloudflare.com/ips-v4) 或 [IPv6](https://www.cloudflare.com/ips-v6) 范围时，才采信单个 CF-Connecting-IP。Pseudo IPv4 覆盖模式优先还原原始 IPv6。缺失或格式异常返回 403，直连则忽略自带地址头。发布前核对 Central/Visitor.cs 中的网段。该识别仅用于限流，不能证明账号身份。与其他玩家共用 NAT、代理或 VPN 出口仍可能共用配额。Cloudflare Workers 和额外代理会影响结果，详见 [官方请求头说明](https://developers.cloudflare.com/fundamentals/reference/http-headers/)。需要限制绕过 CDN 的直连时，另行配置经过验证的回源访问控制。

## 1. 准备

- 使用独立的 Ubuntu Server 24.04 x86_64 主机，启用 systemd，预留公网 IPv4。安装包不适用于 ARM、Alpine 或已用其他反向代理占用 80/443 的机器。
- 在 DNS 控制台新建 rooms 的 A 记录，指向新服务器公网 IP，可使用 Cloudflare 橙云。已经启用橙云和“完全（严格）”的现有站点可保持设置。首次部署先确认证书可用。示例完整域名为 rooms.example.com。若有 AAAA 记录，必须能通过对应 IPv6 到达此服务器。
- 在云防火墙和主机防火墙放行 TCP 80、443。SSH 仅向自己的管理地址开放，保留当前连接直到验证新连接。不要开放 18769。应用在 127.0.0.1:18769 接收本机 Caddy 请求。支持 Cloudflare 直接回源到本机 Caddy，勿再叠加其他转发层。
- 以下命令假定使用示例域名，实际部署请替换。上传前可对照发布包的 SHA256.txt。压缩包和完整解压目录仅交给服务器管理员。

## 2. 安装

在 Windows PowerShell 切换到压缩包所在目录，把用户名和服务器地址换成实际值。

~~~powershell
scp .\Orbit-Server-v1.0.2-linux-x64.tar.gz user@SERVER_IP:~/
ssh user@SERVER_IP
~~~

在 Linux 终端执行以下命令。仅 DNS 模式核对源站 IP，橙云模式会解析到 Cloudflare 边缘地址。安装脚本创建 orbitdps 和 orbitproxy 两个无登录权限的系统用户，启用两个同名 systemd 服务。已安装过请使用更新流程。

~~~bash
sudo apt-get update
sudo apt-get install -y curl ca-certificates iproute2 libicu74 libssl3t64 libsqlite3-0 libstdc++6 zlib1g
getent ahostsv4 rooms.example.com
mkdir -p ~/orbit-v102
tar -xzf ~/Orbit-Server-v1.0.2-linux-x64.tar.gz -C ~/orbit-v102
cd ~/orbit-v102
sudo bash install.sh rooms.example.com
sudo systemctl status orbitdps orbitproxy --no-pager
curl -fsS https://rooms.example.com/healthz
~~~

两项服务都应为 active。Caddy 首次申请证书可能需要等待。健康检查应返回 serverVersion 为 1.0.2、status 为 ok、persistent 为 true 且 publicHost 对应部署域名。根目录返回 404 属正常现象。切勿忽略证书错误。详见 [Caddy 自动 HTTPS](https://caddyserver.com/docs/automatic-https) 和 [反向代理](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy)。

## 3. 两台电脑实测

把 Windows 公网包解压到独立目录。运行 Public.cmd，在大厅「服务器域名」填写上面的域名，点「保存」和「检查连接」。所有队员使用同一域名。Client/server.txt 仅提供初始默认值。房主选择 EVE 角色，创建房间、复制邀请。第二台电脑选择不同角色并加入，确认双方看见彼此，开始后再核对实际伤害。「检查连接」会探测 DNS、TCP、TLS、HTTPS 和 WSS，不会开房或占用席位。

## 4. 运维及故障排查

~~~bash
sudo journalctl -u orbitdps -u orbitproxy -n 80 --no-pager
sudo systemctl restart orbitdps
sudo ss -lntp
~~~

- HTTPS 失败时核对 DNS、主机时钟、防火墙、域名和证书日志。WSS 失败时核对邀请、客户端版本及代理设置。HTTP 429 表示触发频率限制或房间已满。
- 默认最多 8 个房间、每房 256 席、全局 640 个连接。每来源每分钟 5 次开房尝试，每 10 秒 640 次连接尝试及 2048 次接管查询、3000 次其余请求，另有全局限制。512 连接同机测试不保证实际公网带宽或延迟。
- 重启不延长 10 分钟房主恢复期限、5 分钟空房期限或 24 小时房间寿命。交战房间继续计时，暂停保持不变。客户端仍在运行且邀请有效时会尝试重连。换过邀请的队员可能须使用新邀请。
- 配置目录为 /etc/orbitdps。服务端数据和 Data Protection 密钥位于 /var/lib/orbitdps。Linux 上通过专用账户、0700 目录和 0077 权限掩码保护密钥，未使用 Windows DPAPI。反向代理证书目录为 /var/lib/orbitproxy。勿分享这些目录或备份。
- 更新前在独立目录解压新版，执行 sudo bash update.sh。脚本会短暂停服，备份数据库、密钥、服务配置到 /var/backups/orbitdps 下，保留旧程序并替换二进制和服务单元。现有域名、证书与 Caddyfile 保留。更新后重新执行健康检查并实际入房。旧备份包含密钥，请妥善保管。
- 如更新失败，先停止两个服务，保留当前程序和数据，再恢复相同时间戳对应的旧程序、服务单元、配置和完整数据目录，保持原账户及权限，执行 sudo systemctl daemon-reload 和 sudo systemctl start orbitdps orbitproxy。回滚会丢失备份后的变更。不要直接覆盖活动数据库。

## 可选的 Cloudflare 网段文件

默认使用内置网段，无需修改。需要调整时，只使用 [Cloudflare 官方来源](https://www.cloudflare.com/ips/)，由管理员审核 IPv4 和 IPv6 两份列表后合并，格式为每行一个规范 CIDR。此文件替代整个内置表，会同时影响玩家限流和后台来源判断。只允许管理员写入，服务用户须有读取权限。示例中已审核的文件名为 reviewed-ranges.txt。

~~~bash
sudo install -o root -g orbitdps -m 640 reviewed-ranges.txt /etc/orbitdps/cloudflare-ranges.txt
sudo -u orbitdps /opt/orbitdps/current/server/OrbitServer --check-ranges /etc/orbitdps/cloudflare-ranges.txt
~~~

仅在显示 Cloudflare ranges OK 后，用 sudoedit /etc/orbitdps/server.env 加入单行 ORBIT_CF_RANGES=/etc/orbitdps/cloudflare-ranges.txt 。保留原配置，在维护窗口执行 sudo systemctl restart orbitdps。格式错误或不可读会阻止启动。删除该环境变量后重启即可恢复默认表。程序不会自行下载配置。

## 性能统计与限流

管理页和本机监控显示最近 60 秒的 SQLite 事务耗时（含序列化、保护和提交）、加密后的单房全量检查点大小及当前每秒提交数。房主查询与来源表溢出请求从进程启动累计。IPv4 单独计数，IPv6 同一 /64 共享配额。4096 个活跃来源占满后，新来源临时共享较小的额度，原有来源仍按各自限额处理。
