#!/usr/bin/env bash
# Run the deploy requests of ops-bot (README.md §4). The unit ops-runner.path starts this script
# (through ops-runner.service) when a file data/requests/*.req exists.
# The bot has no root rights: it only writes the request files. Thus this script examines each request strictly.
# A request is one line: "deploy <service> <VERSION>", "rollback <service> <VERSION|->" or "update <service> <VERSION|latest>".
# "update" downloads the artifact of the GitHub release v<VERSION> into artifacts/ of the service and deploys it.
# The repository is GITHUB_REPO=owner/repo in configs/service.env of the service: only root can change this file.
# The result for the bot: data/results/<id>.log (the output of deploy.sh) and data/results/<id>.done (the exit code).
# Exit code 126: the request is not correct; deploy.sh did not run.
set -uo pipefail

BOT_ROOT=${BOT_ROOT:-/opt/ops-bot}
SERVICES_ROOT=${SERVICES_ROOT:-/opt}
BOT_USER=${BOT_USER:-ops-bot}
MAX_AGE=${MAX_AGE:-900}
TIMEOUT=${TIMEOUT:-30m}
REQUESTS=$BOT_ROOT/data/requests
RESULTS=$BOT_ROOT/data/results
ALLOWED=$BOT_ROOT/configs/services
VERSION_RE='^[0-9]{1,9}(\.[0-9]{1,9}){1,3}$'
SERVICE_RE='^[a-z0-9][a-z0-9-]{0,31}$'
REPO_RE='^[A-Za-z0-9][A-Za-z0-9._-]*/[A-Za-z0-9._-]+$'
# GITHUB_BASE, GITHUB_API and GITHUB_PROTO are for the tests only: the unit ops-runner.service does not set them.
GITHUB_BASE=${GITHUB_BASE:-https://github.com}
GITHUB_API=${GITHUB_API:-https://api.github.com}
GITHUB_PROTO=${GITHUB_PROTO:-=https}
MAX_ARTIFACT=${MAX_ARTIFACT:-300000000}

[[ $EUID -eq 0 ]] || { echo "Запускайте від root." >&2; exit 1; }
mkdir -p "$RESULTS"

# Write the exit code. The .done file comes last: the bot reads the result when .done exists.
finish() {
    local id=$1 code=$2
    echo "$code" > "$RESULTS/.$id.done"
    chown "$BOT_USER": "$RESULTS/$id.log" "$RESULTS/.$id.done"
    mv -f "$RESULTS/.$id.done" "$RESULTS/$id.done"
}

reject() {
    local id=$1
    shift
    printf 'Запит відхилено: %s\n@result rejected %s\n' "$*" "$*" >> "$RESULTS/$id.log"
    finish "$id" 126
}

# The options of curl for GitHub.
github() {
    curl -fsSL --proto "$GITHUB_PROTO" --max-redirs 5 --connect-timeout 20 --max-time 300 --max-filesize "$MAX_ARTIFACT" "$@"
}

# Download the artifact of a GitHub release into artifacts/ of the service. $2 is a version or "latest".
# The output goes to the log of the request: "@version <VERSION>" when the version is known, "@result <code> <detail>" after a failure.
# The files go to a temporary directory first: a broken download leaves nothing in artifacts/.
# The checksum file goes last: the bot shows an artifact only when this file exists.
# A private repository needs the read-only token in the file github-token of the service (600, root). It uses the API of GitHub.
fetch_release() {
    local service=$1 version=$2 root=$3 repo dir file tmp uid gid error name url asset api=0
    dir=$root/artifacts
    repo=$(sed -n 's/^GITHUB_REPO=//p' "$root/configs/service.env" 2>/dev/null | head -n 1 | tr -d ' \r')
    if [[ ! $repo =~ $REPO_RE ]]; then
        echo "@result no-repo GITHUB_REPO=owner/repo у $root/configs/service.env"
        return 1
    fi
    if [[ ! -d $dir || -L $dir ]]; then
        echo "@result no-artifacts $dir"
        return 1
    fi
    tmp=$(mktemp -d /tmp/ops-fetch.XXXXXX) || { echo "@result download немає тимчасового каталогу"; return 1; }
    # The function has more than one exit: this trap removes the directory at each of them.
    trap 'rm -rf -- "$tmp"; trap - RETURN' RETURN

    if [[ -s $root/github-token ]]; then
        api=1
        command -v jq >/dev/null || { echo "@result download немає jq на хості"; return 1; }
        # The token goes in a file, not in the command line: other users can see the command line in ps.
        (umask 077; printf 'Authorization: Bearer %s\n' "$(tr -d '[:space:]' < "$root/github-token")" > "$tmp/headers")
        url=$GITHUB_API/repos/$repo/releases/latest
        [[ $version == latest ]] || url=$GITHUB_API/repos/$repo/releases/tags/v$version
        if ! error=$(github -H @"$tmp/headers" -H 'Accept: application/vnd.github+json' -o "$tmp/release.json" "$url" 2>&1); then
            echo "@result download реліз $version: ${error##*$'\n'}"
            return 1
        fi
        version=$(jq -r '.tag_name // empty' "$tmp/release.json" 2>/dev/null)
        version=${version#v}
    elif [[ $version == latest ]]; then
        # /releases/latest redirects to /releases/tag/v<VERSION>.
        if ! url=$(github -I -o /dev/null -w '%{url_effective}' "$GITHUB_BASE/$repo/releases/latest" 2>&1); then
            echo "@result download останній реліз: ${url##*$'\n'}"
            return 1
        fi
        version=${url##*/v}
    fi
    if [[ ! $version =~ $VERSION_RE ]]; then
        echo "@result download у $repo немає релізу v<VERSION>"
        return 1
    fi
    echo "@version $version"
    FETCHED=$version

    file=$service-$version.tar.gz
    if [[ -f $dir/$file && -f $dir/$file.sha256 ]]; then
        echo "$file уже в artifacts/."
        return 0
    fi
    echo "Завантажую $file з $repo."
    for name in "$file" "$file.sha256"; do
        if (( api )); then
            asset=$(jq -r --arg name "$name" '.assets[] | select(.name == $name) | .id' "$tmp/release.json" 2>/dev/null)
            [[ $asset =~ ^[0-9]+$ ]] || { echo "@result download у релізі v$version немає $name"; return 1; }
            error=$(github -H @"$tmp/headers" -H 'Accept: application/octet-stream' -o "$tmp/$name" "$GITHUB_API/repos/$repo/releases/assets/$asset" 2>&1)
        else
            error=$(github -o "$tmp/$name" "$GITHUB_BASE/$repo/releases/download/v$version/$name" 2>&1)
        fi || { echo "@result download $name: ${error##*$'\n'}"; return 1; }
    done
    if ! (cd "$tmp" && sha256sum -c "$file.sha256" >/dev/null 2>&1); then
        echo "@result checksum $file"
        return 1
    fi
    read -r uid gid <<< "$(stat -c '%u %g' "$dir")"
    for name in "$file" "$file.sha256"; do
        install -m 644 -o "$uid" -g "$gid" "$tmp/$name" "$dir/.$name.new" && mv -f "$dir/.$name.new" "$dir/$name" || {
            rm -f -- "$dir/.$name.new"
            echo "@result no-artifacts не вдалося записати $dir/$name"
            return 1
        }
    done
    echo "Завантажено: $dir/$file"
}

run_one() {
    local request=$1 id age line action service version extra root script owner mode code
    id=$(basename "$request" .req)

    # Accept only a regular file with a correct name. Do not follow a symbolic link and do not show the content.
    if [[ ! $id =~ ^[0-9]{14}-[0-9a-f]{6}$ || -L $request || ! -f $request ]]; then
        rm -rf -- "$request"
        echo "Пропущено неправильний файл запиту: $(basename "$request")" >&2
        return
    fi
    age=$(( $(date +%s) - $(stat -c %Y "$request") ))
    line=$(head -c 200 "$request" | head -n 1)
    rm -f -- "$request"
    : > "$RESULTS/$id.log"
    read -r action service version extra <<< "$line"

    if (( age > MAX_AGE )); then reject "$id" "запит застарів ($age с)"; return; fi
    if [[ -n ${extra:-} ]]; then reject "$id" "зайві слова в запиті"; return; fi
    if [[ ! ${service:-} =~ $SERVICE_RE ]] || ! grep -qxF -- "$service" "$ALLOWED" 2>/dev/null; then
        reject "$id" "сервісу немає в $ALLOWED"
        return
    fi
    root=$SERVICES_ROOT/$service
    script=$root/bin/deploy.sh
    # deploy.sh runs as root: only root can change it.
    if [[ ! -f $script || -L $script ]]; then reject "$id" "немає $script"; return; fi
    read -r owner mode <<< "$(stat -c '%u %a' "$script")"
    if [[ $owner != 0 || $(( 8#$mode & 8#022 )) != 0 ]]; then reject "$id" "$script може змінювати не лише root"; return; fi

    local args=()
    case ${action:-} in
        deploy)
            [[ ${version:-} =~ $VERSION_RE ]] || { reject "$id" "неправильна версія"; return; }
            args=("$root/artifacts/$service-$version.tar.gz")
            ;;
        rollback)
            if [[ ${version:-} == - ]]; then
                args=(--rollback)
            elif [[ ${version:-} =~ $VERSION_RE ]]; then
                args=(--rollback "$version")
            else
                reject "$id" "неправильна версія"
                return
            fi
            ;;
        update)
            [[ ${version:-} == latest || ${version:-} =~ $VERSION_RE ]] || { reject "$id" "неправильна версія"; return; }
            FETCHED=
            if ! fetch_release "$service" "$version" "$root" >> "$RESULTS/$id.log" 2>&1; then
                echo "$line ($id): реліз не завантажено"
                finish "$id" 1
                return
            fi
            args=("$root/artifacts/$service-$FETCHED.tar.gz")
            ;;
        *) reject "$id" "невідома дія"; return ;;
    esac

    echo "$line ($id)"
    timeout --kill-after=1m "$TIMEOUT" "$script" "${args[@]}" >> "$RESULTS/$id.log" 2>&1
    code=$?
    # 124: timeout stopped deploy.sh; 137: timeout killed it.
    if (( code == 124 || code == 137 )); then
        echo "@result timeout deploy.sh не завершився за $TIMEOUT" >> "$RESULTS/$id.log"
    fi
    echo "Код завершення: $code"
    finish "$id" "$code"
}

shopt -s nullglob
for request in "$REQUESTS"/*.req; do
    run_one "$request"
done
