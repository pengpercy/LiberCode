#!/usr/bin/env bash
# Offline control replay; never used by GitHub Actions or the release workflow.
set -euo pipefail
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
project="$root/tests/LiberCode.ChatUi.Smoke"
if [[ "$(uname -s)" == Linux && -z "${FONTCONFIG_FILE:-}" ]]; then
    if [[ ! -d /usr/share/fonts/truetype/dejavu ]]; then
        echo "Install DejaVu Sans or supply FONTCONFIG_FILE for this Linux test run." >&2
        exit 2
    fi
    # Fontconfig's native library can initialize before managed test code.
    export FONTCONFIG_FILE="$project/fonts.linux.conf"
fi
cd "$root"
dotnet build "$project/LiberCode.ChatUi.Smoke.csproj" -c Release -warnaserror -m:1
exec dotnet "$project/bin/Release/net10.0/LiberCode.ChatUi.Smoke.dll" "$@"
