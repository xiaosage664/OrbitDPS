#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
base=/opt/orbitdps
[[ $EUID == 0 && -f /etc/orbitdps/server.env && -d $base/current/server && -f server/OrbitServer && -f server/libe_sqlite3.so && -f caddy ]] || exit 1
stamp=$(date -u +%Y%m%d-%H%M%S)
save="/var/backups/orbitdps/$stamp"
install -d -m 700 "$save"
systemctl stop orbitproxy orbitdps
trap 'echo "Update interrupted. Backup directory: $save" >&2' ERR
cp -a /var/lib/orbitdps /etc/orbitdps/server.env /etc/orbitdps/Caddyfile "$save/"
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
systemctl is-active orbitdps orbitproxy
echo "Backup: $save. Previous binaries: $base/previous-$stamp"
