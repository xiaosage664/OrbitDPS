# OrbitDPS 从 v1.0.1、v1.0.0 或 v0.9.7 升级至 v1.0.2

适用于 Ubuntu 24.04 x86_64 且之前用项目 install.sh 安装的服务器。v0.9.8 仅更新了 Windows 客户端。先让玩家离房并升级客户端，v1.0.2 客户端兼容 v0.9.7 和 v1.0.0 服务端，v1.0.0 与 v1.0.1 客户端可继续连接 v1.0.2 服务端。选没有战斗的时段，通知队员会断线，结束计分并保存战绩。离线、空房的 5 分钟期限包含停机时间。建议先做云盘快照。

v1.0.2 兼容原有持久化格式和代理配置。默认继续使用内置 Cloudflare 网段，管理员无需额外设置。升级后本机与管理面板显示数据库提交和房主查询指标。建议使用可信来源的[发布公钥检查签名](Signing.md)，尤其是首次下载或从旧版手动升级时。

## 1. 检查服务器

在服务器终端运行。把文中 rooms.example.com 改成玩家服务域名。两项服务都应 active，健康接口的 serverVersion（若无此字段则看 version）应显示 1.0.1、1.0.0 或 0.9.7，且 persistent 为 true。检查磁盘能容纳解压文件、程序和数据备份。若路径或版本不符，先核对原部署方式。

~~~bash
sudo systemctl is-active orbitdps orbitproxy
curl -fsS --max-time 15 https://rooms.example.com/healthz
echo
df -h "$HOME" /opt /var
sudo du -sh /var/lib/orbitdps /etc/orbitdps /opt/orbitdps/current
~~~

## 2. 下载、校验与升级

在同一终端逐段执行。先下载到全新的目录。仅当显示校验 OK 并解压成功后再继续。下载或校验失败时请停止，原服务仍在运行。

~~~bash
work=$(mktemp -d "$HOME/orbit-102-XXXXXXXX") &&
cd "$work" &&
curl -fL --retry 3 https://github.com/xiaosage664/OrbitDPS/releases/download/v1.0.2/Orbit-Server-v1.0.2-linux-x64.tar.gz -o OrbitServer.tar.gz &&
echo 'dea95236d42a7838a0424b513b7df105d6593c5422e49f5ba0d65f59c6d80f0e  OrbitServer.tar.gz' | sha256sum -c - &&
tar -xzf OrbitServer.tar.gz &&
pwd
~~~

确认全员退出后执行下方命令一次。它会停止两个服务，备份数据、密钥、配置和服务单元，保留旧程序，再安装新程序、启动和检查本机服务版本。记下最后输出的 Backup 与 Previous binaries 路径。保留原来的 DNS、Caddyfile、证书和 Cloudflare Access 配置。无需运行 install.sh 或 admin.sh。

~~~bash
sudo bash update.sh
~~~

## 3. 验收

检查 `serverVersion`（实际版本）为 `1.0.2`，`minWireVersion` 和 `wireVersion` 都是 2。为让旧客户端继续连接，`version` 字段固定为 `1.0.0`。管理后台使用实际版本。不要单独拷贝 update.sh 或 admin.sh，须保留同包中的 VERSION 文件。

~~~bash
sudo systemctl is-active orbitdps orbitproxy
curl -fsS --max-time 15 https://rooms.example.com/healthz
echo
~~~

应当看到两行 active，serverVersion 为 1.0.2、status 为 ok、persistent 为 true 和原域名。使用 Cloudflare 代理时 route 通常为 cloudflare。recovered 是启动时恢复的房间数，可以为零。使用原来的后台地址登录并查看服务状态。两台客户端检查连接，创建并加入临时房间，验证伤害、维修、趋势和切换排序。若要验证空房到期，使用暂离让所有角色离线并等满 5 分钟，再试原邀请。房主主动解散无法测试超时。

## 4. 异常与回滚

脚本报错时不要重复执行。先确认中断位置，查看日志以及备份是否齐全。不要把配置、数据库、密钥或完整日志公开。

~~~bash
sudo journalctl -u orbitdps -u orbitproxy -n 80 --no-pager
sudo ls -lt /var/backups/orbitdps /opt/orbitdps
~~~

以下仅用于已完整替换程序、必须恢复旧版且同一批备份完整的情况。若在备份或移动旧程序阶段中断，请先核对实际目录，勿直接运行。回滚会使在线数据回到升级前，之后的变更单独保存在受限目录。先检查磁盘空间。替换第一行引号内的时间戳，使用升级输出的 UTC 目录名，切勿混用不同批次。

~~~bash
sudo bash -s -- 'YYYYMMDD-HHMMSS' <<'ROLLBACK'
set -euo pipefail
stamp=$1
[[ $stamp =~ ^[0-9]{8}-[0-9]{6}$ ]]
old="/opt/orbitdps/previous-$stamp"
backup="/var/backups/orbitdps/$stamp"
test -x "$old/server/OrbitServer"
test -x "$old/caddy"
test -d "$backup/orbitdps"
test -d /opt/orbitdps/current
test -d /var/lib/orbitdps
test -d /etc/orbitdps
for f in config/server.env config/Caddyfile orbitdps.service orbitproxy.service; do
  test -s "$backup/$f"
done
keep=$(mktemp -d /var/backups/orbitdps/pre-rollback-XXXXXXXX)
echo "保留新版到 $keep"
systemctl stop orbitproxy orbitdps
cp -a /etc/systemd/system/orbit{dps,proxy}.service "$keep/"
mv /opt/orbitdps/current "$keep/program"
mv /var/lib/orbitdps "$keep/data"
mv /etc/orbitdps "$keep/config"
cp -a "$old" /opt/orbitdps/current
cp -a "$backup/orbitdps" /var/lib/orbitdps
cp -a "$backup/config" /etc/orbitdps
cp -a "$backup/orbitdps.service" "$backup/orbitproxy.service" /etc/systemd/system/
systemctl daemon-reload
systemctl start orbitdps orbitproxy
systemctl is-active orbitdps orbitproxy
ROLLBACK
~~~

回滚后再次检查健康接口恢复到升级前的版本，验证原管理后台和实际入房。请勿用旧程序直接打开新版数据库。
