#!/usr/bin/env bash
set -euo pipefail

: "${Storage__Path:?Set Storage__Path to an absolute persistent local storage directory}"
case "$Storage__Path" in
    /*) ;;
    *) echo 'Storage__Path must be absolute.' >&2; exit 1 ;;
esac
mkdir -p "$Storage__Path"
export Storage__Path
repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
exec dotnet run --project "$repo_root/src/Aiursoft.EmployeeCenter" --no-launch-profile "$@"
