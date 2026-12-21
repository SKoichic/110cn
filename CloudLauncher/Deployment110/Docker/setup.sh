#!/usr/bin/env bash
# 在部署根目录内完成首次初始化。重复执行只复用已有 .env/TLS/配置，
# 不会覆盖已经生成的密码、证书或玩家数据库。
set -euo pipefail
umask 077

base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
cd "$base"

die() {
    echo "错误: $*" >&2
    exit 1
}

require_file() {
    [[ -f "$1" ]] || die "缺少文件: $1"
}

compose() {
    docker compose -f "$base/compose.yaml" "$@"
}

command -v docker >/dev/null 2>&1 || die "未找到 Docker。"
docker compose version >/dev/null 2>&1 || die "未找到 Docker Compose v2。"
command -v openssl >/dev/null 2>&1 || die "未找到 OpenSSL。"

public_ip_arg=${1:-}
[[ -z "$public_ip_arg" || "$public_ip_arg" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || die "公网 IPv4 地址格式无效。"

require_file Dockerfile
require_file .dockerignore
require_file compose.yaml
require_file config/server.json
require_file config/local.json.template
require_file mysql/init/01-db-users.sh
require_file show-connection.sh
require_file image/game/Serve100.Host
require_file image/gateway/HF100.CloudGateway
require_file data/game/Data/Pvf/Script.pvf
require_file data/game/Data/Pvf/sk.dat
require_file data/game/Data/Client110Profile.json

mkdir -p data/game/config data/game/runtime data/gateway/runtime mysql/data mysql/init tls client-updates
chown 999:999 mysql/data
chmod 0700 mysql/data

if [[ -f .env ]]; then
    set -a
    # .env 由本脚本生成，只包含十六进制密钥、IP 和数字参数。
    . "$base/.env"
    set +a
    if [[ -n "$public_ip_arg" && "${PUBLIC_IP:-}" != "$public_ip_arg" ]]; then
        die ".env 中的 PUBLIC_IP=${PUBLIC_IP:-} 与本次传入的 $public_ip_arg 不一致。"
    fi
    [[ -n "${PUBLIC_IP:-}" ]] || die ".env 中缺少 PUBLIC_IP。"
else
    [[ -n "$public_ip_arg" ]] || die "首次执行需要公网 IPv4 参数，例如: bash setup.sh 203.0.113.10"
    PUBLIC_IP="$public_ip_arg"
    MYSQL_ROOT_PASSWORD=$(openssl rand -hex 32)
    DNF110_RUNTIME_PASSWORD=$(openssl rand -hex 32)
    DNF110_MAINTENANCE_PASSWORD=$(openssl rand -hex 32)
    CERTIFICATE_PASSWORD=$(openssl rand -hex 24)
    CLOUD_TUNNEL_KEY=$(openssl rand -hex 32)
    GAME_HEAP_HARD_LIMIT=${GAME_HEAP_HARD_LIMIT:-0xC0000000}
    GATEWAY_HEAP_HARD_LIMIT=${GATEWAY_HEAP_HARD_LIMIT:-0x18000000}
    READY_TIMEOUT_SECONDS=${READY_TIMEOUT_SECONDS:-900}
    cat > .env <<EOF
PUBLIC_IP=$PUBLIC_IP
MYSQL_ROOT_PASSWORD=$MYSQL_ROOT_PASSWORD
DNF110_RUNTIME_PASSWORD=$DNF110_RUNTIME_PASSWORD
DNF110_MAINTENANCE_PASSWORD=$DNF110_MAINTENANCE_PASSWORD
CERTIFICATE_PASSWORD=$CERTIFICATE_PASSWORD
CLOUD_TUNNEL_KEY=$CLOUD_TUNNEL_KEY
GAME_HEAP_HARD_LIMIT=$GAME_HEAP_HARD_LIMIT
GATEWAY_HEAP_HARD_LIMIT=$GATEWAY_HEAP_HARD_LIMIT
READY_TIMEOUT_SECONDS=$READY_TIMEOUT_SECONDS
EOF
fi

[[ -n "${CLOUD_TUNNEL_KEY:-}" ]] || die ".env 中缺少 CLOUD_TUNNEL_KEY。"
[[ -n "${CERTIFICATE_PASSWORD:-}" ]] || die ".env 中缺少 CERTIFICATE_PASSWORD。"

if [[ ! -f tls/gateway.pfx || ! -f tls/gateway.crt || ! -f tls/gateway.key ]]; then
    echo "[1/6] 生成 TLS 证书与云服环境配置"
    cat > tls/openssl.cnf <<EOF
[req]
distinguished_name = dn
x509_extensions = v3_req
prompt = no

[dn]
CN = $PUBLIC_IP

[v3_req]
subjectAltName = IP:$PUBLIC_IP
keyUsage = digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth
EOF
    openssl_image=${ASPNET_IMAGE:-mcr.microsoft.com/dotnet/aspnet:10.0}
    docker run --rm \
        -e HF100_GATEWAY_CERTIFICATE_PASSWORD="$CERTIFICATE_PASSWORD" \
        -v "$base/tls:/tls" -w /tls "$openssl_image" \
        bash -ceu 'openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes -keyout gateway.key -out gateway.crt -config openssl.cnf; openssl pkcs12 -export -out gateway.pfx -inkey gateway.key -in gateway.crt -passout env:HF100_GATEWAY_CERTIFICATE_PASSWORD; rm -f openssl.cnf'
else
    echo "[1/6] 复用现有 TLS 证书"
fi
openssl x509 -in tls/gateway.crt -noout -text | grep -Fq "IP Address:$PUBLIC_IP" \
    || die "TLS 证书的 SAN 不包含 $PUBLIC_IP；请删除 tls/gateway.* 后重新生成。"
chown 1654:1654 tls/gateway.pfx
chmod 0600 tls/gateway.pfx
chmod 0600 tls/gateway.key

cat > cloud.env <<EOF
S9A1_CLOUD_ENABLED=true
S9A1_CLOUD_DIRECT_ENABLED=true
S9A1_CLOUD_DIRECT_ADDRESS='$PUBLIC_IP'
S9A1_CLOUD_TUNNEL_KEY='$CLOUD_TUNNEL_KEY'
HF100_GATEWAY_CERTIFICATE='/tls/gateway.pfx'
HF100_GATEWAY_CERTIFICATE_PASSWORD='$CERTIFICATE_PASSWORD'
S9A1_MYSQL_RUNTIME_CONNECTION='Server=127.0.0.1;Port=3306;Database=dnf110_cloud;User ID=dnf110_runtime;Password=$DNF110_RUNTIME_PASSWORD;SslMode=Required'
S9A1_MYSQL_MAINTENANCE_CONNECTION='Server=127.0.0.1;Port=3306;Database=dnf110_cloud;User ID=dnf110_maintenance;Password=$DNF110_MAINTENANCE_PASSWORD;SslMode=Required'
TZ='Asia/Shanghai'
EOF
chmod 0600 .env cloud.env

chmod 0755 mysql/init mysql/init/01-db-users.sh
chmod -R u=rwX,go=rX data/game/Data
chmod 0755 client-updates
chown -R 1654:1654 data/game/config data/game/runtime data/gateway/runtime

echo "[2/6] 构建应用镜像"
compose config -q
compose build game

echo "[3/6] 启动 MySQL"
compose up -d mysql
mysql_healthy=0
for _ in $(seq 1 90); do
    if [[ "$(docker inspect -f '{{.State.Health.Status}}' s10a3-mysql 2>/dev/null || true)" == "healthy" ]]; then
        mysql_healthy=1
        break
    fi
    sleep 2
done
if [[ "$mysql_healthy" != 1 ]]; then
    compose logs --tail=100 mysql >&2 || true
    die "MySQL 在 180 秒内未就绪。"
fi

server_uuid=$(compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -uroot --protocol=socket -N -B -e "SELECT @@server_uuid"')
[[ "$server_uuid" =~ ^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$ ]] \
    || die "无法读取有效的 MySQL @@server_uuid: $server_uuid"

if [[ ! -f data/game/config/local.json ]]; then
    sed "s/__SERVER_UUID__/$server_uuid/g" config/local.json.template > data/game/config/local.json
elif ! grep -Eq "\"ServerUuid\"[[:space:]]*:[[:space:]]*\"$server_uuid\"" data/game/config/local.json; then
    if grep -Eq '"ServerUuid"[[:space:]]*:[[:space:]]*""' data/game/config/local.json; then
        sed -i -E "s/(\"ServerUuid\"[[:space:]]*:[[:space:]]*)\"/\1\"$server_uuid\"/" data/game/config/local.json
    else
        die "local.json 的 ServerUuid 与当前 MySQL 实例不一致。"
    fi
fi
install -m 0644 config/server.json data/game/config/server.json
chown -R 1654:1654 data/game/config

echo "[4/6] 初始化数据库（仅首次）"
if ! grep -Eq '"DatabaseId"[[:space:]]*:[[:space:]]*"[0-9a-fA-F-]{36}"' data/game/config/local.json; then
    compose --profile init run --rm db-init
fi
grep -Eq '"DatabaseId"[[:space:]]*:[[:space:]]*"[0-9a-fA-F-]{36}"' data/game/config/local.json \
    || die "数据库初始化未写回 DatabaseId。"
chown -R 1654:1654 data/game/config

echo "[5/6] 启动游戏服务与账号网关"
log_file="$base/data/game/runtime/local-server.stdout.log"
start_offset=0
if [[ -f "$log_file" ]]; then
    start_offset=$(stat -c %s "$log_file")
fi
compose up -d

ready=0
deadline=$(( $(date +%s) + READY_TIMEOUT_SECONDS ))
while [[ $(date +%s) -lt $deadline ]]; do
    if [[ -f "$log_file" ]]; then
        size=$(stat -c %s "$log_file")
        if [[ "$size" -lt "$start_offset" ]]; then
            start_offset=0
        fi
        if tail -c +$((start_offset + 1)) "$log_file" 2>/dev/null | grep -q 'FoundationReady'; then
            ready=1
            break
        fi
    fi
    if [[ "$(docker inspect -f '{{.State.Running}}' s10a3-game 2>/dev/null || true)" != "true" ]]; then
        compose logs --tail=100 game >&2 || true
        die "游戏服务已退出。"
    fi
    sleep 5
done
if [[ "$ready" != 1 ]]; then
    tail -n 80 "$log_file" >&2 || true
    die "游戏服务在 $READY_TIMEOUT_SECONDS 秒内未出现 FoundationReady。"
fi

gateway_ready=0
for _ in $(seq 1 60); do
    if command -v curl >/dev/null 2>&1; then
        if curl -kfsS --max-time 5 https://127.0.0.1:7443/health >/dev/null 2>&1; then
            gateway_ready=1
            break
        fi
    elif (exec 3<>/dev/tcp/127.0.0.1/7443) 2>/dev/null; then
        gateway_ready=1
        break
    fi
    sleep 2
done
if [[ "$gateway_ready" != 1 ]]; then
    compose logs --tail=100 gateway >&2 || true
    die "账号网关未在预期时间内就绪。"
fi

echo "[6/6] 部署完成"
bash "$base/show-connection.sh"
compose ps
