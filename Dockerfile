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
COPY devices/frasmark-m5 devices/frasmark-m5
COPY devices/grumholt-300 devices/grumholt-300
COPY devices/ostrimek-t6 devices/ostrimek-t6
COPY devices/trolvanti-v1 devices/trolvanti-v1
COPY launcher launcher
COPY world world

FROM python-build AS ostrimek-t6-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-ostrimek-t6

FROM python-build AS grumholt-300-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-grumholt-300

FROM python-build AS frasmark-m5-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-frasmark-m5

FROM python-build AS launcher-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-launcher

FROM python-build AS trolvanti-v1-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-trolvanti-v1

FROM python-build AS world-build
RUN --mount=type=cache,target=/root/.cache/uv \
  UV_PROJECT_ENVIRONMENT=/opt/estafet uv sync --locked --no-dev --no-editable --package estafet-world

FROM python-base AS ostrimek-t6
COPY --from=ostrimek-t6-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_ostrimek_t6"]

FROM python-base AS grumholt-300
COPY --from=grumholt-300-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_grumholt_300"]

FROM python-base AS frasmark-m5
COPY --from=frasmark-m5-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_frasmark_m5"]

FROM python-base AS launcher
COPY --from=launcher-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_launcher"]

FROM python-base AS trolvanti-v1
COPY --from=trolvanti-v1-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_trolvanti_v1"]

# The world without 3D needs only Python.
FROM python-base AS world-fast
COPY --from=world-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_world"]

# The image has Gazebo Jetty and its Python libraries, on the same Ubuntu version as the build.
FROM osrf/ros:lyrical-desktop-full@sha256:f3068698c0951fca2c15a895a7f2471d9bc590eeb83d510056cf6805a05fd350 AS gazebo

# The plugin has its build here, so that it always gets the version of Gazebo that loads it.
FROM gazebo AS part-locks-build
RUN apt-get update \
  && apt-get install --yes --no-install-recommends ninja-build \
  && rm -rf /var/lib/apt/lists/*
WORKDIR /source
COPY VERSION CMakeLists.txt CMakePresets.json ./
COPY cmake cmake
COPY api/part-locks api/part-locks
COPY world/part-locks world/part-locks
RUN . /opt/ros/lyrical/setup.sh \
  && cmake --preset release -DBUILD_TESTING=OFF -DCMAKE_INSTALL_PREFIX=/opt/estafet-gazebo-plugins \
  && cmake --build --preset release --target world/part-locks/install

FROM gazebo AS world
COPY --from=world-build /opt/estafet /opt/estafet
COPY --from=part-locks-build /opt/estafet-gazebo-plugins/lib /opt/estafet-gazebo-plugins
COPY world/entrypoint.sh /usr/local/bin/estafet-world
# How the devices look. The launcher writes these paths into the 3D world.
COPY models /opt/estafet-models
# Gazebo writes its log files into the home folder, and it must not send data to other computers.
ENV HOME=/tmp GZ_IP=127.0.0.1 GZ_PARTITION=estafet PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1
ENV GZ_SIM_SYSTEM_PLUGIN_PATH=/opt/estafet-gazebo-plugins
ENTRYPOINT ["/usr/local/bin/estafet-world"]

# C++ --------------------------------------------------------------------------------------------

# The compiler, ROS 2 and the libraries.
FROM ros:lyrical-ros-base@sha256:2c189bf7c3778598c7e3146caaad8a5bef6c68a35994656ba1374248e8bab65f AS cpp-tools
RUN apt-get update \
  && apt-get install --yes --no-install-recommends \
    ccache libasio-dev libgrpc++-dev libprotobuf-dev ninja-build nlohmann-json3-dev protobuf-compiler-grpc \
  && rm -rf /var/lib/apt/lists/*
COPY --from=uv /uv /usr/local/bin/uv

# Only the checks need all C++ code together, and Gazebo is large.
FROM cpp-tools AS cpp-checks
RUN apt-get update \
  && apt-get install --yes --no-install-recommends ros-lyrical-gz-sim-vendor \
  && rm -rf /var/lib/apt/lists/*

# The libraries of the ROS 2 action. Each program with this action needs them.
FROM cpp-tools AS arm-interfaces
WORKDIR /source
COPY scripts/build-arm-interfaces.sh scripts/build-arm-interfaces.sh
COPY api/arm-ros2 api/arm-ros2
RUN . /opt/ros/lyrical/setup.sh \
  && scripts/build-arm-interfaces.sh /opt/estafet-interfaces

FROM arm-interfaces AS brontavel-b6-build
COPY VERSION CMakeLists.txt CMakePresets.json ./
COPY cmake cmake
COPY api api
COPY common/cpp common/cpp
COPY devices/brontavel-b6 devices/brontavel-b6
RUN . /opt/ros/lyrical/setup.sh \
  && cmake --preset release -DBUILD_TESTING=OFF \
    -DCMAKE_PREFIX_PATH=/opt/estafet-interfaces -DCMAKE_INSTALL_PREFIX=/opt/estafet \
  && cmake --build --preset release --target devices/brontavel-b6/install

FROM ros:lyrical-ros-core@sha256:db1376a2739e7a7b40434c38e57398842c10f7a4d88b3098ea5ac879d592b436 AS ros-base
COPY --from=arm-interfaces /opt/estafet-interfaces/lib /opt/estafet-interfaces/lib
# The file /ros_entrypoint.sh of the image adds the other folders of ROS 2.
ENV LD_LIBRARY_PATH=/opt/estafet-interfaces/lib ROS_LOG_DIR=/tmp

FROM ros-base AS brontavel-b6
RUN apt-get update \
  && apt-get install --yes --no-install-recommends libgrpc++1.51t64 \
  && rm -rf /var/lib/apt/lists/*
COPY --from=brontavel-b6-build /opt/estafet /opt/estafet
ENTRYPOINT ["/ros_entrypoint.sh", "/opt/estafet/bin/estafet_brontavel_b6"]

FROM cpp-tools AS spulvana-w2-build
WORKDIR /source
COPY VERSION CMakeLists.txt CMakePresets.json ./
COPY cmake cmake
COPY api api
COPY common/cpp common/cpp
COPY devices/spulvana-w2 devices/spulvana-w2
RUN cmake --preset release -DBUILD_TESTING=OFF -DCMAKE_INSTALL_PREFIX=/opt/estafet \
  && cmake --build --preset release --target devices/spulvana-w2/install

# The wash has no ROS 2, so it needs only the same Ubuntu version as the build.
FROM ubuntu:26.04@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd AS spulvana-w2
RUN apt-get update \
  && apt-get install --yes --no-install-recommends libgrpc++1.51t64 \
  && rm -rf /var/lib/apt/lists/*
COPY --from=spulvana-w2-build /opt/estafet /opt/estafet
ENTRYPOINT ["/opt/estafet/bin/estafet_spulvana_w2"]

# TypeScript -------------------------------------------------------------------------------------

FROM node:24-slim@sha256:57701ab7c5e907b8a28c043c4ae5dad66156fc2016bc05602f07d688cf2c0202 AS node-build
ENV COREPACK_ENABLE_DOWNLOAD_PROMPT=0
RUN corepack enable
WORKDIR /source
COPY VERSION package.json pnpm-lock.yaml pnpm-workspace.yaml tsconfig.base.json ./
COPY api api
COPY common/typescript common/typescript
COPY devices/okulavo-s2 devices/okulavo-s2
COPY devices/stavrack-h20 devices/stavrack-h20
COPY devices/trolvanti-fleet devices/trolvanti-fleet
COPY web web
RUN --mount=type=cache,target=/root/.local/share/pnpm/store pnpm install --frozen-lockfile

FROM node-build AS trolvanti-fleet-build
RUN --mount=type=cache,target=/root/.local/share/pnpm/store \
  pnpm --filter @estafet/trolvanti-fleet... run build \
  && pnpm --filter @estafet/trolvanti-fleet deploy --legacy --prod /opt/estafet

FROM node:24-slim@sha256:57701ab7c5e907b8a28c043c4ae5dad66156fc2016bc05602f07d688cf2c0202 AS trolvanti-fleet
ENV NODE_ENV=production
COPY --from=trolvanti-fleet-build /opt/estafet /opt/estafet
ENTRYPOINT ["node", "/opt/estafet/dist/main.js"]

# The messages between the fleet manager and the vehicles go through this program.
FROM eclipse-mosquitto:2.1.4-alpine@sha256:fa12172a051310efe5bcb7a6a11b77bd5faacb82cbacd7742aa758bf024fd8e4 AS vehicle-broker
COPY devices/trolvanti-fleet/broker/mosquitto.conf /mosquitto/config/mosquitto.conf

FROM node-build AS okulavo-s2-build
RUN --mount=type=cache,target=/root/.local/share/pnpm/store \
  pnpm --filter @estafet/okulavo-s2... run build \
  && pnpm --filter @estafet/okulavo-s2 deploy --legacy --prod /opt/estafet

FROM node:24-slim@sha256:57701ab7c5e907b8a28c043c4ae5dad66156fc2016bc05602f07d688cf2c0202 AS okulavo-s2
ENV NODE_ENV=production
COPY --from=okulavo-s2-build /opt/estafet /opt/estafet
ENTRYPOINT ["node", "/opt/estafet/dist/main.js"]

FROM node-build AS stavrack-h20-build
RUN --mount=type=cache,target=/root/.local/share/pnpm/store \
  pnpm --filter @estafet/stavrack-h20... run build \
  && pnpm --filter @estafet/stavrack-h20 deploy --legacy --prod /opt/estafet

FROM node:24-slim@sha256:57701ab7c5e907b8a28c043c4ae5dad66156fc2016bc05602f07d688cf2c0202 AS stavrack-h20
ENV NODE_ENV=production
COPY --from=stavrack-h20-build /opt/estafet /opt/estafet
ENTRYPOINT ["node", "/opt/estafet/dist/main.js"]

FROM node-build AS web-build
RUN pnpm --filter @estafet/web run build

# The factory editor is a part of the launcher, because both check a factory in the same way.
FROM launcher AS factory-editor
COPY --from=web-build /source/web/editor/dist /opt/estafet/page
ENTRYPOINT ["/opt/estafet/bin/python", "-m", "estafet_launcher.editor", "--root", "/estafet", "--page", "/opt/estafet/page"]

# The only program with a port on the computer of the user. The start script of the image changes its
# files, and this is not possible in a read-only container.
FROM nginx:1.30.6-alpine-slim@sha256:e2355aa95529a7999dad94ddcb45a8768abf6fb0b204c93b1a3ffce477d7b893 AS web-proxy
COPY web/proxy/nginx.conf /etc/nginx/nginx.conf
STOPSIGNAL SIGTERM
ENTRYPOINT ["nginx", "-g", "daemon off;"]

# C# ---------------------------------------------------------------------------------------------

FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute@sha256:2f692499d06717e99ff5015fa81fb7b62850abcff58bb3934f453d1c3c300995 AS scheduler-build
ENV DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
WORKDIR /source
COPY VERSION global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY api api
COPY scheduler/src scheduler/src
# The solver of the planner has large libraries for each operating system, and the image needs only Linux.
RUN --mount=type=cache,target=/root/.nuget/packages \
  dotnet publish scheduler/src/Estafet.Scheduler --configuration Release --output /opt/estafet \
  -p:RestoreLockedMode=true && \
  find /opt/estafet/runtimes -mindepth 1 -maxdepth 1 ! -name 'linux-*' -exec rm -r {} +

FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute@sha256:71f8a18b46c3ef17d1b9b5eb1dcaa99a81c67e3f3c9a450e617d7e2781127a27 AS dotnet

# The plugin for ROS 2 needs its libraries. scripts/check-csharp.sh also uses this image.
FROM ros-base AS scheduler-base
COPY --from=dotnet /usr/share/dotnet /usr/share/dotnet
# The programs use no language of a country, so the large library for languages is not necessary. The
# web page has the port that the image of .NET also uses.
ENV PATH="/usr/share/dotnet:$PATH" DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 ASPNETCORE_HTTP_PORTS=8080

# The scheduler also gives the web page to the browser.
FROM scheduler-base AS scheduler
COPY --from=scheduler-build /opt/estafet /opt/estafet
COPY --from=web-build /source/web/dist /opt/estafet/wwwroot
WORKDIR /opt/estafet
ENTRYPOINT ["/ros_entrypoint.sh", "dotnet", "Estafet.Scheduler.dll"]
