#!/usr/bin/env bash
set -euo pipefail

# 仅在 mysql/data 为空、官方镜像执行 /docker-entrypoint-initdb.d 时运行。
# 所有密码由 compose 的 .env 注入，不在本文件中保存。
mysql --protocol=socket -uroot -p"${MYSQL_ROOT_PASSWORD}" <<SQL
CREATE USER IF NOT EXISTS 'dnf110_runtime'@'127.0.0.1' IDENTIFIED BY '${DNF110_RUNTIME_PASSWORD}';
CREATE USER IF NOT EXISTS 'dnf110_maintenance'@'127.0.0.1' IDENTIFIED BY '${DNF110_MAINTENANCE_PASSWORD}';
GRANT SELECT, INSERT, UPDATE, DELETE ON dnf110_cloud.* TO 'dnf110_runtime'@'127.0.0.1';
GRANT ALL PRIVILEGES ON dnf110_cloud.* TO 'dnf110_maintenance'@'127.0.0.1';
FLUSH PRIVILEGES;
SQL
