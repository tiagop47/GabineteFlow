#!/usr/bin/env bash
# Invoked by CI over authenticated SSH. Persistent configuration never enters the source archive.
set -Eeuo pipefail
umask 077
revision=${1:?Indique a revisão Git}
[[ $revision =~ ^[0-9a-f]{40}$ ]] || { echo 'Revisão inválida.' >&2; exit 1; }
[[ $EUID == 0 ]] || { echo 'Execute com sudo sem interação.' >&2; exit 1; }
base=/opt/gabineteflow
releases=$base/.releases
archive=$releases/$revision.tar.gz
target=$releases/$revision
[[ -f $base/deploy/vps/.env && -f $archive ]] || { echo 'Configuração ou arquivo em falta.' >&2; exit 1; }
exec 8>"$base/.publish.lock"
flock -n 8 || { echo 'Já existe uma publicação em curso.' >&2; exit 1; }
[[ ! -e $target ]] || { echo 'Esta revisão já foi extraída; verifique a publicação anterior.' >&2; exit 1; }
mkdir -p "$target"
tar -xzf "$archive" -C "$target" --no-same-owner
printf '%s\n' "$revision" > "$target/.release-revision"
ln -s "$base/deploy/vps/.env" "$target/deploy/vps/.env"
ln -s "$base/deploy/vps/secrets" "$target/deploy/vps/secrets"
ln -s "$base/deploy/vps/.local" "$target/deploy/vps/.local"
export DEPLOY_REVISION=$revision
# Updates keep PostgreSQL and the proxy running, and only pause the application for pending migrations.
bash "$target/deploy/vps/atualizar.sh"
set -a
. "$base/deploy/vps/.env"
set +a
response=$(curl --fail --silent --show-error --max-time 10 "https://$DOMAIN/health/live")
grep -Fq "\"revision\":\"$revision\"" <<< "$response" || {
    echo 'A versão HTTP não corresponde à revisão publicada. Publicação falhada.' >&2
    exit 1
}
ln -sfn "$target" "$releases/current"
printf 'Publicação verificada: %s\n' "$revision"
# Each release is a full source tree plus its archive: keep the newest few, never the current one.
# Rollback uses the previous Docker images, not these folders, and a failed cleanup never fails a publish.
keep=${RELEASE_KEEP:-5}
[[ $keep =~ ^[1-9][0-9]*$ ]] || keep=5
while IFS= read -r old; do
    [[ $old == "$target" ]] && continue
    rm -rf -- "$old" "$old.tar.gz" || echo "Aviso: não foi possível apagar a release antiga $old." >&2
done < <(find "$releases" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended -regex '.*/[0-9a-f]{40}' \
    -printf '%T@ %p\n' | sort -rn | tail -n "+$((keep + 1))" | cut -d' ' -f2-)
