#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
fail() { echo "$*" >&2; exit 1; }
[[ $EUID == 0 && $(uname -m) == x86_64 && -d /run/systemd/system ]] || fail 'Requires root, systemd and x86_64.'
[[ $# == 1 ]] || fail "Usage: sudo bash install.sh rooms.your-domain.com"
[[ "$1" != *$'\n'* ]] || fail 'Invalid domain'
host=$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')
[[ $host =~ ^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,62}$ && $host != *- && $host != *.local && $host != *.test && $host != *.invalid && $host != *.localhost && $host != *.example && $host != *..* && $(printf %s "$host" | wc -c) -le 253 ]] || fail 'Usage: sudo bash install.sh rooms.your-domain.com'
for tool in curl systemctl useradd ss; do command -v "$tool" >/dev/null || fail "Missing $tool"; done
[[ -f server/OrbitServer && -f caddy && -f server/libe_sqlite3.so ]] || fail 'Incomplete package'
[[ ! -e /etc/orbitdps/server.env && ! -e /opt/orbitdps/current ]] || fail 'Orbit already installed. Use update.sh.'
[[ -z $(ss -H -lnt '( sport = :80 or sport = :443 or sport = :18769 )') ]] || fail 'Port 80, 443 or 18769 is in use'
for unit in orbitproxy orbitdps; do
    if id "$unit" >/dev/null 2>&1 || [[ -e /etc/systemd/system/$unit.service ]]; then fail "Existing account or unit: $unit"; fi
done
install -d -m 755 /etc/orbitdps /opt/orbitdps/current
install -m 755 caddy /opt/orbitdps/current/caddy
install -m 644 Caddyfile /etc/orbitdps/Caddyfile
export ORBIT_HOST="$host"
/opt/orbitdps/current/caddy validate --config /etc/orbitdps/Caddyfile --adapter caddyfile
cp -R server /opt/orbitdps/current/
chown -R root:root /opt/orbitdps/current
chmod -R u=rwX,go=rX /opt/orbitdps/current
chmod 755 /opt/orbitdps/current/server/OrbitServer
printf 'ORBIT_HOST=%s\n' "$host" >/etc/orbitdps/server.env
for unit in orbitdps orbitproxy; do
    useradd --system --user-group --home-dir "/var/lib/$unit" --no-create-home --shell /usr/sbin/nologin "$unit"
    install -m 644 "$unit.service" /etc/systemd/system/
done
systemctl daemon-reload
systemctl enable --now orbitdps orbitproxy
systemctl is-active orbitdps orbitproxy
echo "Check https://$host/healthz after certificate issuance."
