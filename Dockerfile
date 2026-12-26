# syntax=docker/dockerfile:1
# The images of all programs. start.sh builds each target.

FROM ghcr.io/astral-sh/uv:0.13.8@sha256:5cc1805e2426484abca4ad46ea783bab281fdb225fd82d8ce6d66a81254bac85 AS uv

# Python -----------------------------------------------------------------------------------------

FROM ubuntu:26.04@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd AS python-base
RUN apt-get update \
  && apt-get install --yes --no-install-recommends python3 \
  && rm -rf /var/lib/apt/lists/*
ENV PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1

FROM python-base AS python-build
COPY --from=uv /uv /usr/local/bin/uv
ENV UV_PYTHON=/usr/bin/python3 UV_PYTHON_DOWNLOADS=never UV_LINK_MODE=copy UV_COMPILE_BYTECODE=1
WORKDIR /source
COPY VERSION pyproject.toml uv.lock ./
COPY api api
COPY common/python common/python
COPY common/python-api common/python-api
COPY arm-grpc arm-grpc
COPY launcher launcher
COPY world world

FROM python-build AS arm-grpc-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-arm-grpc

FROM python-build AS launcher-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-launcher

FROM python-build AS world-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-world

FROM python-base AS arm-grpc
COPY --from=arm-grpc-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_arm_grpc"]

FROM python-base AS launcher
COPY --from=launcher-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_launcher"]

# The world without 3D needs only Python.
FROM python-base AS world-fast
COPY --from=world-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_world"]

# The image has Gazebo Jetty and its Python libraries, on the same Ubuntu version as the build.
FROM osrf/ros:lyrical-desktop-full@sha256:f3068698c0951fca2c15a895a7f2471d9bc590eeb83d510056cf6805a05fd350 AS world
COPY --from=world-build /opt/estafet /opt/estafet
COPY world/entrypoint.sh /usr/local/bin/estafet-world
# Gazebo writes its log files into the home folder, and it must not send data to other computers.
ENV HOME=/tmp GZ_IP=127.0.0.1 GZ_PARTITION=estafet PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1
ENTRYPOINT ["/usr/local/bin/estafet-world"]

# TypeScript -------------------------------------------------------------------------------------

FROM node:24-slim@sha256:57701ab7c5e907b8a28c043c4ae5dad66156fc2016bc05602f07d688cf2c0202 AS node-build
ENV COREPACK_ENABLE_DOWNLOAD_PROMPT=0
RUN corepack enable
WORKDIR /source
COPY VERSION package.json pnpm-lock.yaml pnpm-workspace.yaml tsconfig.base.json ./
COPY api api
COPY common/typescript common/typescript
COPY inspection inspection
COPY web web
RUN --mount=type=cache,target=/root/.local/share/pnpm/store pnpm install --frozen-lockfile

FROM node-build AS inspection-build
RUN --mount=type=cache,target=/root/.local/share/pnpm/store \
  pnpm --filter @estafet/inspection run build \
  && pnpm --filter @estafet/inspection deploy --legacy --prod /opt/estafet

FROM node:24-slim@sha256:57701ab7c5e907b8a28c043c4ae5dad66156fc2016bc05602f07d688cf2c0202 AS inspection
ENV NODE_ENV=production
COPY --from=inspection-build /opt/estafet /opt/estafet
ENTRYPOINT ["node", "/opt/estafet/dist/main.js"]

FROM node-build AS web-build
RUN pnpm --filter @estafet/web run build

# C# ---------------------------------------------------------------------------------------------

FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute@sha256:2f692499d06717e99ff5015fa81fb7b62850abcff58bb3934f453d1c3c300995 AS scheduler-build
ENV DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
WORKDIR /source
COPY VERSION global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY api api
COPY scheduler/src scheduler/src
RUN --mount=type=cache,target=/root/.nuget/packages \
  dotnet publish scheduler/src/Estafet.Scheduler --configuration Release --output /opt/estafet \
  -p:RestoreLockedMode=true

# The scheduler also gives the web page to the browser.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute@sha256:71f8a18b46c3ef17d1b9b5eb1dcaa99a81c67e3f3c9a450e617d7e2781127a27 AS scheduler
COPY --from=scheduler-build /opt/estafet /opt/estafet
COPY --from=web-build /source/web/dist /opt/estafet/wwwroot
WORKDIR /opt/estafet
ENTRYPOINT ["dotnet", "Estafet.Scheduler.dll"]
