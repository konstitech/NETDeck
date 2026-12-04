#!/bin/bash
set -euo pipefail

rid=osx-arm64
expected_host_os=Darwin
expected_architecture=arm64
expected_arm_capability=1
dotnet_cli_language=en-US
dotnet_rid_field='RID:'
expected_macho_description='Mach-O 64-bit executable arm64'
sdk_version=10.0.115
solution=dotnet-deck.slnx
foundation_project=tests/konstitech.DotNetDeck.Foundation.Tests/konstitech.DotNetDeck.Foundation.Tests.csproj
foundation_filter='/*/konstitech.DotNetDeck.Foundation.Tests/*/*'
tui_project=src/konstitech.DotNetDeck.Tui/konstitech.DotNetDeck.Tui.csproj
output_dir=artifacts/$rid
binary=$output_dir/dotnet-deck
smoke_argument=--ci-smoke
smoke_exit=2
smoke_diagnostic='NDK001: This initialization build does not accept arguments.'
phase=host
stderr_file=
finish() {
    status=$?
    if [ -n "$stderr_file" ]; then rm -f "$stderr_file"; fi
    if [ "$status" -ne 0 ]; then
        printf 'netdeck_native_aot rid=%s phase=%s status=failed\n' "$rid" "$phase" >&2
    fi
    exit "$status"
}
trap finish EXIT
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 GIT_TERMINAL_PROMPT=0 DOTNET_CLI_UI_LANGUAGE="$dotnet_cli_language"

host_os=$(uname -s)
host_arch=$(uname -m)
native_arm=$(sysctl -n hw.optional.arm64)
[ "$host_os" = "$expected_host_os" ]
[ "$host_arch" = "$expected_architecture" ]
[ "$native_arm" = "$expected_arm_capability" ]
xcode-select -p
xcrun --find clang
xcrun --sdk macosx --show-sdk-path
xcrun --find lipo
command -v file
selected_sdk=$(dotnet --version)
[ "$selected_sdk" = "$sdk_version" ]
dotnet_info=$(dotnet --info)
printf '%s\n' "$dotnet_info" | awk -v field="$dotnet_rid_field" -v rid="$rid" '$1 == field && $2 == rid && NF == 2 { found=1 } END { exit !found }'

phase=checkout
inside_worktree=$(git rev-parse --is-inside-work-tree)
[ "$inside_worktree" = true ]
git rev-parse --verify HEAD
phase=restore
dotnet restore "$solution"
phase=foundation
dotnet run --project "$foundation_project" -c Release --no-restore -- --treenode-filter "$foundation_filter"
phase=publish
[ ! -e "$output_dir" ]
[ ! -L "$output_dir" ]
dotnet publish "$tui_project" -c Release -r "$rid" -o "$output_dir"
phase=verify
[ -f "$binary" ]
[ -x "$binary" ]
architectures=$(xcrun lipo -archs "$binary")
architectures=$(printf '%s' "$architectures" | awk '{$1=$1; print}')
[ "$architectures" = "$expected_architecture" ]
file_info=$(file -b "$binary")
case "$file_info" in
    "$expected_macho_description"|"$expected_macho_description "*) ;;
    *) exit 1 ;;
esac
phase=smoke
stderr_file=$(mktemp)
if (unset DOTNETDECK_OTLP_LOGS_ENDPOINT; "$binary" "$smoke_argument" </dev/null >/dev/null 2>"$stderr_file"); then
    smoke_status=0
else
    smoke_status=$?
fi
[ "$smoke_status" -eq "$smoke_exit" ]
awk -v diagnostic="$smoke_diagnostic" 'index($0, diagnostic) { found=1 } END { exit !found }' "$stderr_file"
printf 'netdeck_native_aot rid=%s phase=smoke status=passed\n' "$rid"
