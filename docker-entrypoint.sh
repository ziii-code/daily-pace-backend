#!/bin/sh
set -eu

# Railway mounts volumes as root. Prepare only the fixed upload directory, then drop privileges.
if [ "$(id -u)" -eq 0 ]; then
    if [ "${1:-}" != "--migrate" ] && [ "${FileStorage__Provider:-Local}" = "Local" ] && [ "${FileStorage__RootPath:-}" = "/data/uploads" ]; then
        if [ -L /data ] || [ -L /data/uploads ]; then
            echo "The upload volume must not use symbolic links." >&2
            exit 1
        fi
        install -d -m 0700 -o app -g app /data/uploads
    fi
    exec gosu app dotnet /app/Pace.Api.dll "$@"
fi

exec dotnet /app/Pace.Api.dll "$@"
