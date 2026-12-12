#!/usr/bin/env bash
# GabineteFlow backup agent. Configuration comes from the Admin panel through admin.backup_* tables;
# results are written back there. Without that schema it keeps the previous behaviour: a daily local
# backup at 03:00 Europe/Lisbon with 30 days of retention.
# Nothing leaves the server unencrypted: off-site copies require age recipients and a pinned host key.
set -Euo pipefail
umask 077

state=${BACKUP_STATE_DIR:-/state}
backups=${BACKUP_DIR:-/backups}
keys_dir=${BACKUP_KEYS_DIR:-/data/keys}
config_dir=${BACKUP_CONFIG_DIR:-/config}
poll=${BACKUP_POLL_SECONDS:-30}
retry_seconds=${BACKUP_RETRY_SECONDS:-3600}
policy_id=6f1d2a8e-4b4c-4f0e-9d1a-0c2b6a7e5b01
key=$state/id_ed25519
sep=$'\x1f'
active_work=""
active_child=""
active_known=""
active_batch=""
active_sftp_out=""
active_probe=""
active_partial=""
active_restore_db=""
active_verify=""
# Restore guard shared with backup.sh through the backups directory: it records the newest archive
# whose dump passed a restore test and whether the last test failed. Retention never deletes the
# guarded copy; a failed test pauses retention everywhere until a later test succeeds.
guard_file=$backups/.restore-guard
guard_blocked=0
guard_verified=""
guard_corrupt=0
restore_failed=0

log() { printf '%s %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }

cleanup_work() {
    if [[ -n ${active_work:-} ]]; then
        rm -rf -- "$active_work"
        active_work=""
    fi
    local temp
    for temp in "${active_known:-}" "${active_batch:-}" "${active_sftp_out:-}" "${active_probe:-}" "${active_verify:-}"; do
        [[ -n $temp ]] && rm -f -- "$temp"
    done
    active_known=""
    active_batch=""
    active_sftp_out=""
    active_probe=""
    active_verify=""
    if [[ -n ${active_restore_db:-} ]]; then
        dropdb --if-exists "$active_restore_db" >/dev/null 2>&1 || true
        active_restore_db=""
    fi
}

cleanup_stale_work() {
    if [[ -d $backups ]]; then
        find "$backups" -mindepth 1 -maxdepth 1 -type d -name '.work.*' -exec rm -rf -- {} +
        find "$backups" -mindepth 1 -maxdepth 1 -type f -name '*.partial' -delete
    fi
    if [[ -d $state ]]; then
        find "$state" -mindepth 1 -maxdepth 1 -type f \
            \( -name 'known.*' -o -name 'batch.*' -o -name 'sftp.*' -o -name 'verify.*' -o -name '.probe' \) -delete
    fi
}

cleanup_stale_restore_dbs() {
    local dbs db
    dbs=$(query -c "SELECT datname FROM pg_database WHERE datname LIKE 'gabineteflow!_restore!_check!_%' ESCAPE '!'" 2>/dev/null) || return 0
    while IFS= read -r db; do
        [[ $db =~ ^gabineteflow_restore_check_[A-Za-z0-9_]+$ ]] || continue
        if dropdb --if-exists "$db" >/dev/null 2>&1; then
            log "Base de teste de restauro orfa removida: $db"
        else
            log "Nao foi possivel remover a base de teste de restauro orfa: $db"
        fi
    done <<<"$dbs"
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

install_traps() {
    trap cleanup_work EXIT
    trap 'handle_signal 130' INT
    trap 'handle_signal 143' TERM
    trap 'handle_signal 129' HUP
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
query() { psql -X -q -v ON_ERROR_STOP=1 -tA -F "$sep" "$@"; }
# Writes take values only as psql variables (:'name'), never interpolated into SQL text.
write() { psql -X -q -v ON_ERROR_STOP=1 "$@" >/dev/null; }
clip() { local text=${1//[$'\t\r']/ }; printf '%s' "${text:0:900}"; }

valid_host() { [[ $1 =~ ^[A-Za-z0-9:]([A-Za-z0-9.:-]{0,251}[A-Za-z0-9])?$ ]]; }
valid_user() { [[ $1 =~ ^[a-z_][a-z0-9_.-]{0,31}$ ]]; }
valid_dir() { [[ $1 =~ ^/[A-Za-z0-9._/-]{0,250}$ && $1 != *..* ]]; }
valid_port() { [[ $1 =~ ^[0-9]{1,5}$ ]] && (( $1 >= 1 && $1 <= 65535 )); }
valid_key() { [[ $1 =~ ^(ssh-ed25519|ecdsa-sha2-nistp256|ecdsa-sha2-nistp384|ecdsa-sha2-nistp521|ssh-rsa)\ [A-Za-z0-9+/]{40,2000}={0,2}$ ]]; }
valid_recipient() { [[ $1 =~ ^age1[02-9ac-hj-np-z]{58}$ ]]; }

has_schema() { [[ $(query -c "SELECT to_regclass('admin.backup_policy') IS NOT NULL" 2>/dev/null) == t ]]; }

ensure_key() {
    mkdir -p "$state"
    [[ -f $key ]] || ssh-keygen -q -t ed25519 -N '' -C "gabineteflow-backup@${BACKUP_DOMAIN:-vps}" -f "$key"
}

heartbeat() {
    write -v id="$policy_id" -v pub="$(cat "$key.pub")" <<'SQL'
INSERT INTO admin.backup_policy (id, enabled, daily_at, time_zone, local_retention_days, remote_retention_days,
    restore_test_interval_days, encryption_recipients, agent_public_key, agent_seen_at, updated_by, updated_at, version)
VALUES (:'id', true, '03:00', 'Europe/Lisbon', 30, 90, 7, '', :'pub', now(), 'backup-agent', now(), 1)
ON CONFLICT (id) DO UPDATE SET agent_public_key = EXCLUDED.agent_public_key, agent_seen_at = now();
SQL
}

# Sets: enabled daily_at zone local_days remote_days restore_days recipients[]
load_policy() {
    enabled=t daily_at=03:00 zone=Europe/Lisbon local_days=30 remote_days=90 restore_days=7 recipients=()
    $schema || return 0
    local row raw
    row=$(query -c "SELECT enabled, to_char(daily_at, 'HH24:MI'), time_zone, local_retention_days, remote_retention_days,
        restore_test_interval_days, replace(encryption_recipients, E'\n', ' ') FROM admin.backup_policy WHERE id = '$policy_id'") || return 1
    [[ -n $row ]] || return 0
    IFS=$sep read -r enabled daily_at zone local_days remote_days restore_days raw <<<"$row"
    [[ $daily_at =~ ^[0-9]{2}:[0-9]{2}$ && -e /usr/share/zoneinfo/$zone && $zone != *..* ]] || { daily_at=03:00 zone=Europe/Lisbon; }
    local recipient
    for recipient in $raw; do
        valid_recipient "$recipient" && recipients+=("$recipient") || log "Chave age invalida ignorada."
    done
}

sftp_options() { # host port hostkey -> sets opts[] and known file
    known=$(mktemp "$state/known.XXXXXX")
    active_known=$known
    if [[ $2 == 22 ]]; then printf '%s %s\n' "$1" "$3" > "$known"; else printf '[%s]:%s %s\n' "$1" "$2" "$3" > "$known"; fi
    opts=(-i "$key" -o IdentitiesOnly=yes -o BatchMode=yes -o StrictHostKeyChecking=yes -o UserKnownHostsFile="$known"
        -o GlobalKnownHostsFile=/dev/null -o ConnectTimeout=15 -o ServerAliveInterval=15 -o ServerAliveCountMax=4 -P "$2")
}

target() { [[ $1 == *:* ]] && printf '%s@[%s]' "$2" "$1" || printf '%s@%s' "$2" "$1"; }

mkdir_batch() { # remote dir -> "-mkdir" lines for each component
    local path="" part
    IFS=/ read -ra parts <<<"${1#/}"
    for part in "${parts[@]}"; do path+="/$part"; printf -- '-mkdir "%s"\n' "$path"; done
}

observe_key() { # host port [pinned] -> "type base64": the pinned key when the server still offers it,
    # otherwise its ed25519 key (then ecdsa, rsa). keyscan output order is not stable between runs.
    local keys
    keys=$(ssh-keyscan -T 10 -p "$2" -t ed25519,ecdsa,rsa "$1" 2>/dev/null | awk '!/^#/ && NF >= 3 { print $2 " " $3 }')
    if [[ -n ${3:-} ]] && grep -qxF -- "$3" <<<"$keys"; then printf '%s' "$3"; return; fi
    grep -m1 '^ssh-ed25519 ' <<<"$keys" || grep -m1 '^ecdsa-' <<<"$keys" || grep -m1 '^ssh-rsa ' <<<"$keys" || true
}

fingerprint() { ssh-keygen -lf <(printf '%s\n' "$1") 2>/dev/null | awk '{ print $2 }'; }

test_destination() { # id host port user dir hostkey
    local id=$1 host=$2 port=$3 user=$4 dir=$5 hostkey=$6 observed ok=false message batch output
    observed=$(observe_key "$host" "$port" "$hostkey")
    if [[ -z $observed ]]; then
        message="Sem resposta SSH em $host:$port (firewall, porta ou servidor desligado)."
    elif [[ -z $hostkey ]]; then
        message="Chave do servidor lida ($(fingerprint "$observed")). Confirme-a no painel para ativar os envios."
    elif [[ $observed != "$hostkey" ]]; then
        message="ALERTA: o servidor apresentou outra chave ($(fingerprint "$observed")). Envios bloqueados ate confirmar."
    else
        sftp_options "$host" "$port" "$hostkey"
        batch=$(mktemp "$state/batch.XXXXXX")
        active_batch=$batch
        active_probe=$state/.probe
        printf 'gabineteflow %s\n' "$(date -u +%FT%TZ)" > "$state/.probe"
        { mkdir_batch "$dir"; printf 'put "%s" "%s/.gabineteflow-probe"\nrm "%s/.gabineteflow-probe"\n' "$state/.probe" "$dir" "$dir"; } > "$batch"
        if output=$(sftp -q -b "$batch" "${opts[@]}" "$(target "$host" "$user")" 2>&1); then
            ok=true message="Ligacao e escrita em $dir confirmadas."
        else
            message="SFTP falhou: $(clip "$output")"
        fi
        rm -f -- "$batch" "$known" "$state/.probe"
        active_batch="" active_known="" active_probe=""
    fi
    $schema && write -v id="$id" -v ok="$ok" -v msg="$(clip "$message")" -v observed="$observed" <<'SQL'
UPDATE admin.backup_destinations SET last_test_at = now(), last_test_succeeded = :'ok'::boolean,
    last_test_message = :'msg', observed_host_key = nullif(:'observed', '') WHERE id = :'id';
SQL
    log "Teste $host:$port -> $message"
}

upload() { # id host port user dir hostkey file -> 0 on success; sets result
    local id=$1 host=$2 port=$3 user=$4 dir=$5 hostkey=$6 file=$7 name batch sftp_out output listing old cutoff
    name=$(basename "$file")
    sftp_options "$host" "$port" "$hostkey"
    batch=$(mktemp "$state/batch.XXXXXX")
    active_batch=$batch
    sftp_out=$(mktemp "$state/sftp.XXXXXX")
    active_sftp_out=$sftp_out
    { mkdir_batch "$dir"
      printf 'put "%s" "%s/%s.partial"\n' "$file" "$dir" "$name"
      printf -- '-rm "%s/%s"\n' "$dir" "$name"
      printf 'rename "%s/%s.partial" "%s/%s"\n' "$dir" "$name" "$dir" "$name"
      printf 'put "%s.sha256" "%s/%s.sha256"\n' "$file" "$dir" "$name"; } > "$batch"
    if ! run_interruptible sftp -q -b "$batch" "${opts[@]}" "$(target "$host" "$user")" > "$sftp_out" 2>&1; then
        output=$(cat "$sftp_out")
        local observed
        observed=$(observe_key "$host" "$port" "$hostkey")
        if [[ -n $observed && $observed != "$hostkey" ]]; then
            result="falhou: o servidor apresentou outra chave ($(fingerprint "$observed")); confirme no painel"
        else
            result="falhou: $(clip "$output")"
        fi
        rm -f -- "$batch" "$known" "$sftp_out"
        active_batch="" active_known="" active_sftp_out=""
        return 1
    fi
    rm -f -- "$sftp_out"
    active_sftp_out=""
    # Remote retention by the UTC timestamp in the file name; only files this agent created.
    # Paused while the restore guard blocks, and the guarded copy is never deleted here either.
    if ! retention_paused; then
        cutoff=$(date -u -d "-$remote_days days" +%Y%m%dT%H%M%SZ)
        printf 'ls -1 "%s"\n' "$dir" > "$batch"
        listing=$(sftp -q -b "$batch" "${opts[@]}" "$(target "$host" "$user")" 2>/dev/null || true)
        : > "$batch"
        local floor="" floor_sha="" names=""
        while read -r old; do
            old=$(basename -- "$old")
            [[ $old =~ ^gabineteflow-[0-9]{8}T[0-9]{6}Z\.tar\.gz\.age(\.sha256)?$ ]] && names+=$old$'\n'
        done <<<"$listing"
        if retention_floor <<<"$names"; then
            # A listed name is not proof of content: fetch the protecting copy and compare it with
            # the hash recorded when its dump passed the restore test. Without that hash, or on any
            # mismatch, nothing is deleted there.
            floor_verified=false
            if [[ -n $floor_sha ]]; then
                verify_file=$(mktemp "$state/verify.XXXXXX")
                # sftp get onto an existing file can prompt; the download must create it fresh.
                rm -f -- "$verify_file"
                active_verify=$verify_file
                printf 'get "%s/%s" "%s"\n' "$dir" "$floor" "$verify_file" > "$batch"
                if run_interruptible sftp -q -b "$batch" "${opts[@]}" "$(target "$host" "$user")" >/dev/null 2>&1 \
                    && [[ $(sha256sum "$verify_file" 2>/dev/null | awk '{ print $1 }') == "$floor_sha" ]]; then
                    floor_verified=true
                fi
                rm -f -- "$verify_file"
                active_verify=""
                : > "$batch"
            fi
            if [[ $floor_verified == true ]]; then
                while read -r old; do
                    [[ $old == "$floor" || $old == "$floor.sha256" ]] && continue
                    [[ $old =~ ^gabineteflow-([0-9]{8}T[0-9]{6}Z)\.tar\.gz\.age(\.sha256)?$ && ${BASH_REMATCH[1]} < $cutoff ]] \
                        && printf -- '-rm "%s/%s"\n' "$dir" "$old" >> "$batch"
                done <<<"$names"
            else
                log "Retencao remota em $dir adiada: o conteudo de $floor nao corresponde ao hash registado; nada foi apagado."
            fi
        fi
        [[ -s $batch ]] && sftp -q -b "$batch" "${opts[@]}" "$(target "$host" "$user")" >/dev/null 2>&1
    fi
    rm -f -- "$batch" "$known"
    active_batch="" active_known=""
    $schema && write -v id="$id" <<'SQL'
UPDATE admin.backup_destinations SET last_upload_at = now() WHERE id = :'id';
SQL
    result="enviado"
}

restore_due() {
    (( restore_days > 0 )) || return 1
    local last=0
    [[ -f $state/last-restore-test ]] && last=$(cat "$state/last-restore-test")
    (( $(date +%s) - last >= restore_days * 86400 ))
}

verify_restore() { # dump -> 0 when the dump restores into a scratch database
    local dump=$1 scratch="gabineteflow_restore_check_$(date -u +%Y%m%d%H%M%S)" ok=1
    createdb "$scratch" || return 1
    active_restore_db=$scratch
    if run_interruptible pg_restore --no-owner --no-privileges --exit-on-error -d "$scratch" "$dump" >/dev/null 2>&1 \
        && [[ $(psql -X -tA -d "$scratch" -c "SELECT count(*) >= 0 FROM \"Patients\"" 2>/dev/null) == t ]] \
        && { ! $schema || [[ $(psql -X -tA -d "$scratch" -c "SELECT count(*) >= 0 FROM admin.organizations" 2>/dev/null) == t ]]; }; then
        ok=0
    fi
    dropdb --if-exists "$scratch" || log "Nao foi possivel remover $scratch."
    active_restore_db=""
    return $ok
}

# Guard file format (key=value, one per line, written atomically):
#   version=1
#   blocked=0|1        1 while the newest restore test failed and none succeeded after it
#   verified=<name> <sha256>
#                      one line per archive whose dump passed a restore test (none or several);
#                      the sha256 is the content hash recorded at backup time and lets remote
#                      retention confirm the protecting copy before deleting older ones
# The history matters: a destination may have missed the newest verified copy and hold an older one.
# A corrupt file pauses retention until a test succeeds and rewrites it.
guard_read() {
    guard_blocked=0 guard_verified="" guard_corrupt=0
    [[ -f $guard_file ]] || return 0
    local seen_version=0 seen_blocked=0 line name entry entry_sha
    while IFS= read -r line || [[ -n $line ]]; do
        case $line in
            version=1) seen_version=$((seen_version + 1)) ;;
            blocked=0 | blocked=1) seen_blocked=$((seen_blocked + 1)); guard_blocked=${line#blocked=} ;;
            verified=*)
                entry=${line#verified=}
                name=${entry%% *}
                entry_sha=${entry#"$name"}
                entry_sha=${entry_sha# }
                if [[ $name =~ ^gabineteflow-[0-9]{8}T[0-9]{6}Z\.tar\.gz(\.age)?$ &&
                    ( -z $entry_sha || $entry_sha =~ ^[0-9a-f]{64}$ ) ]]; then
                    guard_verified+="$entry"$'\n'
                else
                    guard_corrupt=1
                fi
                ;;
            *) guard_corrupt=1 ;;
        esac
    done < "$guard_file"
    (( seen_version == 1 && seen_blocked == 1 )) || guard_corrupt=1
    if (( guard_corrupt )); then
        guard_blocked=1 guard_verified=""
        log "Ficheiro de estado de restauro ilegivel ($guard_file); retencao pausada."
    fi
}

guard_write() { # blocked verified-names (one per line) -> atomic replace, under the retention lock
    local status=0
    (
        exec 9>"$backups/.retention.lock" || exit 1
        ! command -v flock >/dev/null 2>&1 || flock 9 || exit 1
        guard_store "$1" "$2"
    ) || status=$?
    if (( status )); then
        log "Nao foi possivel atualizar $guard_file."
        return 1
    fi
    guard_blocked=$1 guard_verified=$2 guard_corrupt=0
}

guard_store() {
    local tmp="$guard_file.tmp.$$" name
    if { printf 'version=1\nblocked=%s\n' "$1" \
            && while IFS= read -r name; do [[ -z $name ]] || printf 'verified=%s\n' "$name" || exit 1; done <<<"$2"; } > "$tmp" \
        && sync -- "$tmp" && mv -f -- "$tmp" "$guard_file" && sync -- "$backups"; then
        return 0
    fi
    rm -f -- "$tmp"
    return 1
}

# Prints the recorded "name[ sha256]" entry for a verified archive, or fails when absent.
guard_entry() {
    local entry
    while IFS= read -r entry; do
        [[ ${entry%% *} == "$1" ]] && { printf '%s\n' "$entry"; return 0; }
    done <<<"$guard_verified"
    return 1
}

guard_record_success() { # archive name [sha256]
    local entry=$1 names
    [[ -n ${2:-} ]] && entry="$1 $2"
    guard_read
    # More entries than the longest remote retention with weekly tests (3650 days) would need.
    names=$(printf '%s%s\n' "$guard_verified" "$entry" | tail -n 1000)
    guard_write 0 "$names"$'\n' && restore_failed=0
}

# Called before every restore test: only a recorded success unblocks, so a failed test, a crash or a
# restart leaves the block on disk. If it cannot be stored, this process stops retention in memory.
guard_begin_test() {
    restore_failed=1
    guard_read # keep the verified history; a corrupt file yields none
    guard_write 1 "$guard_verified"
}

retention_paused() { (( restore_failed || guard_blocked || guard_corrupt )); }

# Reads archive names from stdin; sets floor to the newest verified archive among them and floor_sha
# to its recorded content hash (empty for entries written before hashes were kept). Without a floor it
# fails and nothing may be deleted there, also when restore tests are turned off.
retention_floor() {
    floor="" floor_sha=""
    local name entry
    while IFS= read -r name; do
        [[ $name =~ ^gabineteflow-[0-9]{8}T[0-9]{6}Z\.tar\.gz(\.age)?$ ]] || continue
        [[ $name > $floor ]] || continue
        entry=$(guard_entry "$name") || continue
        floor=$name
        floor_sha=${entry#* }
        [[ $floor_sha == "$entry" ]] && floor_sha=""
    done
    [[ -n $floor ]]
}

local_retention() {
    # backup.sh deletes from the same directory: both sides take this lock around retention.
    # Best effort: the agent cannot even start without flock, but minimal test environments may lack it.
    local locked=0
    if command -v flock >/dev/null 2>&1; then
        exec 9>"$backups/.retention.lock"
        flock 9 || { log "Retencao adiada: outra retencao em curso."; return 0; }
        locked=1
    fi
    guard_read
    if (( guard_corrupt )); then
        log "Retencao de copias pausada: estado de restauro ilegivel."
        if (( locked )); then flock -u 9; fi
        return 0
    fi
    if retention_paused; then
        log "Retencao de copias pausada: o ultimo teste de restauro falhou."
        if (( locked )); then flock -u 9; fi
        return 0
    fi
    local cutoff=$(( $(date +%s) - local_days * 86400 )) name base mtime i floor="" floor_sha=""
    local -a names=() mtimes=()
    while IFS=' ' read -r mtime name; do
        names+=("$name") mtimes+=("${mtime%.*}")
    done < <(find "$backups" -mindepth 1 -maxdepth 1 -type f -name 'gabineteflow-*.tar.gz*' -printf '%T@ %f\n')
    if ! retention_floor < <(printf '%s\n' "${names[@]}"); then
        (( ${#names[@]} == 0 )) || log "Retencao de copias adiada: ainda nao ha copia verificada nesta pasta."
        if (( locked )); then flock -u 9; fi
        return 0
    fi
    # The floor protects by content, not by name: without the recorded hash, or on a mismatch,
    # the newest copy may be the corrupt one and every older archive must stay.
    if [[ -z $floor_sha ]] || [[ $(sha256sum "$backups/$floor" 2>/dev/null | awk '{ print $1 }') != "$floor_sha" ]]; then
        log "Retencao de copias adiada: $floor nao corresponde ao hash registado; nada foi apagado."
        if (( locked )); then flock -u 9; fi
        return 0
    fi
    for (( i = 0; i < ${#names[@]}; i++ )); do
        name=${names[$i]}
        (( ${mtimes[$i]} < cutoff )) || continue
        case $name in
            *.sha256)
                # Checksums leave only with their archive; orphans go by age like before.
                base=${name%.sha256}
                [[ -f $backups/$base ]] || rm -f -- "$backups/$name"
                ;;
            gabineteflow-*.tar.gz | gabineteflow-*.tar.gz.age)
                [[ $name == "$floor" ]] && continue
                rm -f -- "$backups/$name" "$backups/$name.sha256"
                ;;
            *) rm -f -- "$backups/$name" ;;
        esac
    done
    if (( locked )); then flock -u 9; fi
}

# backup.sh publishes into this folder too: a hard link reserves the name and never replaces a copy.
publish_archive() { # source suffix -> sets published
    local attempt
    for attempt in {1..5}; do
        published="gabineteflow-$(date -u +%Y%m%dT%H%M%SZ)$2"
        ln -- "$1" "$backups/$published" 2>/dev/null && return 0
        [[ -e $backups/$published ]] || return 1
        sleep 1
    done
    return 1
}

run_backup() { # run_id
    local run=$1 stamp name work final encrypted=false sha size restored="" status=Succeeded message="" results="" failed=0 sent=0
    stamp=$(date -u +%Y%m%dT%H%M%SZ)
    name="gabineteflow-$stamp.tar.gz"
    if ! work=$(mktemp -d "$backups/.work.XXXXXX"); then
        finish "$run" Failed "Nao foi possivel escrever em $backups: verifique o espaco em disco." "" "" "" false ""
        return
    fi
    chmod 700 -- "$work"
    active_work=$work
    log "Backup $run iniciado."
    local extra_files=() certificate
    for certificate in admin-tls.pfx admin-tls.crt; do
        if [[ -f $config_dir/$certificate ]]; then
            if ! cp -- "$config_dir/$certificate" "$work/$certificate"; then
                finish "$run" Failed "Nao foi possivel copiar o certificado TLS do painel." "" "" "" false ""
                cleanup_work
                return
            fi
            chmod 600 -- "$work/$certificate"
            extra_files+=("$certificate")
        fi
    done
    if ! run_interruptible pg_dump --format=custom --no-owner > "$work/database.dump" 2> "$work/error" \
        || ! run_interruptible pg_restore --list "$work/database.dump" > /dev/null 2>> "$work/error" \
        || ! run_interruptible tar -C "$keys_dir" -czf "$work/data-protection-keys.tar.gz" . 2>> "$work/error" \
        || ! cp -- "$config_dir/config.env" "$work/config.env" 2>> "$work/error" \
        || ! cp -- "$config_dir/data-protection.pfx" "$work/data-protection.pfx" 2>> "$work/error" \
        || ! chmod 600 -- "$work/database.dump" "$work/data-protection-keys.tar.gz" "$work/config.env" "$work/data-protection.pfx" 2>> "$work/error" \
        || ! run_interruptible tar -C "$work" -czf "$work/$name" database.dump data-protection-keys.tar.gz config.env data-protection.pfx "${extra_files[@]}" 2>> "$work/error"; then
        finish "$run" Failed "Copia local falhou: $(clip "$(cat "$work/error")")" "" "" "" false ""
        cleanup_work
        return
    fi
    final=$name
    local suffix=.tar.gz published
    if (( ${#recipients[@]} > 0 )); then
        local args=() recipient
        for recipient in "${recipients[@]}"; do args+=(-r "$recipient"); done
        if run_interruptible age "${args[@]}" -o "$work/$name.age" "$work/$name" 2> "$work/error"; then
            final=$name.age suffix=.tar.gz.age encrypted=true
        else
            finish "$run" Failed "Cifra falhou: $(clip "$(cat "$work/error")")" "" "" "" false ""
            cleanup_work
            return
        fi
    fi
    # A full disk must end as a failure, never as a success pointing at a file that does not exist.
    if ! publish_archive "$work/$final" "$suffix"; then
        finish "$run" Failed "Nao foi possivel guardar o arquivo em $backups: verifique o espaco em disco." "" "" "" false ""
        cleanup_work
        return
    fi
    final=$published
    if ! sha=$(sha256sum "$backups/$final" | awk '{ print $1 }') || [[ -z $sha ]] \
        || ! size=$(stat -c %s "$backups/$final") \
        || ! printf '%s  %s\n' "$sha" "$final" > "$backups/$final.sha256"; then
        rm -f -- "$backups/$final" "$backups/$final.sha256"
        finish "$run" Failed "Nao foi possivel guardar o arquivo em $backups: verifique o espaco em disco." "" "" "" false ""
        cleanup_work
        return
    fi

    guard_read
    if restore_due; then
        if ! guard_begin_test; then
            # backup.sh could still see the old state: the test must not start without the block on disk.
            restored=false
            status=PartiallySucceeded
            message+="Teste de restauro nao executado: estado impossivel de gravar. "
        elif verify_restore "$work/database.dump" && guard_record_success "$final" "$sha"; then
            # The date comes last: without the recorded success the test is due again in the next run.
            restored=true
            date +%s > "$state/last-restore-test"
        else
            restored=false
            status=PartiallySucceeded
            message+="Teste de restauro falhou. "
        fi
    fi
    # A failed last test (possibly from an earlier run) pauses every retention until a success.
    if retention_paused; then message+="Retencao de copias pausada: sem teste de restauro com exito. "; fi

    if $encrypted && $schema; then
        local id host port user dir hostkey requested
        while IFS=$sep read -r id host port user dir hostkey requested; do
            [[ -n $id ]] || continue
            if [[ -z $hostkey ]]; then results+="$host: chave do servidor por confirmar"$'\n'; continue; fi
            if ! valid_host "$host" || ! valid_port "$port" || ! valid_user "$user" || ! valid_dir "$dir" || ! valid_key "$hostkey"; then
                results+="$host: configuracao invalida, ignorado"$'\n'; failed=$((failed + 1)); continue
            fi
            if upload "$id" "$host" "$port" "$user" "$dir" "$hostkey" "$backups/$final"; then sent=$((sent + 1)); else failed=$((failed + 1)); fi
            results+="$host: $result"$'\n'
        done < <(destinations)
        (( failed > 0 )) && status=$([[ $sent -gt 0 ]] && echo PartiallySucceeded || echo Failed)
        (( sent == 0 && failed == 0 )) && message+="Sem destinos confirmados: so copia local. "
    elif ! $encrypted; then
        message+="Sem chave de cifra: so copia local, nao cifrada. "
    fi

    local_retention
    cleanup_work
    finish "$run" "$status" "${message% }" "$final" "$size" "$sha" "$encrypted" "$restored" "${results%$'\n'}"
}

destinations() {
    query -c "SELECT id, host, port, username, remote_directory, coalesce(host_key, ''),
        (test_requested_at IS NOT NULL AND (last_test_at IS NULL OR last_test_at < test_requested_at))
        FROM admin.backup_destinations WHERE active ORDER BY name"
}

finish() { # run status message archive size sha encrypted restored results
    last_status=$2
    log "Backup $1: $2 ${3:-} ${9:-}"
    [[ -n $1 ]] && $schema || return 0
    write -v id="$1" -v status="$2" -v msg="${3:-}" -v archive="${4:-}" -v size="${5:-}" -v sha="${6:-}" \
        -v encrypted="${7:-false}" -v restored="${8:-}" -v results="${9:-}" <<'SQL'
UPDATE admin.backup_runs SET status = :'status', finished_at = now(), message = nullif(:'msg', ''),
    archive_name = nullif(:'archive', ''), size_bytes = nullif(:'size', '')::bigint, sha256 = nullif(:'sha', ''),
    encrypted = :'encrypted'::boolean, restore_verified = nullif(:'restored', '')::boolean,
    destination_results = nullif(:'results', '') WHERE id = :'id';
SQL
}

claim_manual() {
    query -c "UPDATE admin.backup_runs SET status = 'Running', started_at = now()
        WHERE id = (SELECT id FROM admin.backup_runs WHERE status = 'Requested' ORDER BY requested_at LIMIT 1)
        AND NOT EXISTS (SELECT 1 FROM admin.backup_runs WHERE status = 'Running') RETURNING id"
}

start_scheduled() {
    local id
    id=$(cat /proc/sys/kernel/random/uuid)
    write -v id="$id" <<'SQL'
INSERT INTO admin.backup_runs (id, trigger, requested_by, status, requested_at, started_at, encrypted)
VALUES (:'id', 'Schedule', 'backup-agent', 'Running', now(), now(), false);
SQL
    printf '%s' "$id"
}

schedule_due() {
    [[ $enabled == t ]] || return 1
    local today now
    today=$(TZ=$zone date +%F) now=$(TZ=$zone date +%H:%M)
    [[ ! $now < $daily_at && $(cat "$state/last-scheduled" 2>/dev/null) != "$today" ]] || return 1
    local retry_at
    retry_at=$(cat "$state/retry-after" 2>/dev/null || echo 0)
    [[ $retry_at =~ ^[0-9]+$ ]] || retry_at=0
    (( $(date +%s) >= retry_at ))
}

# Only a backup that did not fail counts for today; a failed one tries again, spaced, until the day ends.
run_scheduled() {
    last_status=""
    if $schema; then run_backup "$(start_scheduled)"; else run_backup ""; fi
    if [[ $last_status == Failed ]]; then
        printf '%s' "$(( $(date +%s) + retry_seconds ))" > "$state/retry-after"
        log "Backup diario falhou; nova tentativa dentro de $retry_seconds segundos."
    else
        TZ=$zone date +%F > "$state/last-scheduled"
        rm -f -- "$state/retry-after"
    fi
}

main() {
    command -v age >/dev/null && command -v sftp >/dev/null || { log 'age/sftp em falta na imagem.'; exit 1; }
    mkdir -p "$state" "$backups"
    chmod 700 "$state" "$backups"
    exec 8>"$state/.lock"
    flock -n 8 || { log 'Outro agente ja esta ativo.'; exit 1; }
    install_traps
    cleanup_stale_work
    cleanup_stale_restore_dbs
    ensure_key
    log "Agente iniciado. Chave publica: $(cat "$key.pub")"
    schema=false
    if has_schema; then
        schema=true
        write <<'SQL'
UPDATE admin.backup_runs SET status = 'Failed', finished_at = now(), message = 'Interrompido: o agente de backup reiniciou.'
WHERE status = 'Running';
SQL
    fi
    while true; do
        schema=false
        has_schema && schema=true
        if $schema; then heartbeat || log 'Sem acesso a admin.backup_policy.'; fi
        load_policy || log 'Politica ilegivel; a usar valores por omissao.'
        if $schema; then
            local id host port user dir hostkey requested run
            while IFS=$sep read -r id host port user dir hostkey requested; do
                [[ $requested == t && -n $id ]] || continue
                if valid_host "$host" && valid_port "$port" && valid_user "$user" && valid_dir "$dir" && { [[ -z $hostkey ]] || valid_key "$hostkey"; }; then
                    test_destination "$id" "$host" "$port" "$user" "$dir" "$hostkey"
                else
                    write -v id="$id" <<'SQL'
UPDATE admin.backup_destinations SET last_test_at = now(), last_test_succeeded = false,
    last_test_message = 'Configuracao rejeitada pelo agente.' WHERE id = :'id';
SQL
                fi
            done < <(destinations)
            run=$(claim_manual 2>/dev/null || true)
            [[ -n $run ]] && run_backup "$run"
        fi
        if schedule_due; then run_scheduled; fi
        run_interruptible sleep "$poll"
    done
}

[[ ${BASH_SOURCE[0]} == "$0" ]] && main "$@"
