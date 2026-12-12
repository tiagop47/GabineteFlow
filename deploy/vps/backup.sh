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
find "$backups" -mindepth 1 -maxdepth 1 -type d -name 'backup.*' -exec rm -rf -- {} +
work=$(mktemp -d "$backups/backup.XXXXXX")
chmod 700 -- "$work"
active_child=""
cleanup_work() {
    if [[ -n ${work:-} ]]; then
        rm -rf -- "$work"
    fi
}
stop_active_child() {
    local child=${active_child:-}
    [[ -n $child ]] || return 0
    active_child=""
    kill -TERM -- "-$child" 2>/dev/null || kill -TERM "$child" 2>/dev/null || true
    wait "$child" 2>/dev/null || true
    local i
    for (( i = 0; i < 50; i++ )); do
        kill -0 -- "-$child" 2>/dev/null || return 0
        sleep 0.1
    done
    kill -KILL -- "-$child" 2>/dev/null || kill -KILL "$child" 2>/dev/null || true
    sleep 0.1
}
handle_signal() {
    local code=$1
    set +e
    trap - EXIT INT TERM HUP
    stop_active_child
    cleanup_work
    exit "$code"
}
run_interruptible() {
    local pgid_mode=0
    if [[ $- != *m* ]]; then
        set -m
        pgid_mode=1
    fi
    # A background process group that reads an interactive terminal is stopped by SIGTTIN; when stdin is a
    # terminal give the child /dev/null (explicit redirections such as `< file` are kept).
    if [[ -t 0 ]]; then
        "$@" < /dev/null &
    else
        "$@" &
    fi
    active_child=$!
    if (( pgid_mode )); then
        set +m
    fi
    local status=0
    wait "$active_child" || status=$?
    active_child=""
    return "$status"
}
trap cleanup_work EXIT
trap 'handle_signal 130' INT
trap 'handle_signal 143' TERM
trap 'handle_signal 129' HUP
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

run_interruptible "${compose[@]}" exec -T postgres pg_dump --format=custom --no-owner -U gabineteflow gabineteflow > "$work/database.dump"
run_interruptible "${compose[@]}" exec -T postgres pg_restore --list < "$work/database.dump" >/dev/null
run_interruptible "${compose[@]}" run --rm --no-deps --entrypoint tar app -C /data/keys -czf - . > "$work/data-protection-keys.tar.gz"
cp -- .env "$work/config.env"
cp -- secrets/data-protection.pfx "$work/data-protection.pfx"
chmod 600 -- "$work/database.dump" "$work/data-protection-keys.tar.gz" "$work/config.env" "$work/data-protection.pfx"
extra_files=()
for certificate in admin-tls.pfx admin-tls.crt; do
    if [[ -f secrets/$certificate ]]; then
        cp -- "secrets/$certificate" "$work/$certificate"
        chmod 600 -- "$work/$certificate"
        extra_files+=("$certificate")
    fi
done
members=(database.dump data-protection-keys.tar.gz config.env data-protection.pfx "${extra_files[@]}")
suffix=.tar.gz
encrypt_archive() {
    tar -czf - -C "$work" "${members[@]}" \
        | "${compose[@]}" run --rm -T --no-deps --entrypoint age backup "${recipients[@]}"
}
# Built inside the work folder and moved only when complete: a failure leaves no partial or plaintext archive.
if (( ${#recipients[@]} > 0 )); then
    # The plaintext archive exists only as a stream into age.
    run_interruptible encrypt_archive > "$work/archive" \
        || stop 'A cifra age falhou.'
    [[ $(head -c 21 "$work/archive") == age-encryption.org/v1 ]] || stop 'A cifra age nao produziu um arquivo valido.'
    suffix+=.age
else
    run_interruptible tar -czf "$work/archive" -C "$work" "${members[@]}"
    echo 'AVISO: sem chaves de cifra age na politica de backup; copia local NAO cifrada.' >&2
    echo 'Configure as chaves publicas no painel Admin, em Backups, para cifrar as copias seguintes.' >&2
fi
# The backup agent publishes into this folder too: a hard link reserves the name and never replaces a copy.
publish_archive() {
    local attempt
    for attempt in {1..5}; do
        archive="$backups/gabineteflow-$(date -u +%Y%m%dT%H%M%SZ)$suffix"
        ln -- "$work/archive" "$archive" 2>/dev/null && return 0
        [[ -e $archive ]] || return 1
        sleep 1
    done
    return 1
}
publish_archive || stop 'Nao foi possivel guardar o arquivo.'
# Retention shares the agent's guard file and lock. Only unencrypted copies are removed here: the backup
# service removes .age copies according to the Admin policy. A failed restore test, an unreadable state or
# no verified copy in this directory keeps everything.
exec 9>"$backups/.retention.lock"
flock 9
guard_ok=1 guard_version=0 guard_state=0 floor="" floor_sha=""
if [[ -f $backups/.restore-guard ]]; then
    # Same format and strictness as guard_read in backup/agente.sh.
    while IFS= read -r line || [[ -n $line ]]; do
        case $line in
            version=1) guard_version=$((guard_version + 1)) ;;
            blocked=0) guard_state=$((guard_state + 1)) ;;
            verified=*)
                # Same format as guard_read in backup/agente.sh: name plus an optional recorded sha256.
                entry=${line#verified=}
                name=${entry%% *}
                entry_sha=${entry#"$name"}
                entry_sha=${entry_sha# }
                if [[ ! $name =~ ^gabineteflow-[0-9]{8}T[0-9]{6}Z\.tar\.gz(\.age)?$ \
                    || ( -n $entry_sha && ! $entry_sha =~ ^[0-9a-f]{64}$ ) ]]; then
                    guard_ok=0
                elif [[ -f $backups/$name && $name > $floor ]]; then
                    floor=$name
                    floor_sha=$entry_sha
                fi
                ;;
            *) guard_ok=0 ;;
        esac
    done < "$backups/.restore-guard"
fi
# The floor protects by content, not by name: without the recorded hash, or on a mismatch, the
# newest copy may be the corrupt one and every older archive must stay.
retention_allowed=0 retention_warn=""
if (( guard_ok && guard_version == 1 && guard_state == 1 )) && [[ -n $floor ]]; then
    if [[ -n $floor_sha ]] && [[ $(sha256sum "$backups/$floor" 2>/dev/null | awk '{ print $1 }') == "$floor_sha" ]]; then
        retention_allowed=1
    else
        retention_warn='a copia verificada mais recente nao corresponde ao hash registado'
    fi
fi
if (( retention_allowed )); then
    while IFS= read -r name; do
        rm -f -- "$backups/$name" "$backups/$name.sha256"
    done < <(find "$backups" -mindepth 1 -maxdepth 1 -type f -name 'gabineteflow-*.tar.gz' ! -name "$floor" \
        -mtime +30 -printf '%f\n')
elif [[ -n $retention_warn ]]; then
    echo "AVISO: copias antigas mantidas: $retention_warn." >&2
else
    echo 'AVISO: copias antigas mantidas: sem copia verificada nesta pasta, ou ultimo teste de restauro falhado ou ilegivel.' >&2
fi
flock -u 9
printf 'Backup criado: %s\n' "$archive"
