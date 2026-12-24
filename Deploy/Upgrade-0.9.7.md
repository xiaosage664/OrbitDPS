# OrbitDPS 从 v0.9.6 升级至 v0.9.7

适用于 Ubuntu 24.04 x86_64，且原来使用官方 install.sh 安装的服务器。安排停机，结束计分并让所有人退出。新旧客户端协议不同，请预先分发新客户端。请勿在生产机上重复安装。

## 1. 确认旧版状态

在服务器运行以下命令。两个服务都应为 active。确认旧版本为 0.9.6，磁盘有足够空间容纳安装包、新旧程序和完整数据备份。建议先做云盘快照。

~~~bash
sudo systemctl is-active orbitdps orbitproxy
sudo cat /etc/orbitdps/server.env | grep '^ORBIT_HOST='
df -h /opt /var "$HOME"
sudo du -sh /var/lib/orbitdps /opt/orbitdps/current
~~~

## 2. 下载并校验

在 GitHub Releases 的 v0.9.7 版本下复制 Orbit-Server-v0.9.7-linux-x64.tar.gz 的下载链接。下面的命令会提示粘贴该链接。整个步骤在同一个终端执行。校验失败请停止。

~~~bash
cd "$HOME"
work=$(mktemp -d "$HOME/orbit-097-XXXXXXXX")
cd "$work" && pwd
read -r -p '粘贴 Linux 包的 GitHub 下载链接并回车 ' url
curl -fL --retry 3 "$url" -o Orbit-Server-v0.9.7-linux-x64.tar.gz &&
echo "8996631e0246b462050b8a8d4b9f6ba05463086aa5e0cffb1358f355d66b92e5  Orbit-Server-v0.9.7-linux-x64.tar.gz" | sha256sum -c - &&
tar -xzf Orbit-Server-v0.9.7-linux-x64.tar.gz &&
bash -n update.sh && echo "校验完成"
~~~

## 3. 更新并验证

确认上一步显示校验完成，仍在新的解压目录中。只执行一次以下更新命令。

~~~bash
sudo bash update.sh
~~~

脚本短暂停止两个服务，保存数据、密钥、配置及服务单元，保留旧程序，再启动两个服务。记下最后一行输出的两个路径和时间戳。现有 Caddyfile、域名与证书保留。不要修改 DNS 或重新启用旧隧道。

~~~bash
sudo systemctl is-active orbitdps orbitproxy
host=$(sudo sed -n 's/^ORBIT_HOST=//p' /etc/orbitdps/server.env)
curl -fsS "https://$host/healthz" && echo
curl -fsS http://127.0.0.1:18769/monitor/data | head -c 240
~~~

确认 version 为 0.9.7，status 为 ok，persistent 为 true。route 随实际请求路径显示 cloudflare 或 direct。recovered 是启动时恢复的房间数，零也正常。不要公开 18769 或旧的只读 /monitor 路径。更多说明见[部署指南](README.md)。

Windows 用户将 Orbit-Client-v0.9.7-win-x64.zip 解压到新目录，双击 Public.cmd，填写原来的可信域名并保存。检查连接后用两名不同角色创建和加入同一房间，验证伤害及主动维修。升级后重新分发邀请。

## 4. 可选的独立管理后台

请先确认新版玩家站点可用。升级脚本不会自动开放管理站点。按 [Cloudflare Access 配置](Admin.md) 先保护整个管理域名，再在本次解压目录中按顺序运行下列命令。两条命令之间需到 Cloudflare 申请 Origin CA 证书。

~~~bash
sudo bash admin.sh request monitor.example.com
~~~

上面使用示例域名，请替换。只提交脚本输出的 CSR，私钥保留在服务器。拿到证书后运行以下命令。

~~~bash
sudo bash admin.sh enable
~~~

确认启用后，通过独立的橙云 DNS 记录接入管理域名。若后台配置有误，可执行 sudo bash admin.sh disable，确认玩家服务正常后再排查。若只需关闭后台，不用回退玩家服务。配置脚本会重启两个服务。完整版本回退后，管理站点将关闭，妥善保管留在 /etc/orbitdps/admin-tls 的证书和私钥。

## 5. 异常与回退

先检查日志。若只是客户端版本、域名或线路问题，优先修复这些问题。若脚本在备份或移动旧程序时中断，不要重复执行，也不要直接套用完整升级后的回退命令。

~~~bash
sudo journalctl -u orbitdps -u orbitproxy -n 80 --no-pager
sudo ls -lt /var/backups/orbitdps /opt/orbitdps
~~~

以下回退仅适用于新版已完整安装、旧程序目录和同批备份均存在的场景。会停服，生效的数据回到升级前。新版程序及其数据另存至受限的 pre-rollback 目录。请确认磁盘空间，先将第一行的占位文字替换为升级输出的时间戳。

~~~bash
stamp='替换为实际的八位日期-六位时间'
sudo bash -s -- "$stamp" <<'ROLLBACK'
set -euo pipefail
stamp="$1"
[[ "$stamp" =~ ^[0-9]{8}-[0-9]{6}$ ]]
backup="/var/backups/orbitdps/$stamp"
old="/opt/orbitdps/previous-$stamp"
test -x "$old/server/OrbitServer"
test -x "$old/caddy"
test -d "$backup/orbitdps"
for f in server.env Caddyfile orbitdps.service orbitproxy.service; do
  test -s "$backup/$f"
done
keep=$(mktemp -d /var/backups/orbitdps/pre-rollback-XXXXXXXX)
echo "保留新版到 $keep"
systemctl stop orbitproxy orbitdps
cp -a /etc/orbitdps /etc/systemd/system/orbit{dps,proxy}.service "$keep/"
mv /opt/orbitdps/current "$keep/program"
mv /var/lib/orbitdps "$keep/data"
cp -a "$old" /opt/orbitdps/current
cp -a "$backup/orbitdps" /var/lib/orbitdps
cp -a "$backup/server.env" "$backup/Caddyfile" /etc/orbitdps/
cp -a "$backup/orbitdps.service" "$backup/orbitproxy.service" /etc/systemd/system/
systemctl daemon-reload
systemctl start orbitdps orbitproxy
systemctl is-active orbitdps orbitproxy
ROLLBACK
~~~

再次核对健康接口，确认版本为 0.9.6 后再让队员使用旧客户端。不要分享任何备份、房主凭证或私钥。
