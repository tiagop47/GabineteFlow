#!/usr/bin/env bash
set -Eeuo pipefail
umask 077
[[ $EUID == 0 ]] || { echo 'Execute o backup com sudo.' >&2; exit 1; }
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$directory"
[[ -f .env && -f secrets/data-protection.pfx ]] || { echo 'Instalacao nao configurada.' >&2; exit 1; }
backups="$directory/.local/backups"
mkdir -p "$backups"
chmod 700 "$backups"
exec 8>"$backups/.backup.lock"
flock -n 8 || { echo 'Ja existe um backup em curso.' >&2; exit 1; }
work=$(mktemp -d "$backups/backup.XXXXXX")
trap 'rm -rf -- "$work"' EXIT
compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
"${compose[@]}" exec -T postgres pg_dump --format=custom --no-owner -U gabineteflow gabineteflow > "$work/database.dump"
"${compose[@]}" exec -T postgres pg_restore --list < "$work/database.dump" >/dev/null
"${compose[@]}" run --rm --no-deps --no-build --entrypoint tar app -C /data/keys -czf - . > "$work/data-protection-keys.tar.gz"
cp -- .env "$work/config.env"
cp -- secrets/data-protection.pfx "$work/data-protection.pfx"
extra_files=()
for certificate in admin-tls.pfx admin-tls.crt; do
    if [[ -f secrets/$certificate ]]; then
        cp -- "secrets/$certificate" "$work/$certificate"
        extra_files+=("$certificate")
    fi
done
archive="$backups/gabineteflow-$(date -u +%Y%m%dT%H%M%SZ).tar.gz"
tar -czf "$archive.partial" -C "$work" database.dump data-protection-keys.tar.gz config.env data-protection.pfx "${extra_files[@]}"
mv -- "$archive.partial" "$archive"
find "$backups" -maxdepth 1 -type f -name 'gabineteflow-*.tar.gz' -mtime +30 -delete
printf 'Backup criado: %s\n' "$archive"
