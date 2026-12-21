#!/usr/bin/env bash
# 随时显示当前部署的登录网关连接地址和 TLS 证书 SHA-256 指纹。
set -euo pipefail

base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
cd "$base"

die() {
    printf '错误: %s\n' "$*" >&2
    exit 1
}

[[ -f .env ]] || die "缺少 .env；请从部署根目录运行，或先执行 setup.sh。"
[[ -f tls/gateway.crt ]] || die "缺少 tls/gateway.crt；请检查 tls 目录。"
command -v openssl >/dev/null 2>&1 || die "未找到 OpenSSL。"

public_ip=$(sed -n 's/^PUBLIC_IP=//p' .env)
[[ "$public_ip" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]] \
    || die ".env 中的 PUBLIC_IP 缺失或格式无效。"

fingerprint_line=$(openssl x509 -in tls/gateway.crt -noout -fingerprint -sha256)
fingerprint_colon=${fingerprint_line#*=}
fingerprint_colon=${fingerprint_colon^^}
fingerprint_plain=${fingerprint_colon//:/}
cert_text=$(openssl x509 -in tls/gateway.crt -noout -text)

printf '登录网关连接地址: https://%s:7443\n' "$public_ip"
printf '资源更新地址:     http://%s:7080\n' "$public_ip"
printf '\nTLS 证书 SHA-256 指纹（64 位十六进制）:\n%s\n' "$fingerprint_plain"
printf '\n带冒号形式:\n%s\n' "$fingerprint_colon"

if [[ "$cert_text" == *"IP Address:$public_ip"* ]]; then
    printf '\n证书 SAN: 包含 %s\n' "$public_ip"
else
    printf '\n警告: 证书 SAN 不包含 %s，请重新生成或更换证书。\n' "$public_ip" >&2
fi
