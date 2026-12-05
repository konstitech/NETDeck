#!/usr/bin/env bash

# The caller supplies an authoritative, stable local tag snapshot.
export LC_ALL=C
readonly MAX_COMPONENT=65534 DEADLINE=120s KILL_GRACE=1s
readonly OID_PATTERN='^[0-9a-f]{40}$'
readonly TAG_PATTERN='^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
readonly REF_RECORD_PATTERN=$'^(refs/tags/[^[:space:]]+)\t([0-9a-f]{40})$'
readonly BATCH_HEADER_PATTERN='^([0-9a-f]{40}) commit (0|[1-9][0-9]*)$'
readonly MAX_BATCH_HEADER=66
readonly MAX_SIZE_DIGITS=18 MAX_DIRECTIVE_PREFIX=32
readonly RANK_PATCH=1 RANK_MINOR=2 RANK_MAJOR=3
readonly DIRECTIVE_MAJOR='+semver: major' DIRECTIVE_MINOR='+semver: minor'

fail() { printf 'netdeck_version result=failed reason=%s\n' "$1" >&2; exit "${2:-1}"; }

run_git() {
    local err=$1 status
    shift
    env -i PATH="$PATH" LC_ALL=C GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null \
        GIT_NO_REPLACE_OBJECTS=1 GIT_NO_LAZY_FETCH=1 GIT_ALLOW_PROTOCOL= \
        GIT_OPTIONAL_LOCKS=0 GIT_TERMINAL_PROMPT=0 git "$@" 2>"$err"
    status=$?
    [[ ! -s $err ]] || return 1
    return "$status"
}

validate_records() {
    local file=$1 last
    cmp -s "$file" <(tr -d '\000' < "$file") || fail history
    if [[ -s $file ]]; then
        last=$(tail -c 1 "$file" | od -An -tu1) || fail history
        [[ $last =~ ^[[:space:]]*10[[:space:]]*$ ]] || fail history
    fi
}

check_checkout() {
    local sha=$1 result status graft
    result=$(run_git "$scratch/err" rev-parse --is-inside-work-tree) && [[ $result == true ]] || fail history
    result=$(run_git "$scratch/err" rev-parse --show-prefix) && [[ -z $result ]] || fail history
    result=$(run_git "$scratch/err" rev-parse --is-shallow-repository) && [[ $result == false ]] || fail history
    result=$(run_git "$scratch/err" config --includes --get-all extensions.partialclone); status=$?
    [[ $status == 1 && -z $result && ! -s $scratch/err ]] || fail history
    result=$(run_git "$scratch/err" config --includes --type=bool --get-regexp '^remote\..*\.promisor$'); status=$?
    if [[ $status == 0 ]]; then
        while IFS= read -r line; do [[ $line =~ ^remote\..*\.promisor\ false$ ]] || fail history; done <<< "$result"
    elif [[ $status != 1 || -n $result || -s $scratch/err ]]; then fail history; fi
    graft=$(run_git "$scratch/err" rev-parse --git-path info/grafts) || fail history
    [[ ! -e $graft && ! -L $graft ]] || fail history
    result=$(run_git "$scratch/err" rev-parse --verify 'HEAD^{commit}') || fail history
    [[ $result =~ $OID_PATTERN ]] || fail history
    [[ $result == "$sha" ]] || fail identity 2
    run_git "$scratch/err" rev-list "$sha" -- > "$scratch/ancestry" || fail history
    validate_records "$scratch/ancestry"
    [[ -s $scratch/ancestry ]] || fail history
    while IFS= read -r line; do [[ $line =~ $OID_PATTERN ]] || fail history; done < "$scratch/ancestry"
}

prepare_tag_requests() {
    local ref oid name
    { : > "$dir/requests" && : > "$dir/names"; } 2>/dev/null || fail history
    { exec 4< "$dir/refs"; } 2>/dev/null || fail history
    while IFS= read -r line <&4; do
        [[ $line =~ $REF_RECORD_PATTERN ]] || fail history
        ref=${BASH_REMATCH[1]} oid=${BASH_REMATCH[2]}
        name=${ref#refs/tags/}
        [[ $name =~ $TAG_PATTERN ]] || continue
        { printf '%s^{}\n' "$oid" >> "$dir/requests" && printf '%s\n' "$name" >> "$dir/names"; } 2>/dev/null || fail history
    done
    exec 4<&-
}

prepare_tag_candidates() {
    local name target kind
    { exec 3< "$dir/peels"; } 2>/dev/null || fail history
    { : > "$dir/candidates"; } 2>/dev/null || fail history
    { exec 4< "$dir/names"; } 2>/dev/null || fail history
    while IFS= read -r name <&4; do
        IFS= read -r line <&3 || fail history
        [[ $line =~ ^([0-9a-f]{40})\ (commit|tree|blob)$ ]] || fail history
        target=${BASH_REMATCH[1]} kind=${BASH_REMATCH[2]}
        [[ $kind == commit ]] || continue
        { printf '%s\t%s\n' "$target" "$name" >> "$dir/candidates"; } 2>/dev/null || fail history
    done
    exec 4<&-
    if IFS= read -r line <&3; then fail history; fi
    exec 3<&-
}

component_in_range() {
    local component=$1
    (( ${#component} < ${#MAX_COMPONENT} )) && return 0
    (( ${#component} == ${#MAX_COMPONENT} )) && [[ ! $component > $MAX_COMPONENT ]]
}

candidate_is_greater() {
    (( major != best_major )) && { (( major > best_major )); return; }
    (( minor != best_minor )) && { (( minor > best_minor )); return; }
    (( patch > best_patch ))
}

candidate_is_equal() {
    (( major == best_major && minor == best_minor && patch == best_patch ))
}

consider_candidate() {
    local target=$1 name=$2 major minor patch cmp
    [[ $name =~ $TAG_PATTERN ]] || fail history
    major=${BASH_REMATCH[1]} minor=${BASH_REMATCH[2]} patch=${BASH_REMATCH[3]}
    for cmp in "$major" "$minor" "$patch"; do
        component_in_range "$cmp" || { overflow=1; return; }
    done
    if [[ -z $anchor ]] || candidate_is_greater; then
        best_major=$major best_minor=$minor best_patch=$patch anchor=$target conflict=0
    elif candidate_is_equal && [[ $anchor != "$target" ]]; then
        conflict=1
    fi
}

select_base() {
    local ancestry=$1 dir=$2 target name conflict=0 overflow=0
    base=0.0.0 anchor= best_major=0 best_minor=0 best_patch=0
    run_git "$dir/err" for-each-ref '--format=%(refname)%09%(objectname)' refs/tags/ > "$dir/refs" || fail history
    validate_records "$dir/refs"
    prepare_tag_requests
    run_git "$dir/err" cat-file '--batch-check=%(objectname) %(objecttype)' < "$dir/requests" > "$dir/peels" || fail history
    validate_records "$dir/peels"
    prepare_tag_candidates
    sort "$ancestry" > "$dir/sorted-ancestry" || fail history
    sort "$dir/candidates" > "$dir/sorted-candidates" || fail history
    join -t $'\t' "$dir/sorted-ancestry" "$dir/sorted-candidates" > "$dir/reachable" || fail history
    { exec 4< "$dir/reachable"; } 2>/dev/null || fail history
    while IFS=$'\t' read -r target name <&4; do
        consider_candidate "$target" "$name"
    done
    exec 4<&-
    (( overflow == 0 )) || fail version_range
    (( conflict == 0 )) || fail tag_conflict
    base=$best_major.$best_minor.$best_patch
}

read_batch_header() {
    local expected=$1 header= char oid
    while :; do
        IFS= read -r -n 1 -d '' char || fail history
        [[ -n $char ]] || fail history
        [[ $char == $'\n' ]] && break
        header+=$char
        (( ${#header} <= MAX_BATCH_HEADER )) || fail history
    done
    [[ $header =~ $BATCH_HEADER_PATTERN ]] || fail history
    oid=${BASH_REMATCH[1]} size=${BASH_REMATCH[2]}
    [[ $oid == "$expected" && ${#size} -le MAX_SIZE_DIGITS ]] || fail history
}

record_directive() {
    case $prefix in
        "$DIRECTIVE_MAJOR") rank=$RANK_MAJOR;;
        "$DIRECTIVE_MINOR") (( rank < RANK_MINOR )) && rank=$RANK_MINOR;;
    esac
    return 0
}

finish_message_line() {
    if (( in_message )); then
        [[ $prefix == *$'\r' ]] && prefix=${prefix%$'\r'}
        (( invalid )) || record_directive
    elif [[ -z $prefix && $invalid == 0 ]]; then
        in_message=1
    fi
    prefix= invalid=0
}

scan_commit_body() {
    local remaining=$size in_message=0 char prefix= invalid=0
    while (( remaining > 0 )); do
        IFS= read -r -n 1 -d '' char || fail history
        ((remaining-=1))
        if [[ -z $char ]]; then invalid=1; continue; fi
        if [[ $char == $'\n' ]]; then
            finish_message_line
        elif (( ${#prefix} < MAX_DIRECTIVE_PREFIX )); then
            prefix+=$char
        else
            invalid=1
        fi
    done
    if (( in_message && ! invalid )); then record_directive; fi
}

scan_commit_batch() {
    local ids=$1 size line rank=$RANK_PATCH expected
    while IFS= read -r expected <&3; do
        read_batch_header "$expected"
        scan_commit_body
        IFS= read -r -n 1 -d '' line || fail history
        [[ $line == $'\n' ]] || fail history
    done 3< "$ids" || fail history
    if IFS= read -r -n 1 -d '' line; then fail history; fi
    printf '%s\n' "$rank"
}

bump_version() {
    local base=$1 rank=$2 major minor patch
    IFS=. read -r major minor patch <<< "$base"
    case $rank in
        3) (( major < MAX_COMPONENT )) || fail version_range; ((major+=1)); minor=0; patch=0;;
        2) (( minor < MAX_COMPONENT )) || fail version_range; ((minor+=1)); patch=0;;
        1) (( patch < MAX_COMPONENT )) || fail version_range; ((patch+=1));;
        *) fail history;;
    esac
    printf '%s.%s.%s\n' "$major" "$minor" "$patch"
}

resolve_range() {
    local mode=$1 sha=$2 anchor=$3 rank count
    if [[ -n $anchor ]]; then
        run_git "$scratch/err" rev-list "$sha" "^$anchor" -- > "$scratch/range" || fail history
    else cp "$scratch/ancestry" "$scratch/range" || fail history; fi
    validate_records "$scratch/range"
    while IFS= read -r line; do [[ $line =~ $OID_PATTERN ]] || fail history; done < "$scratch/range"
    if [[ $mode == pr ]]; then
        count=$(wc -l < "$scratch/range") || fail history
        printf '%s-%s\n' "$base" "$count"
    else
        rank=$(set -o pipefail; run_git "$scratch/err" cat-file --batch < "$scratch/range" | scan_commit_batch "$scratch/range" 2>/dev/null) || fail history
        bump_version "$base" "$rank"
    fi
}

resolve_worker() {
    local mode=$1 sha=$2 scratch=$3 base anchor best_major best_minor best_patch line
    check_checkout "$sha"
    select_base "$scratch/ancestry" "$scratch"
    resolve_range "$mode" "$sha" "$anchor"
}

main() {
    local mode sha=${CI_COMMIT_SHA-} scratch status result child canceled=0 script
    (( $# == 0 )) || fail usage 2
    [[ $sha =~ $OID_PATTERN && $sha != 0000000000000000000000000000000000000000 ]] || fail identity 2
    if [[ ${CI_PIPELINE_EVENT-} == push && ${CI_COMMIT_BRANCH-} == main && ${CI_COMMIT_REF-} == refs/heads/main ]]; then mode=main
    elif [[ ${CI_PIPELINE_EVENT-} == pull_request && -n ${CI_COMMIT_BRANCH-} && ${CI_COMMIT_REF-} =~ ^refs/pull/[1-9][0-9]*/head$ ]]; then mode=pr
    else fail identity 2; fi
    umask 077
    scratch=$(mktemp -d) || fail history
    trap 'rm -rf -- "$scratch"' EXIT
    script=$(realpath "${BASH_SOURCE[0]}") || fail history
    trap 'canceled=1; kill -TERM "$child" 2>/dev/null || :' INT TERM
    timeout --signal=TERM --kill-after="$KILL_GRACE" "$DEADLINE" env -i PATH="$PATH" LC_ALL=C bash --noprofile --norc -c 'source "$1"; resolve_worker "$2" "$3" "$4"' _ "$script" "$mode" "$sha" "$scratch" > "$scratch/result" 2> "$scratch/worker-err" &
    child=$!
    wait "$child"; status=$?
    if (( canceled )); then wait "$child" 2>/dev/null || :; fail canceled; fi
    case $status in 124|137) fail timeout;; 0) :;; *)
        if [[ -s $scratch/worker-err ]]; then
            result=$(< "$scratch/worker-err")
            case $result in 'netdeck_version result=failed reason=history'|'netdeck_version result=failed reason=identity'|'netdeck_version result=failed reason=version_range'|'netdeck_version result=failed reason=tag_conflict') printf '%s\n' "$result" >&2; exit "$status";; esac
        fi
        fail history;;
    esac
    result=$(< "$scratch/result")
    [[ $result =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9]+)?$ ]] || fail history
    trap '' PIPE
    { printf '%s\n' "$result"; } 2>/dev/null || fail output
    printf 'netdeck_version result=ok reason=none\n' >&2
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then main "$@"; fi
