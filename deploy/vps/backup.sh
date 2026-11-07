#!/usr/bin/env bash
# Manual backup on the VPS; instalar.sh and atualizar.sh also run it before migrations.
# Same encryption policy as the backup agent (backup/agente.sh): with age recipients in admin.backup_policy the
# archive is encrypted by the backup service image (the host has no age) and only the .age file is published.
# Without recipients, or before the Admin schema exists, it keeps the former unencrypted local copy and warns.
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
policy_id=6f1d2a8e-4b4c-4f0e-9d1a-0c2b6a7e5b01 # same row as backup/agente.sh
stop() { printf '%s Nenhum arquivo novo foi publicado; os backups anteriores foram mantidos.\n' "$1" >&2; exit 1; }
policy_query() { "${compose[@]}" exec -T postgres psql -X -q -v ON_ERROR_STOP=1 -tA -U gabineteflow -d gabineteflow -c "$1"; }

# Read the policy first: an unreadable or invalid one stops before anything is written.
schema=$(policy_query "SELECT to_regclass('admin.backup_policy') IS NOT NULL") \
    || stop 'Nao foi possivel ler a politica de backup (admin.backup_policy).'
recipients=()
case $schema in
    t)
        raw=$(policy_query "SELECT encryption_recipients FROM admin.backup_policy WHERE id = '$policy_id'") \
            || stop 'Nao foi possivel ler as chaves de cifra da politica de backup.'
        tokens=()
        IFS=$' \t\n' read -r -d '' -a tokens <<<"$raw" || true
        for recipient in "${tokens[@]}"; do
            # Unlike the agent, a manual copy never drops an invalid key: it could silently mean no encryption.
            [[ $recipient =~ ^age1[02-9ac-hj-np-z]{58}$ ]] \
                || stop 'Chave de cifra invalida na politica de backup: corrija-a no painel Admin, em Backups.'
            recipients+=(-r "$recipient")
        done
        ;;
    f) ;;
    *) stop 'Resposta inesperada ao ler a politica de backup.' ;;
esac

"${compose[@]}" exec -T postgres pg_dump --format=custom --no-owner -U gabineteflow gabineteflow > "$work/database.dump"
"${compose[@]}" exec -T postgres pg_restore --list < "$work/database.dump" >/dev/null
"${compose[@]}" run --rm --no-deps --entrypoint tar app -C /data/keys -czf - . > "$work/data-protection-keys.tar.gz"
cp -- .env "$work/config.env"
cp -- secrets/data-protection.pfx "$work/data-protection.pfx"
extra_files=()
for certificate in admin-tls.pfx admin-tls.crt; do
    if [[ -f secrets/$certificate ]]; then
        cp -- "secrets/$certificate" "$work/$certificate"
        extra_files+=("$certificate")
    fi
done
members=(database.dump data-protection-keys.tar.gz config.env data-protection.pfx "${extra_files[@]}")
archive="$backups/gabineteflow-$(date -u +%Y%m%dT%H%M%SZ).tar.gz"
# Built inside the work folder and moved only when complete: a failure leaves no partial or plaintext archive.
if (( ${#recipients[@]} > 0 )); then
    # The plaintext archive exists only as a stream into age.
    tar -czf - -C "$work" "${members[@]}" \
        | "${compose[@]}" run --rm -T --no-deps --entrypoint age backup "${recipients[@]}" > "$work/archive" \
        || stop 'A cifra age falhou.'
    [[ $(head -c 21 "$work/archive") == age-encryption.org/v1 ]] || stop 'A cifra age nao produziu um arquivo valido.'
    archive+=.age
else
    tar -czf "$work/archive" -C "$work" "${members[@]}"
    echo 'AVISO: sem chaves de cifra age na politica de backup; copia local NAO cifrada.' >&2
    echo 'Configure as chaves publicas no painel Admin, em Backups, para cifrar as copias seguintes.' >&2
fi
mv -- "$work/archive" "$archive"
# Former retention, unchanged; the backup service removes .age copies according to the Admin policy.
find "$backups" -maxdepth 1 -type f -name 'gabineteflow-*.tar.gz' -mtime +30 -delete
printf 'Backup criado: %s\n' "$archive"
