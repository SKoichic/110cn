# syntax=docker/dockerfile:1
ARG BASE_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${BASE_IMAGE}

WORKDIR /app

# 构建上下文中只需提供当前分支的 linux-x64 发布产物：
# image/game/Serve100.Host 与 image/gateway/HF100.CloudGateway。
COPY image/game/ /app/game/
COPY image/gateway/ /app/gateway/

# Windows 构建机生成的文件可能不带执行位；镜像中显式修正。
RUN chmod 0755 /app/game/Serve100.Host /app/gateway/HF100.CloudGateway

# 官方 ASP.NET 10 运行时镜像已包含 UID/GID 1654 的 app 用户。
USER 1654:1654
