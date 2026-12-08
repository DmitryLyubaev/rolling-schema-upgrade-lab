#!/usr/bin/env bash
set -euo pipefail

root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"

docker run --rm --network host \
  --mount type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock \
  --mount "type=bind,source=$root,target=/repo,readonly" \
  --env TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1 \
  --env ASPNETCORE_HTTP_PORTS= \
  --env "LAB_GATE_MIGRATION=${LAB_GATE_MIGRATION:-expand}" \
  mcr.microsoft.com/dotnet/sdk:10.0 sh -ec '
    mkdir -p /work
    cd /work
    tar -cf - --exclude=.git --exclude=bin --exclude=obj -C /repo . | tar -xf -
    dotnet restore tests/Upgrade.Tests.csproj --locked-mode
    dotnet test --project tests/Upgrade.Tests.csproj --configuration Release --no-restore "$@"
  ' sh "$@"
