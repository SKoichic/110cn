# DNF 110CN Docker 服务端

本目录提供面向 Linux x64 + Docker Compose 的 110CN 云服部署文件。运行时镜像为
`mcr.microsoft.com/dotnet/aspnet:10.0`，游戏服务端和账号网关使用同一镜像中的两个入口；
数据库使用低内存配置的 MySQL 8.4。

> 当前游戏服务端和网关会校验 MySQL 8.4 的 `@@server_uuid`、`utf8mb4_0900_*` 排序规则和
> `REGEXP_LIKE` 约束，**不接受 MariaDB**。本套件通过关闭 `performance_schema`、关闭 binlog、
> 缩小 InnoDB buffer pool 和限制容器内存来降低 MySQL 占用。

## 目录布局

部署根目录可自由选择，下文以 `/root/s10a3_server` 为例，所有文件都在该目录内：

```text
/root/s10a3_server/
  .env                         # 生成，包含所有密钥和内存参数，权限 600
  cloud.env                    # 生成，传给游戏服和网关
  compose.yaml
  Dockerfile
  .dockerignore
  setup.sh
  show-connection.sh            # 随时查看登录网关地址与证书指纹
  image/
    game/                      # Serve100.Host 的 linux-x64 发布产物
    gateway/                   # HF100.CloudGateway 的 linux-x64 发布产物
  config/
    server.json
    local.json.template
  data/
    game/
      config/                  # 运行时配置；初始化后写入 DatabaseId
      Data/                    # channel_info.etc、Script.pvf、sk.dat 等只读资源
      runtime/                 # 游戏进程日志与运行文件
    gateway/runtime/           # 网关进程日志
  mysql/
    data/                      # MySQL 数据目录
    init/01-db-users.sh
  tls/                         # 自签证书与仅登录器使用的 SHA-256 指纹
  client-updates/              # 资源热更新目录，由 publish-client-update.sh 生成
```

游戏 Host 的 MySQL 连接校验只接受回环地址，因此三个服务使用 `network_mode: host`，
MySQL 自身只绑定 `127.0.0.1:3306`。不要把 3306 改为公网监听。

## 1. 在构建机准备发布产物

在仓库根目录执行；输出目录必须位于后续要上传的部署根目录中：

```powershell
$out = 'Work\DockerServer110'
$common = @('-c','Release','-r','linux-x64','--self-contained','false',
  '-p:AppHostRuntimeIdentifier=linux-x64','-p:NuGetAudit=false',
  '-p:DebugType=None','-p:DebugSymbols=false','-m:1','/nr:false')
dotnet publish Server/src/Serve100.Host/Serve100.Host.csproj @common -o "$out\image\game"
dotnet publish CloudLauncher/Gateway/HF100.CloudGateway.csproj @common -o "$out\image\gateway"
```

把本目录中的 `Dockerfile`、`.dockerignore`、`compose.yaml`、`setup.sh`、
`show-connection.sh`、`config/`、`mysql/` 复制到部署根目录
（`mysql/init/01-db-users.sh` 随目录复制，`mysql/data` 由
首次启动创建）。
把 `Server/Data/` 复制为 `data/game/Data/`，再放入与客户端一致的 `Script.pvf`，
并使用与 110CN PVF 配套的 `sk.dat`（参考大小为 1,664 字节）以及
`Client110Profile.json`。`Script.pvf` 和玩家数据不得提交到 Git。

## 2. 启动并初始化

服务器需要 Docker、Docker Compose v2 和 Bash。首次启动：

```bash
cd /root/s10a3_server
bash setup.sh <服务器公网IPv4>
```

`setup.sh` 只在部署目录内创建或更新应用配置、资源、数据库目录和日志；Docker 引擎自身的
镜像与容器元数据仍由宿主机 Docker 的 data-root 管理。脚本依次执行：

1. 生成 `.env`、TLS 自签证书（SAN 为公网 IPv4）、`cloud.env`；
2. 构建 `dnf110-server:local` 镜像（基础镜像已包含 OpenSSL 3）；
3. 启动低内存 MySQL，等待健康检查通过，读取 `@@server_uuid` 写入
   `data/game/config/local.json`；
4. 运行 `Serve100.Host --initialize-cloud-database`，创建并激活游戏表与账号表；
5. 启动游戏服务和账号网关，等待游戏日志出现 `FoundationReady` 与网关 `/health` 返回 200，
   最后调用 `show-connection.sh` 输出连接信息和证书指纹。

初始化完成后，`local.json` 中的 `DatabaseId` 会被服务端回写；不要删除
`mysql/data/`，否则必须重新初始化并生成新的 `DatabaseId`。
重复执行 `setup.sh` 会复用已有 `.env`、TLS 证书、`local.json` 和数据库；它不会
重新生成密钥，也不会清空玩家数据。

## 3. 日常操作

```bash
cd /root/s10a3_server
docker compose ps
docker compose logs --tail=100 game gateway mysql
docker compose restart game gateway
docker compose down                       # 停止（保留数据）
```

游戏和网关日志同时写入 `data/game/runtime/local-server.*.log` 与
`data/gateway/runtime/local-server.*.log`，并按原有 8 MiB 上限轮转。停止时给游戏
60 秒保存时间；不要直接 `docker kill` 正在进行的玩家事务。

### 3.1 查看登录网关地址和证书指纹

```bash
cd /root/s10a3_server
bash show-connection.sh
```

脚本读取部署目录中的 `.env` 和 `tls/gateway.crt`，输出登录器需要的 HTTPS 地址、
资源更新地址、64 位十六进制 SHA-256 指纹和带冒号形式；证书 SAN 不匹配公网 IP 时
会给出警告。证书或公网 IP 变更后重新执行即可，不需要重启服务。旧版本部署目录首次
升级时，把 `show-connection.sh` 一并复制到部署根目录。

不依赖脚本时也可以直接执行：

```bash
grep '^PUBLIC_IP=' .env
openssl x509 -in tls/gateway.crt -noout -fingerprint -sha256
# 核对正在运行的网关实际提供的证书（需网关已启动）
echo | openssl s_client -connect 127.0.0.1:7443 2>/dev/null | openssl x509 -noout -fingerprint -sha256
curl -ksS --max-time 5 https://127.0.0.1:7443/api/v1/info
```

`/api/v1/info` 中的 `channelHost`/`channelPort` 是网关下发给客户端的游戏频道入口；
`adapterReady` 表示游戏后端当前是否就绪。

## 4. 端口与客户端

宿主机防火墙和云安全组需要放行：

| 用途 | 协议 | 端口 |
| --- | --- | --- |
| 账号注册/登录与票据签发 | TCP | `7443` |
| 客户端资源更新 | TCP | `7080` |
| 频道目录及全部游戏/军团/团本频道 | TCP | `28001-28510` |
| 组队发现 | UDP | `11001-11002` |
| 组队 UDP 中继 | UDP | `11100-11483` |
| 组队 TCP 中继 | TCP | `11003` |

MySQL `3306` 不对公网放行。首次启动后，从 `show-connection.sh` 输出中复制
`tls/gateway.crt` 的 SHA-256 指纹，填入登录器的“服务器设置”；服务器地址为
`https://<服务器公网IPv4>:7443`。配套客户端更新使用 `publish-client-update.sh`，
输出目录为部署根目录下的 `client-updates/`，该目录挂载给网关只读使用；发布后确认
清单与文件对 UID 1654 可读（例如 `chmod -R a+rX client-updates`）。

## 5. 备份与恢复

备份至少包含：

- `mysql/data/`，或使用 `mysqldump` 导出一份一致的数据库快照；
- `data/game/config/local.json`；
- `.env`、`cloud.env`、`tls/`；
- `image/`、`compose.yaml`、`Dockerfile`、`setup.sh` 与 `show-connection.sh`。

恢复前先 `docker compose down`，再将上述内容原样恢复到同一部署根目录后启动。
更换公网 IP、TLS 证书或 MySQL 实例时，`local.json` 的 `ServerUuid` 和
`DatabaseId` 必须与数据库实际身份匹配；不要用包含旧库身份的文件启动新库。
