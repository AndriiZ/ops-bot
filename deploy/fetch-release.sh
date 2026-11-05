#!/usr/bin/env bash
# Download the artifact of ops-bot from a GitHub release to the host (README.md §10). Run it on the host
# as the owner of /opt/ops-bot/artifacts (the user that ran setup.sh with sudo), not as root:
#   deploy/fetch-release.sh [VERSION]
# VERSION is for example 1.0.0.4. Without it, the script takes the latest release.
# OPS_REPO (default AndriiZ/ops-bot) is the GitHub repository. The repository must be public.
# The script checks the checksum and puts the .sha256 file last: the bot shows an artifact only when this file exists.
set -euo pipefail

ID=ops-bot
REPO=${OPS_REPO:-AndriiZ/ops-bot}
ROOT=${OPS_SERVICES_ROOT:-/opt}/$ID
DIR=$ROOT/artifacts
version=${1:-}
VERSION_RE='^[0-9]+(\.[0-9]+){3}$'

[[ -w $DIR ]] || { echo "Немає запису в $DIR: запустіть від власника каталогу, не від root." >&2; exit 1; }

if [[ -z $version ]]; then
    # /releases/latest redirects to /releases/tag/v<VERSION>; the API and its limits are not necessary.
    url=$(curl -fsSIL -o /dev/null -w '%{url_effective}' "https://github.com/$REPO/releases/latest")
    version=${url##*/v}
fi
[[ $version =~ $VERSION_RE ]] || { echo "У $REPO немає релізу (або версія '$version' неправильна)." >&2; exit 1; }

file=$ID-$version.tar.gz
base=https://github.com/$REPO/releases/download/v$version
# The temporary directory is in artifacts/: mv inside one file system is one step.
tmp=$(mktemp -d "$DIR/.fetch.XXXXXX")
trap 'rm -rf -- "$tmp"' EXIT

echo "Завантажую $file з $REPO."
curl -fsSL -o "$tmp/$file" "$base/$file"
curl -fsSL -o "$tmp/$file.sha256" "$base/$file.sha256"
(cd "$tmp" && sha256sum -c "$file.sha256")

chmod 644 "$tmp/$file" "$tmp/$file.sha256"
mv -f "$tmp/$file" "$DIR/$file"
mv -f "$tmp/$file.sha256" "$DIR/$file.sha256"

echo "Готово: $DIR/$file"
echo "Розгорніть з бота або: sudo $ROOT/bin/deploy.sh $DIR/$file"
