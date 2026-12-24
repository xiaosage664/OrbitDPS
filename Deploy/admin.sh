#!/usr/bin/env bash
# Optional Cloudflare Access site for the standard Ubuntu deployment.
set -euo pipefail
umask 077
cd -- "$(dirname -- "$0")"
release=$(cat VERSION)
[[ $release =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid VERSION"; exit 1; }
die() { echo "$*" >&2; exit 1; }
[[ $EUID == 0 ]] || die 'Run with sudo bash admin.sh'
etc=/etc/orbitdps
tls=$etc/admin-tls
envfile=$etc/server.env
cfg=$etc/Caddyfile
caddy=/opt/orbitdps/current/caddy
[[ -s $envfile && -s $cfg && -x $caddy ]] || die 'Standard Orbit installation not found'
exec 9>/run/orbitdps-admin.lock
flock -n 9 || die 'Another admin operation is running'
player=$(sed -n 's/^ORBIT_HOST=//p' "$envfile")
domain() { [[ $# == 1 && $1 =~ ^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$ && $(printf %s "$1" | wc -c) -le 253 ]]; }
domain "$player" || die 'Check ORBIT_HOST in server.env'
action=${1:-}
case "$action" in
request)
    host=${2:-}
    domain "$host" && [[ $host != "$player" ]] || die 'Use a separate lowercase hostname'
    install -d -o root -g orbitproxy -m 750 "$tls"
    if [[ -e $tls/host ]]; then
        [[ $(cat "$tls/host") == "$host" ]] || die 'Refusing to replace a different site'
    fi
    if [[ ! -s $tls/origin.key ]]; then
        openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tls/origin.key" 2>/dev/null
    fi
    chown root:orbitproxy "$tls/origin.key"
    chmod 640 "$tls/origin.key"
    echo "$host" >"$tls/host"
    openssl req -new -key "$tls/origin.key" -subj "/CN=$host" -addext "subjectAltName=DNS:$host" -out "$tls/origin.csr"
    cat "$tls/origin.csr"
    exit 0 ;;
enable|disable) ;;
*) die 'Usage: admin.sh request HOST | enable | disable' ;;
esac
marker='# BEGIN ORBIT ACCESS'
if [[ $action == enable ]]; then
    [[ -s $tls/host && -s $tls/origin.key && -s monitor.caddy ]] || die 'Run request first in this release directory'
    host=$(cat "$tls/host")
    domain "$host" && [[ $host != "$player" ]] || die 'Invalid management host'
    if grep -q '^ORBIT_ADMIN_HOST=' "$envfile" || grep -Fqx "$marker" "$cfg"; then die 'Admin already configured. Check configuration first.'; fi
    echo "管理域名 $host  玩家域名 $player"
    read -r -p '已为整个管理域名配置 Access 白名单？输入 YES 继续：' ok
    [[ $ok == YES ]] || die 'Cancelled'
    read -r -p '团队域名（如 myteam.cloudflareaccess.com）：' team
    domain "$team" && [[ $team =~ ^[a-z0-9-]+\.cloudflareaccess\.com$ ]] || die 'Invalid team domain'
    read -r -p '应用 AUD（64 位十六进制）：' aud
    [[ $aud =~ ^[0-9a-fA-F]{64}$ ]] || die 'Invalid AUD'
    read -r -p '允许登录的管理员邮箱（一个）：' email
    [[ $email =~ ^[a-zA-Z0-9._+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$ ]] || die 'Invalid email'
    echo '粘贴 PEM 源证书（包括 BEGIN 和 END CERTIFICATE 行），最后回车。不要粘贴私钥。'
    cert=$(mktemp "$tls/.cert.XXXXXXXX")
    trap 'rm -f -- "$cert"' EXIT
    while IFS= read -r line; do
        line=$(printf %s "$line" | tr -d '\r')
        [[ $line != *'PRIVATE KEY'* ]] || die 'Expected certificate, not a key'
        printf '%s\n' "$line" >>"$cert"
        [[ $line != '-----END CERTIFICATE-----' ]] || break
    done
    openssl x509 -in "$cert" -noout -checkend 86400
    openssl x509 -in "$cert" -noout -checkhost "$host" | grep -Fq 'does match certificate' || die 'Wrong certificate hostname'
    cmp -s <(openssl x509 -in "$cert" -pubkey -noout) <(openssl pkey -in "$tls/origin.key" -pubout) || die 'Wrong certificate key'
else
    grep -Fqx "$marker" "$cfg" && grep -Fqx '# END ORBIT ACCESS' "$cfg" || die 'Managed site not found'
fi
install -d -m 700 /var/backups/orbitdps
save=$(mktemp -d /var/backups/orbitdps/admin-XXXXXXXX)
cp -a "$cfg" "$envfile" "$save/"
echo "Admin config backup: $save"
sed '/^# BEGIN ORBIT ACCESS$/,/^# END ORBIT ACCESS$/d' "$cfg" >"$save/new.caddy"
sed '/^ORBIT_ADMIN_HOST=/d; /^ORBIT_ACCESS_TEAM=/d; /^ORBIT_ACCESS_AUD=/d; /^ORBIT_ADMIN_EMAILS=/d' "$envfile" >"$save/new.env"
export ORBIT_HOST="$player"
if [[ $action == enable ]]; then
    install -m 640 -o root -g orbitproxy "$cert" "$tls/origin.pem"
    export ORBIT_ADMIN_HOST="$host"
    printf '\nORBIT_ADMIN_HOST=%s\nORBIT_ACCESS_TEAM=%s\nORBIT_ACCESS_AUD=%s\nORBIT_ADMIN_EMAILS=%s\n' "$host" "$team" "$aud" "$email" >>"$save/new.env"
    printf '\n%s\n' "$marker" >>"$save/new.caddy"
    cat monitor.caddy >>"$save/new.caddy"
    printf '\n# END ORBIT ACCESS\n' >>"$save/new.caddy"
fi
"$caddy" validate --adapter caddyfile --config "$save/new.caddy"
restore() {
    trap - ERR
    echo 'Activation failed. Restoring the previous configuration.' >&2
    cp -a "$save/server.env" "$save/Caddyfile" "$etc/"
    systemctl restart orbitdps orbitproxy
    exit 1
}
trap restore ERR
install -m 600 "$save/new.env" "$envfile"
install -m 644 "$save/new.caddy" "$cfg"
systemctl restart orbitdps orbitproxy
sleep 3
systemctl is-active --quiet orbitdps
systemctl is-active --quiet orbitproxy
curl --noproxy '*' -fsS --max-time 6 http://127.0.0.1:18769/monitor/data -o "$save/health.json"
grep -Fq "\"version\":\"$release\"" "$save/health.json"
trap - ERR
echo "Orbit admin $action OK"
