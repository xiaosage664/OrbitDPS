#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
release=$(cat VERSION)
[[ $release =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid VERSION"; exit 1; }
base=/opt/orbitdps
[[ $EUID == 0 && -f /etc/orbitdps/server.env && -d $base/current/server && -f server/OrbitServer && -f server/libe_sqlite3.so && -f caddy ]] || exit 1
stamp=$(date -u +%Y%m%d-%H%M%S)
save="/var/backups/orbitdps/$stamp"
install -d -m 700 "$save"
systemctl stop orbitproxy orbitdps
trap 'echo "Update interrupted. Backup directory: $save" >&2' ERR
cp -a /var/lib/orbitdps "$save/"
cp -a /etc/orbitdps "$save/config"
cp -a /etc/systemd/system/orbit{dps,proxy}.service "$save/"
mv "$base/current" "$base/previous-$stamp"
install -d -m 755 "$base/current"
cp -R server "$base/current/"
install -m 755 caddy "$base/current/"
chown -R root:root "$base/current"
chmod -R u=rwX,go=rX "$base/current"
chmod 755 "$base/current/server/OrbitServer"
install -m 644 orbit{dps,proxy}.service /etc/systemd/system/
systemctl daemon-reload
systemctl start orbitdps orbitproxy
systemctl is-active --quiet orbitdps
systemctl is-active --quiet orbitproxy
curl --noproxy '*' --retry 6 --retry-connrefused --retry-delay 1 -fsS --max-time 5 http://127.0.0.1:18769/monitor/data -o "$save/health.json"
grep -Fq "\"version\":\"$release\"" "$save/health.json"
echo "Backup: $save. Previous binaries: $base/previous-$stamp"
