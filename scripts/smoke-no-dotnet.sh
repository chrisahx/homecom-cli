#!/usr/bin/env bash
# runtime-deps contains the OS prerequisites, but no dotnet host/SDK/runtime.
set -euo pipefail
executable=$(cd -- "$(dirname -- "${1:?executable required}")" && pwd)/$(basename -- "$1")
version=${2:?version required}
docker run --rm --network none \
  --mount "type=bind,src=$executable,dst=/bundle/homecom,readonly" \
  --env EXPECTED_VERSION="$version" \
  --entrypoint /bin/bash mcr.microsoft.com/dotnet/runtime-deps:10.0-noble -euc '
    ! command -v dotnet
    export HOME=/tmp/homecom-user XDG_DATA_HOME=/tmp/homecom-user/data
    mkdir -p "$XDG_DATA_HOME"
    cd "$HOME"
    test "$(/bundle/homecom --version)" = "$EXPECTED_VERSION"
    /bundle/homecom --help | grep -q devices
    for command in energy circuits status info resources settings; do
      /bundle/homecom "$command" --help > "$command-help.txt"
      code=0
      /bundle/homecom "$command" --json > "$command-error.json" || code=$?
      test "$code" = 2
    done
    /bundle/homecom resources --device synthetic-offline --json > resources.json
    /bundle/homecom auth status --json > status.json
    grep -q "\"state\":\"signed_out\"" status.json
    unset HOMECOM_ACCESS_TOKEN HOMECOM_ENCRYPTION_KEY
    # Realistic private home with ordinary group-writable descendants.
    chmod 700 "$HOME"
    export XDG_CONFIG_HOME="$HOME/shared/config"
    mkdir -p "$XDG_CONFIG_HOME"
    chmod 775 "$HOME/shared" "$XDG_CONFIG_HOME"
    /bundle/homecom auth login --start --json | grep -q file_key_storage
    /bundle/homecom auth status --json | grep -q "\"keyProvider\":\"file\""
    test "$(find "$XDG_CONFIG_HOME/homecom/keys" -type f -name "*.key" | wc -l)" = 1
    test "$(stat -c %a "$HOME/shared")" = 775
    test "$(stat -c %a "$XDG_CONFIG_HOME")" = 775
    /bundle/homecom auth logout --json | grep -q signed_out
    test "$(find "$XDG_CONFIG_HOME/homecom/keys" -type f -name "*.key" | wc -l)" = 0
    # Without the private enclosing boundary the writable ancestry is exposed.
    chmod 755 "$HOME"
    code=0
    /bundle/homecom auth login --start --json > unsafe.json || code=$?
    test "$code" = 1
    grep -q local_state_error unsafe.json
    grep -q unsafe_key_path unsafe.json
    ! grep -q "$HOME" unsafe.json
    code=0
    /bundle/homecom get /system/info --json > error.json || code=$?
    test "$code" = 2
    grep -q "\"code\":\"invalid_arguments\"" error.json
  '
