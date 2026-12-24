# Orbit DPS v0.9.4 · Linux x64 部署指南

本包供小范围联测，包含 .NET 10 独立运行包、SQLite 和 Caddy 2.11.9。无需 Windows 房主开服。服务器自行维护多个房间，任何连接者均能申请开房。尚无账号认证，凭证与限流无法防止伪造伤害或分布式滥用。先邀请可信队员，观察资源与流量再扩大范围。

## 1. 准备

- 使用独立的 Ubuntu Server 24.04 x86_64 主机，启用 systemd，预留公网 IPv4。安装包不适用于 ARM、Alpine 或已用其他反向代理占用 80/443 的机器。
- 在 DNS 控制台新建 rooms 的 A 记录，指向新服务器公网 IP，初次测试选仅 DNS。示例完整域名为 rooms.example.com。若有 AAAA 记录，必须能通过对应 IPv6 到达此服务器。保留原 dps 子域名及旧隧道设置。
- 在云防火墙和主机防火墙放行 TCP 80、443。SSH 仅向自己的管理地址开放，保留当前连接直到验证新连接。不要开放 18769。应用在 127.0.0.1:18769 接收本机 Caddy 请求。不要在 Caddy 前叠加其他代理，以免按来源限流误判。
- 以下命令假定使用示例域名，实际部署请替换。上传前可对照发布包的 SHA256.txt。压缩包和完整解压目录仅交给服务器管理员。

## 2. 安装

在 Windows PowerShell 切换到压缩包所在目录，把用户名和服务器地址换成实际值。

~~~powershell
scp .\Orbit-Server-v0.9.4-linux-x64.tar.gz user@SERVER_IP:~/
ssh user@SERVER_IP
~~~

在 Linux 终端执行以下命令。先核对域名解析与 IP。安装脚本创建 orbitdps 和 orbitproxy 两个无登录权限的系统用户，启用两个同名 systemd 服务。已安装过请使用更新流程。

~~~bash
sudo apt-get update
sudo apt-get install -y curl ca-certificates iproute2 libicu74 libssl3t64 libsqlite3-0 libstdc++6 zlib1g
getent ahostsv4 rooms.example.com
mkdir -p ~/orbit-v094
tar -xzf ~/Orbit-Server-v0.9.4-linux-x64.tar.gz -C ~/orbit-v094
cd ~/orbit-v094
sudo bash install.sh rooms.example.com
sudo systemctl status orbitdps orbitproxy --no-pager
curl -fsS https://rooms.example.com/healthz
~~~

两项服务都应为 active。Caddy 首次申请证书可能需要等待。健康检查应返回 version 为 0.9.4、status 为 ok、persistent 为 true 且 publicHost 对应部署域名。根目录返回 404 属正常现象。切勿忽略证书错误。详见 [Caddy 自动 HTTPS](https://caddyserver.com/docs/automatic-https) 和 [反向代理](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy)。

## 3. 两台电脑实测

把 Windows 公网包解压到独立目录。Client/server.txt 仅填上面的域名，所有队员相同。运行 Public.cmd，点「检查连接」。房主选择 EVE 角色，创建房间、复制邀请。第二台电脑选择不同角色并加入，确认双方看见彼此，开始后再核对实际伤害。HTTPS 检查通过只能确认控制接口，入房才会验证 WSS。

## 4. 运维及故障排查

~~~bash
sudo journalctl -u orbitdps -u orbitproxy -n 80 --no-pager
sudo systemctl restart orbitdps
sudo ss -lntp
~~~

- HTTPS 失败时核对 DNS、主机时钟、防火墙、域名和证书日志。WSS 失败时核对邀请、客户端版本及代理设置。HTTP 429 表示触发频率限制或房间已满。
- 默认最多 8 个房间、每房 256 席、全局 640 个连接。每来源每分钟 5 次开房尝试，每 10 秒 640 次连接尝试及 3000 次其余请求，另有全局限制。512 连接同机测试不保证实际公网带宽或延迟。
- 重启不延长 10 分钟房主恢复期限、15 分钟空房期限或 24 小时房间寿命。交战房间继续计时，暂停保持不变。客户端仍在运行且邀请有效时会尝试重连。换过邀请的队员可能须使用新邀请。
- 配置目录为 /etc/orbitdps。服务端数据和 Data Protection 密钥位于 /var/lib/orbitdps。Linux 上通过专用账户、0700 目录和 0077 权限掩码保护密钥，未使用 Windows DPAPI。反向代理证书目录为 /var/lib/orbitproxy。勿分享这些目录或备份。
- 更新前在独立目录解压新版，执行 sudo bash update.sh。脚本会短暂停服，备份数据库、密钥、服务配置到 /var/backups/orbitdps 下，保留旧程序并替换二进制和服务单元。现有域名、证书与 Caddyfile 保留。更新后重新执行健康检查并实际入房。旧备份包含密钥，请妥善保管。
- 如更新失败，先停止两个服务，保留当前程序和数据，再恢复相同时间戳对应的旧程序、服务单元、配置和完整数据目录，保持原账户及权限，执行 sudo systemctl daemon-reload 和 sudo systemctl start orbitdps orbitproxy。回滚会丢失备份后的变更。不要直接覆盖活动数据库。
