#!/usr/bin/env bash
set -uo pipefail
export LC_ALL=C
umask 077

readonly upstream=https://github.com/konstitech/NETDeck.git
readonly expected_repo=konstitech/NETDeck
readonly rid=linux-x64
readonly history_timeout=120 snapshot_timeout=300 network_timeout=60 smoke_timeout=15 kill_grace=1
readonly timeout_exit=124 killed_exit=137
readonly solution=dotnet-deck.slnx
readonly foundation=tests/konstitech.DotNetDeck.Foundation.Tests/konstitech.DotNetDeck.Foundation.Tests.csproj
readonly app=src/konstitech.DotNetDeck.Tui/konstitech.DotNetDeck.Tui.csproj
readonly assets=src/konstitech.DotNetDeck.Tui/obj/project.assets.json
readonly artifact_tool=.github/scripts/linux-artifact.sh
readonly smoke_message='NDK001: This initialization build does not accept arguments.'
phase=identity reason=invalid scratch= stage= workspace= objects= event= pipeline= sha= version= child=

fail() { phase=$1 reason=$2; exit "${3:-1}"; }
cleanup() {
  local status=$?
  trap - EXIT
  [[ -z $stage ]] || rm -rf -- "$stage"
  [[ -z $scratch ]] || rm -rf -- "$scratch"
  if (( status == 0 )); then
    printf 'netdeck_linux_checks result=ok phase=complete reason=none\n' >&2
  else
    printf 'netdeck_linux_checks result=failed phase=%s reason=%s\n' "$phase" "$reason" >&2
  fi
  exit "$status"
}
trap cleanup EXIT
cancel() {
  trap '' INT TERM
  if [[ -n $child ]]; then
    kill -TERM -- "-$child" 2>/dev/null || kill -TERM "$child" 2>/dev/null || :
    sleep "$kill_grace"
    kill -KILL -- "-$child" 2>/dev/null || :
    wait "$child" 2>/dev/null || :
    child=
  fi
  reason=canceled
  exit 1
}
trap cancel INT TERM

supervise() {
  setsid "$@" &
  child=$!
  local rc=0
  wait "$child" || rc=$?
  if kill -0 -- "-$child" 2>/dev/null; then
    kill -TERM -- "-$child" 2>/dev/null || :
    sleep "$kill_grace"
    kill -KILL -- "-$child" 2>/dev/null || :
  fi
  child=
  return "$rc"
}

# Bound diagnostics while treating even one stderr byte as a Git failure.
git_local() {
  local fd reader rc=0 err="$scratch/git.err"
  : > "$err" || return 1
  exec {fd}> >(head -c 1 > "$err")
  reader=$!
  env -i PATH="$PATH" HOME="$scratch/home" LC_ALL=C GIT_CONFIG_NOSYSTEM=1 \
    GIT_CONFIG_GLOBAL=/dev/null GIT_TERMINAL_PROMPT=0 GIT_NO_REPLACE_OBJECTS=1 \
    GIT_NO_LAZY_FETCH=1 GIT_ALLOW_PROTOCOL= git "$@" 2>&"$fd" || rc=$?
  exec {fd}>&-
  wait "$reader" || rc=1
  [[ ! -s $err ]] || return 1
  return "$rc"
}
verify_head() {
  local actual status
  actual=$(git_local rev-parse --verify 'HEAD^{commit}' 2>/dev/null) || fail history invalid
  [[ $actual =~ ^[0-9a-f]{40}$ ]] || fail history invalid
  [[ $actual == "$1" ]] || fail identity invalid 2
  status=$(git_local status --porcelain=v1 --untracked-files=no 2>/dev/null) || fail history invalid
  [[ -z $status ]] || fail history invalid
}
guarded_head() {
  local rc=0
  supervise timeout -k "$kill_grace" "$history_timeout" bash -c '
    trap '\''status=$?; printf "%s\n%s\n" "$phase" "$reason" > "$scratch/head.result"; exit "$status"'\'' EXIT
    verify_head "$1"
  ' _ "$1" || rc=$?
  (( rc != timeout_exit && rc != killed_exit )) || fail history timeout
  if (( rc != 0 )); then
    if [[ -f $scratch/head.result ]]; then
      { IFS= read -r phase; IFS= read -r reason; } < "$scratch/head.result"
    fi
    exit "$rc"
  fi
}
verify_checkout() {
  local root format shallow config gitdir
  root=$(git_local rev-parse --show-toplevel 2>/dev/null) || fail history invalid
  [[ $(cd -- "$root" && pwd -P) == "$workspace" ]] || fail history invalid
  verify_head "$1"
  format=$(git_local rev-parse --show-object-format 2>/dev/null) || fail history invalid
  shallow=$(git_local rev-parse --is-shallow-repository 2>/dev/null) || fail history invalid
  [[ $format == sha1 && $shallow == false ]] || fail history invalid
  gitdir=$(git_local rev-parse --absolute-git-dir 2>/dev/null) || fail history invalid
  [[ ! -s $gitdir/info/grafts ]] || fail history invalid
  objects=$(git_local rev-parse --git-path objects 2>/dev/null) || fail history invalid
  objects=$(cd -- "$objects" && pwd -P) || fail history invalid
  [[ ! -e $objects/info/alternates ]] || fail history invalid
  compgen -G "$objects/pack/*.promisor" >/dev/null && fail history invalid
  config=$(git_local config --local --includes --get-regexp '^(extensions\.partialclone|remote\..*\.promisor|remote\..*\.partialclonefilter)$' 2>/dev/null)
  local rc=$?
  [[ $rc == 1 && -z $config && ! -s $scratch/git.err ]] || fail history invalid
  git_local rev-list --objects --missing=error "$1" -- >/dev/null || fail history invalid
}
normalize_tags() {
  local input=$1 output=$2 oid ref extra line previous=
  [[ ! -s $input || $(tail -c 1 -- "$input" | od -An -tu1 | tr -d '[:space:]') == 10 ]] || return 1
  LC_ALL=C tr -d '\000' < "$input" > "$scratch/no-nul" || return 1
  cmp -s "$input" "$scratch/no-nul" || return 1
  : > "$output" || return 1
  while IFS= read -r line; do
    [[ $line == *$'\t'* ]] || return 1
    oid=${line%%$'\t'*}; ref=${line#*$'\t'}
    [[ $oid =~ ^[0-9a-f]{40}$ && $oid != 0000000000000000000000000000000000000000 && $ref == refs/tags/* && $ref != *$'\t'* ]] || return 1
    git_local check-ref-format "$ref" >/dev/null 2>&1 || return 1
    printf '%s\t%s\n' "$ref" "$oid" >> "$output" || return 1
  done < "$input"
  sort -o "$output" "$output" || return 1
  while IFS=$'\t' read -r ref oid extra; do
    [[ $ref != "${previous:-}" ]] || return 1
    previous=$ref
  done < "$output"
}
network_command() {
  local output=$1 fd reader rc=0; shift
  : > "$scratch/network.err" || fail snapshot snapshot_transport
  exec {fd}> >(head -c 1 > "$scratch/network.err")
  reader=$!
  timeout --foreground -k "$kill_grace" "$network_timeout" env -i PATH="$PATH" HOME="$scratch/home" LC_ALL=C \
    GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null GIT_TERMINAL_PROMPT=0 \
    GIT_NO_REPLACE_OBJECTS=1 GIT_NO_LAZY_FETCH=1 GIT_ALLOW_PROTOCOL=https \
    git -c credential.helper= -c http.sslVerify=true -c http.followRedirects=false "$@" \
    > "$output" 2>&"$fd" || rc=$?
  exec {fd}>&-
  wait "$reader" || rc=1
  (( rc != timeout_exit && rc != killed_exit )) || fail snapshot timeout
  (( rc == 0 )) && [[ ! -s $scratch/network.err ]] || fail snapshot snapshot_transport
}
snapshot_tags() {
  local dir=$1
  mkdir -p "$dir" || fail snapshot snapshot_transport
  (cd "$dir" && git_local init --quiet --template= --object-format=sha1 && \
    printf '%s\n' "$objects" > .git/objects/info/alternates && git_local update-ref --no-deref HEAD "$2") 2>"$scratch/init.err" || fail snapshot snapshot_transport
  [[ ! -s $scratch/init.err ]] || fail snapshot snapshot_transport
  cd "$dir" || fail snapshot snapshot_transport
  network_command "$scratch/before" ls-remote --refs --tags "$upstream"
  normalize_tags "$scratch/before" "$scratch/before.sorted" || fail snapshot snapshot_protocol
  if [[ -s $scratch/before ]]; then
    network_command "$scratch/fetch" fetch --quiet --atomic --no-tags --no-recurse-submodules --no-write-fetch-head --no-auto-maintenance "$upstream" '+refs/tags/*:refs/tags/*'
  fi
  network_command "$scratch/after" ls-remote --refs --tags "$upstream"
  git_local for-each-ref '--format=%(objectname)%09%(refname)' refs/tags/ > "$scratch/local" 2> "$scratch/local.err" || fail snapshot snapshot_transport
  [[ ! -s $scratch/local.err ]] || fail snapshot snapshot_transport
  normalize_tags "$scratch/after" "$scratch/after.sorted" || fail snapshot snapshot_protocol
  normalize_tags "$scratch/local" "$scratch/local.sorted" || fail snapshot snapshot_protocol
  cmp -s "$scratch/before.sorted" "$scratch/after.sorted" && cmp -s "$scratch/before.sorted" "$scratch/local.sorted" || fail snapshot snapshot_mismatch
  cd "$workspace" || fail snapshot snapshot_transport
}
resolve_version() {
  local result=$scratch/version component rc=0
  cd "$1" || fail version invalid
  supervise env -i PATH="$PATH" HOME="$scratch/home" TMPDIR="$scratch" LC_ALL=C \
    CI_PIPELINE_EVENT="$event" CI_COMMIT_BRANCH="$CI_COMMIT_BRANCH" CI_COMMIT_REF="$CI_COMMIT_REF" CI_COMMIT_SHA="$sha" \
    bash "$workspace/ci/woodpecker/version.sh" > "$result" 2> "$scratch/resolver.err" || rc=$?
  cd "$workspace" || fail version invalid
  if (( rc != 0 )); then
    if cmp -s "$scratch/resolver.err" <(printf 'netdeck_version result=failed reason=timeout\n'); then fail version timeout; fi
    if cmp -s "$scratch/resolver.err" <(printf 'netdeck_version result=failed reason=canceled\n'); then fail version canceled; fi
    fail version invalid
  fi
  [[ $(wc -l < "$result") == 1 && $(tail -c 1 "$result" | od -An -tu1 | tr -d '[:space:]') == 10 ]] || fail version invalid
  IFS= read -r version < "$result" || fail version invalid
  local decimal='(0|[1-9][0-9]*)'
  if [[ $event == push ]]; then
    [[ $version =~ ^${decimal}\.${decimal}\.${decimal}$ ]] || fail version invalid
  else
    [[ $version =~ ^${decimal}\.${decimal}\.${decimal}-${decimal}$ ]] || fail version invalid
  fi
  for component in "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}" "${BASH_REMATCH[3]}"; do
    (( ${#component} <= 5 && 10#$component <= 65534 )) || fail version invalid
  done
}
run_checks() {
  local v=$1 dir=$2 rc header type_machine
  local -a props=("-p:Version=$v" "-p:InformationalVersion=$v" '-p:IncludeSourceRevisionInInformationalVersion=false')
  phase=go_tests; reason=failed
  supervise env GOTOOLCHAIN=local GOPROXY=off GOSUMDB=off go test -timeout=60s ./tests/devops/... || exit 1
  phase=restore; supervise dotnet restore "$solution" "${props[@]}" || exit 1
  phase=build; supervise dotnet build "$solution" -c Release --no-restore "${props[@]}" || exit 1
  phase=foundation_tests
  supervise dotnet run --project "$foundation" -c Release --no-restore "--property:Version=$v" "--property:InformationalVersion=$v" --property:IncludeSourceRevisionInInformationalVersion=false -- --treenode-filter '/*/konstitech.DotNetDeck.Foundation.Tests/*/*' || exit 1
  phase=publish; supervise dotnet publish "$app" -c Release -r "$rid" -o "$dir/publish" "${props[@]}" || exit 1
  phase=artifact; reason=invalid
  supervise bash "$artifact_tool" stage-onigwrap-notice "$dir/publish" "$assets" || exit 1
  supervise bash "$artifact_tool" verify-elf "$dir/publish" || exit 1
  supervise file -- "$dir/publish/dotnet-deck" || exit 1
  [[ -f $dir/publish/libonigwrap.so && ! -L $dir/publish/libonigwrap.so && -s $dir/publish/libonigwrap.so && -f $dir/publish/onigwrap.NOTICES.txt && ! -L $dir/publish/onigwrap.NOTICES.txt && -s $dir/publish/onigwrap.NOTICES.txt ]] || exit 1
  header=$(od -An -tx1 -N6 "$dir/publish/libonigwrap.so" | tr -d '[:space:]')
  type_machine=$(od -An -tx1 -j16 -N4 "$dir/publish/libonigwrap.so" | tr -d '[:space:]')
  [[ $header == 7f454c460201 && $type_machine == 03003e00 ]] || exit 1
  supervise timeout -k "$kill_grace" "$smoke_timeout" "$dir/publish/dotnet-deck" --ci-smoke-invalid </dev/null >"$scratch/smoke.out" 2>"$scratch/smoke.err"; rc=$?
  (( rc == 2 )) && [[ ! -s $scratch/smoke.out ]] && printf '%s\n' "$smoke_message" | cmp -s - "$scratch/smoke.err" || exit 1
  phase=handoff; reason=failed
  supervise sha256sum "$dir/publish/dotnet-deck" "$dir/publish/libonigwrap.so" "$dir/publish/onigwrap.NOTICES.txt" > "$scratch/hashes" || exit 1
}
commit_handoff() {
  local dir=$1 v=$2 commit=$3 binary library notice
  phase=handoff; reason=failed
  [[ ! -e artifacts/$rid && ! -L artifacts/$rid ]] || exit 1
  if [[ $event == push ]]; then
    read -r binary _ < "$scratch/hashes"
    library=$(sed -n '2s/ .*//p' "$scratch/hashes")
    notice=$(sed -n '3s/ .*//p' "$scratch/hashes")
    (set -o noclobber; printf 'schema=1\npipeline=%s\ncommit=%s\nversion=%s\nrid=%s\ndotnet-deck.sha256=%s\nlibonigwrap.so.sha256=%s\nonigwrap.NOTICES.txt.sha256=%s\n' "$pipeline" "$commit" "$v" "$rid" "$binary" "$library" "$notice" > "$dir/publish/verified-release.txt") 2>/dev/null || exit 1
  fi
  mv -T --no-clobber -- "$dir/publish" "artifacts/$rid" || exit 1
  [[ ! -e $dir/publish && ! -L $dir/publish ]] || exit 1
}
main() {
  [[ $# == 0 && ${CI_REPO:-} == "$expected_repo" && ${CI_PIPELINE_NUMBER:-} =~ ^[1-9][0-9]*$ && ${CI_COMMIT_SHA:-} =~ ^[0-9a-f]{40}$ && ${CI_COMMIT_SHA:-} != 0000000000000000000000000000000000000000 ]] || fail identity invalid 2
  event=${CI_PIPELINE_EVENT:-}; pipeline=$CI_PIPELINE_NUMBER; sha=$CI_COMMIT_SHA
  case $event in
    push) [[ ${CI_COMMIT_BRANCH:-} == main && ${CI_COMMIT_REF:-} == refs/heads/main ]] || fail identity invalid 2 ;;
    pull_request) [[ -n ${CI_COMMIT_BRANCH:-} && ${CI_COMMIT_REF:-} =~ ^refs/pull/[1-9][0-9]*/head$ ]] || fail identity invalid 2 ;;
    *) fail identity invalid 2 ;;
  esac
  workspace=$(pwd -P) || fail history invalid
  scratch=$(mktemp -d) || fail history invalid
  mkdir "$scratch/home" || fail history invalid
  phase=history
  export scratch workspace phase reason
  export -f git_local verify_head verify_checkout fail
  local rc=0
  supervise timeout -k "$kill_grace" "$history_timeout" bash -c '
    trap '\''status=$?; printf "%s\n%s\n%s\n" "$phase" "$reason" "$objects" > "$scratch/history.result"; exit "$status"'\'' EXIT
    if [[ $CI_PIPELINE_EVENT == pull_request ]]; then
      git_local check-ref-format "refs/heads/$CI_COMMIT_BRANCH" >/dev/null || fail identity invalid 2
    fi
    verify_checkout "$1"
  ' _ "$sha" || rc=$?
  if (( rc == timeout_exit || rc == killed_exit )); then fail history timeout; fi
  if (( rc != 0 )); then
    if [[ -f $scratch/history.result ]]; then
      { IFS= read -r phase; IFS= read -r reason; } < "$scratch/history.result"
    fi
    exit "$rc"
  fi
  { IFS= read -r _; IFS= read -r _; IFS= read -r objects; } < "$scratch/history.result" || fail history invalid
  phase=snapshot
  export objects upstream network_timeout kill_grace timeout_exit killed_exit
  export -f normalize_tags network_command snapshot_tags
  rc=0
  supervise timeout -k "$kill_grace" "$snapshot_timeout" bash -c '
    trap '\''status=$?; printf "%s\n%s\n" "$phase" "$reason" > "$scratch/snapshot.result"; exit "$status"'\'' EXIT
    snapshot_tags "$1" "$2"
  ' _ "$scratch/repo" "$sha" || rc=$?
  if (( rc == timeout_exit || rc == killed_exit )); then fail snapshot timeout; fi
  if (( rc != 0 )); then
    if [[ -f $scratch/snapshot.result ]]; then
      { IFS= read -r phase; IFS= read -r reason; } < "$scratch/snapshot.result"
    fi
    exit "$rc"
  fi
  phase=version; resolve_version "$scratch/repo"
  guarded_head "$sha"
  [[ ! -L artifacts ]] || fail handoff failed
  mkdir -p artifacts || fail handoff failed
  [[ -d artifacts && ! -L artifacts && ! -e artifacts/$rid && ! -L artifacts/$rid ]] || fail handoff failed
  stage=$(mktemp -d "${workspace}/artifacts/.linux-checks.XXXXXXXX") || fail handoff failed
  run_checks "$version" "$stage"
  guarded_head "$sha"
  commit_handoff "$stage" "$version" "$sha"
}
main "$@"
