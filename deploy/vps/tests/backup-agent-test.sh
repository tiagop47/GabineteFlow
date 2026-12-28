#!/usr/bin/env bash
# Failure handling of the backup agent, without a database: pg_dump and friends are replaced by functions.
set -Euo pipefail

root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT
export BACKUP_STATE_DIR=$root/state BACKUP_DIR=$root/backups BACKUP_KEYS_DIR=$root/keys BACKUP_CONFIG_DIR=$root/config
mkdir -p "$BACKUP_STATE_DIR" "$BACKUP_DIR" "$BACKUP_KEYS_DIR" "$BACKUP_CONFIG_DIR"
touch "$BACKUP_KEYS_DIR/key.xml" "$BACKUP_CONFIG_DIR/config.env" "$BACKUP_CONFIG_DIR/data-protection.pfx"

source "$(dirname "$(readlink -f "$0")")/../backup/agente.sh"

fail() { printf 'FALHOU: %s\n' "$*" >&2; exit 1; }
pg_dump() { echo dump; }
pg_restore() { return 0; }
log() { :; }

schema=false enabled=t zone=UTC daily_at=00:00 local_days=30 remote_days=90 restore_days=0 recipients=()
today=$(TZ=UTC date +%F)
archives() { find "$BACKUP_DIR" -maxdepth 1 -type f -name 'gabineteflow-*.tar.gz' | wc -l; }

# A backup that works counts for today and is not repeated.
schedule_due || fail 'devia estar na hora do backup'
run_scheduled
[[ $last_status == Succeeded ]] || fail "estado inesperado: $last_status"
[[ $(archives) == 1 ]] || fail 'o arquivo nao ficou guardado'
[[ -s $BACKUP_DIR/$(basename "$(find "$BACKUP_DIR" -name '*.tar.gz')").sha256 ]] || fail 'sem soma de controlo'
[[ $(cat "$state/last-scheduled") == "$today" ]] || fail 'um sucesso deve contar para hoje'
schedule_due && fail 'nao se repete um backup bem-sucedido'

# A failed dump does not count for today, waits, and then tries again.
rm -f -- "$state/last-scheduled"
pg_dump() { echo 'sem ligacao' >&2; return 1; }
run_scheduled
[[ $last_status == Failed ]] || fail "um dump falhado devia falhar: $last_status"
[[ ! -e $state/last-scheduled ]] || fail 'uma falha nao pode contar para hoje'
schedule_due && fail 'deve esperar antes de repetir'
printf '%s' "$(( $(date +%s) - 1 ))" > "$state/retry-after"
schedule_due || fail 'devia repetir depois da espera'

# Recovering clears the wait and counts for today.
pg_dump() { echo dump; }
run_scheduled
[[ $last_status == Succeeded && ! -e $state/retry-after ]] || fail 'a recuperacao devia limpar a espera'
[[ $(cat "$state/last-scheduled") == "$today" ]] || fail 'a recuperacao devia contar para hoje'

# Not being able to store the archive is a failure, not a success with a missing file.
rm -f -- "$state/last-scheduled" "$state/retry-after" "$BACKUP_DIR"/gabineteflow-*
real_ln=$(command -v ln)
ln() { return 1; }
run_scheduled
[[ $last_status == Failed ]] || fail "disco cheio devia falhar: $last_status"
[[ $(archives) == 0 ]] || fail 'nao deve ficar arquivo incompleto'
[[ ! -e $state/last-scheduled ]] || fail 'disco cheio nao pode contar para hoje'
unset -f ln
[[ -x $real_ln ]] || fail 'ln em falta'

# A manual copy published in the same second is never replaced.
taken=$BACKUP_DIR/gabineteflow-20300101T000000Z.tar.gz
printf 'copia manual' > "$taken"
rm -f -- "$root/stamps"
date() {
    if [[ $* == '-u +%Y%m%dT%H%M%SZ' ]]; then
        echo x >> "$root/stamps"
        if (( $(wc -l < "$root/stamps") <= 2 )); then echo 20300101T000000Z; return; fi
    fi
    command date "$@"
}
run_backup ""
unset -f date
[[ $last_status == Succeeded ]] || fail "a colisao de nomes devia ser resolvida: $last_status"
[[ $(cat "$taken") == 'copia manual' ]] || fail 'o agente substituiu uma copia publicada'
[[ $(archives) == 2 ]] || fail 'o agente nao publicou com outro nome'
rm -f -- "$BACKUP_DIR"/gabineteflow-*

# The work folder cannot be created.
mktemp() { return 1; }
run_backup ""
[[ $last_status == Failed ]] || fail "sem pasta de trabalho devia falhar: $last_status"
unset -f mktemp

# A corrupted wait never stops backups.
printf 'lixo' > "$state/retry-after"
schedule_due || fail 'uma espera ilegivel nao pode impedir o backup'

# Automation off stays off.
enabled=f
schedule_due && fail 'com a automacao desligada nao corre'

# SIGTERM during pg_dump removes the plaintext .work.* directory and publishes no archive.
rm -rf -- "$BACKUP_DIR"/.work.* "$BACKUP_DIR"/gabineteflow-* "$root/dump-started"
(
    install_traps
    pg_dump() {
        touch "$root/dump-started"
        echo 'dump paciente=Ficticio'
        exec sleep 30
    }
    run_backup ""
) &
agent_pid=$!
for _ in {1..100}; do [[ -f $root/dump-started ]] && break; sleep 0.05; done
[[ -f $root/dump-started ]] || fail 'o backup interrompivel nao chegou ao pg_dump'
active_dir=$(find "$BACKUP_DIR" -mindepth 1 -maxdepth 1 -type d -name '.work.*' | head -n 1)
[[ -n $active_dir ]] || fail 'pasta de trabalho nao foi criada durante o pg_dump'
[[ $(stat -c %a "$active_dir") == 700 ]] || fail "permissoes da pasta de trabalho inesperadas: $(stat -c %a "$active_dir")"
kill -TERM "$agent_pid"
term_status=0
wait "$agent_pid" || term_status=$?
(( term_status != 0 )) || fail 'SIGTERM devia terminar com codigo nao nulo'
[[ -z $(find "$BACKUP_DIR" -mindepth 1 -maxdepth 1 -name '.work.*') ]] || fail 'SIGTERM deixou .work.* em claro'
[[ $(archives) == 0 ]] || fail 'SIGTERM publicou arquivo incompleto'

# Startup cleans stale .work.*, *.partial, known.*/batch.*/sftp.*/.probe and orphan restore-check DBs after acquiring the lock, and never touches an active instance.
mkdir -p "$root/agent-bin" "$BACKUP_DIR/.work.stale123"
printf 'dump antigo\n' > "$BACKUP_DIR/.work.stale123/database.dump"
printf 'parcial\n' > "$BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age.partial"
printf 'known\n' > "$BACKUP_STATE_DIR/known.stale1"
printf 'batch\n' > "$BACKUP_STATE_DIR/batch.stale1"
printf 'sftp\n' > "$BACKUP_STATE_DIR/sftp.stale1"
printf 'probe\n' > "$BACKUP_STATE_DIR/.probe"
printf '%s' "$today" > "$BACKUP_STATE_DIR/last-scheduled"
: > "$root/dropped-dbs.log"
cat > "$root/agent-bin/age" <<'STUB'
#!/usr/bin/env bash
exit 0
STUB
cat > "$root/agent-bin/sftp" <<'STUB'
#!/usr/bin/env bash
exit 0
STUB
cat > "$root/agent-bin/psql" <<'STUB'
#!/usr/bin/env bash
case "$*" in
    *pg_database*)
        printf 'gabineteflow_restore_check_20260101000000\n'
        printf 'gabineteflow\n'
        printf 'gabineteflow_restore_check_bad-name\n'
        ;;
    *) echo f ;;
esac
STUB
cat > "$root/agent-bin/dropdb" <<STUB
#!/usr/bin/env bash
printf '%s\n' "\${*: -1}" >> "$root/dropped-dbs.log"
exit 0
STUB
cat > "$root/agent-bin/ssh-keygen" <<'STUB'
#!/usr/bin/env bash
while [[ $# -gt 0 ]]; do
    if [[ $1 == -f ]]; then
        printf 'priv\n' > "$2"
        printf 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey test\n' > "$2.pub"
        exit 0
    fi
    shift
done
STUB
chmod +x "$root/agent-bin"/*
PATH="$root/agent-bin:$PATH" BACKUP_POLL_SECONDS=30 bash "$(dirname "$(readlink -f "$0")")/../backup/agente.sh" >"$root/agent.log" 2>&1 &
startup_pid=$!
for _ in {1..100}; do [[ ! -e $BACKUP_DIR/.work.stale123 && -s $root/dropped-dbs.log ]] && break; sleep 0.05; done
[[ ! -e $BACKUP_DIR/.work.stale123 ]] || { kill -TERM "$startup_pid" 2>/dev/null || true; fail 'o arranque nao removeu .work.* antigo'; }
[[ ! -e $BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age.partial ]] || { kill -TERM "$startup_pid" 2>/dev/null || true; fail 'o arranque nao removeu *.partial orfao'; }
[[ ! -e $BACKUP_STATE_DIR/known.stale1 && ! -e $BACKUP_STATE_DIR/batch.stale1 && ! -e $BACKUP_STATE_DIR/sftp.stale1 && ! -e $BACKUP_STATE_DIR/.probe ]] || { kill -TERM "$startup_pid" 2>/dev/null || true; fail 'o arranque nao removeu temporarios SFTP orfaos'; }
[[ $(cat "$root/dropped-dbs.log") == gabineteflow_restore_check_20260101000000 ]] || { kill -TERM "$startup_pid" 2>/dev/null || true; fail "dropdb inesperado no arranque: $(cat "$root/dropped-dbs.log")"; }
# A SIGTERM that lands while bash parses a startup command substitution can be lost; resend it so the test
# never hangs, and fail if the agent outlives the retries.
for _ in {1..20}; do
    kill -0 "$startup_pid" 2>/dev/null || break
    kill -TERM "$startup_pid" 2>/dev/null || true
    sleep 0.5
done
! kill -0 "$startup_pid" 2>/dev/null || { kill -KILL "$startup_pid" 2>/dev/null || true; fail 'o agente nao terminou com SIGTERM'; }
wait "$startup_pid" 2>/dev/null || true

# SIGTERM during upload cleans known.*/batch.*/sftp.* and terminates the sftp process group.
rm -f -- "$root/sftp-ready" "$root/sftp-child.pid" "$BACKUP_STATE_DIR"/known.* "$BACKUP_STATE_DIR"/batch.* "$BACKUP_STATE_DIR"/sftp.*
printf 'archive' > "$BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age"
printf 'sha' > "$BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age.sha256"
(
    install_traps
    sftp() {
        sleep 30 &
        printf '%s\n' "$!" > "$root/sftp-child.pid"
        touch "$root/sftp-ready"
        wait
    }
    upload dest-1 example.invalid 22 backup /backups "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey" "$BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age"
) &
upload_pid=$!
for _ in {1..100}; do [[ -f $root/sftp-ready ]] && break; sleep 0.05; done
[[ -f $root/sftp-ready ]] || fail 'upload interrompivel nao chegou ao sftp'
sftp_child_pid=$(cat "$root/sftp-child.pid")
kill -TERM "$upload_pid"
upload_status=0
wait "$upload_pid" || upload_status=$?
(( upload_status != 0 )) || fail 'SIGTERM durante upload devia devolver erro'
! kill -0 "$sftp_child_pid" 2>/dev/null || { kill -KILL "$sftp_child_pid" 2>/dev/null || true; fail 'SIGTERM durante upload deixou processo filho sftp vivo'; }
[[ -z $(find "$BACKUP_STATE_DIR" -mindepth 1 -maxdepth 1 \( -name 'known.*' -o -name 'batch.*' -o -name 'sftp.*' \)) ]] || fail 'SIGTERM durante upload deixou temporarios em $state'
rm -f -- "$BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age" "$BACKUP_DIR/gabineteflow-20260101T000000Z.tar.gz.age.sha256"

# SIGTERM during verify_restore terminates pg_restore and drops the scratch database.
rm -f -- "$root/restore-ready" "$root/restore-child.pid" "$root/restore-dropped.log"
: > "$root/restore-dropped.log"
(
    install_traps
    createdb() { return 0; }
    dropdb() { printf '%s\n' "${*: -1}" >> "$root/restore-dropped.log"; return 0; }
    pg_restore() {
        sleep 30 &
        printf '%s\n' "$!" > "$root/restore-child.pid"
        touch "$root/restore-ready"
        wait
    }
    verify_restore "$root/fake.dump"
) &
restore_pid=$!
for _ in {1..100}; do [[ -f $root/restore-ready ]] && break; sleep 0.05; done
[[ -f $root/restore-ready ]] || fail 'verify_restore interrompivel nao chegou ao pg_restore'
restore_child_pid=$(cat "$root/restore-child.pid")
kill -TERM "$restore_pid"
restore_status=0
wait "$restore_pid" || restore_status=$?
(( restore_status != 0 )) || fail 'SIGTERM durante verify_restore devia devolver erro'
! kill -0 "$restore_child_pid" 2>/dev/null || { kill -KILL "$restore_child_pid" 2>/dev/null || true; fail 'SIGTERM durante verify_restore deixou pg_restore vivo'; }
grep -q '^gabineteflow_restore_check_[0-9]\{14\}$' "$root/restore-dropped.log" || fail "SIGTERM durante verify_restore nao removeu a BD temporaria: $(cat "$root/restore-dropped.log")"

mkdir -p "$BACKUP_DIR/.work.active999"
(
    exec 9>"$BACKUP_STATE_DIR/.lock"
    flock -n 9
    touch "$root/lock-held"
    sleep 30
) &
holder_pid=$!
for _ in {1..100}; do [[ -f $root/lock-held ]] && break; sleep 0.05; done
[[ -f $root/lock-held ]] || fail 'lock de teste nao adquirido'
second_status=0
PATH="$root/agent-bin:$PATH" BACKUP_POLL_SECONDS=30 bash "$(dirname "$(readlink -f "$0")")/../backup/agente.sh" >"$root/agent2.log" 2>&1 || second_status=$?
kill -TERM "$holder_pid" 2>/dev/null || true
wait "$holder_pid" 2>/dev/null || true
(( second_status != 0 )) || fail 'segunda instancia devia falhar por lock'
[[ -d $BACKUP_DIR/.work.active999 ]] || fail 'segunda instancia apagou .work.* de instancia ativa'
rm -rf -- "$BACKUP_DIR/.work.active999"

# Restore guard: a failed test pauses local retention until a later success; the failed test is
# due again on the next run and scheduled days without a test never clear the block.
rm -f -- "$state/last-scheduled" "$state/last-restore-test" "$BACKUP_DIR"/gabineteflow-* \
    "$BACKUP_DIR"/.restore-guard* "$BACKUP_DIR"/.retention.lock
enabled=t zone=UTC daily_at=00:00 local_days=30 remote_days=90 restore_days=7 recipients=()
verified_old=gabineteflow-20200101T000000Z.tar.gz other_old=gabineteflow-20200102T000000Z.tar.gz
verified_sha=$(printf %s old | sha256sum | awk '{ print $1 }')
printf old > "$BACKUP_DIR/$verified_old"; printf sha > "$BACKUP_DIR/$verified_old.sha256"
printf old > "$BACKUP_DIR/$other_old"; printf sha > "$BACKUP_DIR/$other_old.sha256"
touch -d '40 days ago' "$BACKUP_DIR"/gabineteflow-*
createdb() { return 1; }
pg_restore() { [[ ${1:-} == --list ]] && return 0; return 1; }
run_scheduled
[[ $last_status == PartiallySucceeded ]] || fail "restauro falhado devia dar parcialmente: $last_status"
[[ -f $BACKUP_DIR/$verified_old && -f $BACKUP_DIR/$other_old ]] || fail 'a retencao correu apesar do restauro falhado'
[[ -f $BACKUP_DIR/$verified_old.sha256 && -f $BACKUP_DIR/$other_old.sha256 ]] || fail 'checksums apagados com a retencao pausada'
grep -q '^blocked=1$' "$BACKUP_DIR/.restore-guard" || fail 'a guarda nao registsou o bloqueio'
restore_due || fail 'um teste falhado devia estar devido na corrida seguinte'

rm -f -- "$state/last-scheduled"
createdb() { return 0; }
dropdb() { return 0; }
pg_restore() { return 0; }
psql() { printf 't\n'; }
run_scheduled
[[ $last_status == Succeeded ]] || fail "restauro recuperado devia suceder: $last_status"
[[ $(grep -c '^blocked=0$' "$BACKUP_DIR/.restore-guard") == 1 ]] || fail 'o sucesso nao desbloqueou a guarda'
verified_name=$(sed -n 's/^verified=//p' "$BACKUP_DIR/.restore-guard" | awk '{ print $1 }')
[[ $verified_name == gabineteflow-*.tar.gz ]] || fail "copia verificada inesperada: $verified_name"
[[ ! -e $BACKUP_DIR/$verified_old && ! -e $BACKUP_DIR/$other_old ]] || fail 'a retencao devia apagar copias antigas depois do sucesso'
[[ -f $BACKUP_DIR/$verified_name && -f $BACKUP_DIR/$verified_name.sha256 ]] || fail 'a copia nova verificada nao ficou guardada'

# The verified copy survives retention even past the cutoff; without a verified copy the newest
# archive stays as the last possibly good one; a corrupt guard retains everything.
rm -f -- "$BACKUP_DIR"/gabineteflow-* "$BACKUP_DIR"/.restore-guard*
printf old > "$BACKUP_DIR/$verified_old"; printf sha > "$BACKUP_DIR/$verified_old.sha256"
printf old > "$BACKUP_DIR/$other_old"
touch -d '40 days ago' "$BACKUP_DIR"/gabineteflow-*
guard_write 0 "$verified_old $verified_sha"$'\n'
local_retention
[[ -f $BACKUP_DIR/$verified_old && -f $BACKUP_DIR/$verified_old.sha256 ]] || fail 'a copia verificada devia sobreviver a retencao'
[[ ! -e $BACKUP_DIR/$other_old ]] || fail 'a copia antiga nao verificada devia sair'
rm -f -- "$BACKUP_DIR"/gabineteflow-* "$BACKUP_DIR"/.restore-guard*
printf old > "$BACKUP_DIR/$verified_old"; printf old > "$BACKUP_DIR/$other_old"
touch -d '40 days ago' "$BACKUP_DIR"/gabineteflow-*
local_retention
[[ -f $BACKUP_DIR/$verified_old && -f $BACKUP_DIR/$other_old ]] || fail 'sem copia verificada nada pode ser apagado'
restore_days=0
local_retention
[[ -f $BACKUP_DIR/$verified_old && -f $BACKUP_DIR/$other_old ]] || fail 'com testes desligados nada pode ser apagado'
restore_days=7
rm -f -- "$BACKUP_DIR/$verified_old"
# An older verified copy protects a place that missed the newest one; unverified newer copies do not count.
printf old > "$BACKUP_DIR/$verified_old"; touch -d '40 days ago' "$BACKUP_DIR/$verified_old"
guard_write 0 "$verified_old $verified_sha"$'\n'gabineteflow-20260101T000000Z.tar.gz$'\n'
local_retention
[[ -f $BACKUP_DIR/$verified_old && ! -e $BACKUP_DIR/$other_old ]] || fail 'a copia verificada mais antiga devia proteger esta pasta'
# A floor without a recorded hash, or whose content was truncated, keeps every older archive.
printf old > "$BACKUP_DIR/$other_old"; touch -d '40 days ago' "$BACKUP_DIR/$other_old"
guard_write 0 "$verified_old"$'\n'
local_retention
[[ -f $BACKUP_DIR/$verified_old && -f $BACKUP_DIR/$other_old ]] || fail 'uma copia verificada sem hash devia reter as antigas'
printf corrupt > "$BACKUP_DIR/$verified_old"
guard_write 0 "$verified_old $verified_sha"$'\n'
local_retention
[[ -f $BACKUP_DIR/$verified_old && -f $BACKUP_DIR/$other_old ]] || fail 'uma copia verificada corrompida devia reter as antigas'
printf old > "$BACKUP_DIR/$verified_old"
guard_write 0 "$verified_old $verified_sha"$'\n'gabineteflow-20260101T000000Z.tar.gz$'\n'
printf old > "$BACKUP_DIR/$other_old"; touch -d '40 days ago' "$BACKUP_DIR/$other_old"
# A full disk: the failure cannot be written, and retention must stop anyway.
mv() { [[ ${*: -1} == "$guard_file" ]] && return 1; command mv "$@"; }
! guard_begin_test || fail 'a falha de escrita devia ser comunicada'
grep -q '^blocked=0$' "$BACKUP_DIR/.restore-guard" || fail 'o ensaio devia manter o estado antigo em disco'
verify_calls=0
verify_restore() { verify_calls=1; return 1; }
rm -f -- "$state/last-restore-test"
run_backup ""
[[ $verify_calls == 0 && $last_status == PartiallySucceeded ]] || fail 'o teste arrancou sem o bloqueio gravado'
[[ -f $BACKUP_DIR/$other_old ]] || fail 'a retencao correu sem o bloqueio gravado'
local_retention
[[ -f $BACKUP_DIR/$other_old ]] || fail 'a retencao correu sem conseguir gravar o restauro falhado'
unset -f mv
# The block is on disk while the test runs, so a crash or restart in the middle keeps every copy.
restore_failed=0
verify_restore() { grep -q '^blocked=1$' "$BACKUP_DIR/.restore-guard" || fail 'bloqueio ausente durante o teste'; return 1; }
run_backup ""
restore_failed=0 # what a restart forgets
local_retention
[[ -f $BACKUP_DIR/$other_old ]] || fail 'um reinicio depois da falha perdeu o bloqueio'
restore_due || fail 'o teste falhado devia continuar devido'
printf 'lixo\n' > "$BACKUP_DIR/.restore-guard"
local_retention
[[ -f $BACKUP_DIR/$other_old ]] || fail 'estado corrompido devia reter as copias'
rm -f -- "$BACKUP_DIR"/.restore-guard*

# Remote retention protects the verified copy per destination, confirms its content against the
# hash recorded at verification time before deleting, and stops while blocked.
rm -f -- "$root/remote-listing" "$root/rm.log" "$root/get.log" "$BACKUP_DIR"/gabineteflow-*
mkdir -p "$root/remote-files"
remote_archive=$BACKUP_DIR/gabineteflow-20261130T030000Z.tar.gz.age
printf archive > "$remote_archive"; printf sha > "$remote_archive.sha256"
cat > "$root/remote-listing" <<'EOF'
gabineteflow-20200101T000000Z.tar.gz.age
gabineteflow-20200101T000000Z.tar.gz.age.sha256
gabineteflow-20250101T000000Z.tar.gz.age
gabineteflow-20250101T000000Z.tar.gz.age.sha256
outro.txt
EOF
printf 'conteudo remoto verificado\n' > "$root/remote-files/gabineteflow-20250101T000000Z.tar.gz.age"
floor_sha=$(sha256sum "$root/remote-files/gabineteflow-20250101T000000Z.tar.gz.age" | awk '{ print $1 }')
sftp() {
    local batch=""
    while [[ $# -gt 0 ]]; do
        case $1 in -b) batch=$2; shift 2 ;; *) shift ;; esac
    done
    [[ -n $batch && -f $batch ]] || return 0
    if grep -q '^ls -1' "$batch"; then cat "$root/remote-listing"; return 0; fi
    if grep -q '^get ' "$batch"; then
        cat "$batch" >> "$root/get.log"
        local remote local_path base
        remote=$(sed -n 's/^get "\([^"]*\)" "\([^"]*\)"$/\1/p' "$batch" | head -n 1)
        local_path=$(sed -n 's/^get "\([^"]*\)" "\([^"]*\)"$/\2/p' "$batch" | head -n 1)
        base=${remote##*/}
        [[ -f $root/remote-files/$base ]] && cp -- "$root/remote-files/$base" "$local_path"
        return 0
    fi
    if ! grep -q 'put ' "$batch" && grep -q '^-rm' "$batch"; then cat "$batch" >> "$root/rm.log"; fi
    return 0
}
guard_write 0 "gabineteflow-20250101T000000Z.tar.gz.age $floor_sha"$'\n'"gabineteflow-20260601T000000Z.tar.gz.age $floor_sha"$'\n'
upload dest-1 example.invalid 22 backup /srv/gf "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey" "$remote_archive" \
    || fail 'upload devia suceder com sftp simulado'
grep -q 'gabineteflow-20200101T000000Z\.tar\.gz\.age"' "$root/rm.log" || fail 'a copia remota antiga devia sair'
grep -q 'gabineteflow-20200101T000000Z\.tar\.gz\.age\.sha256"' "$root/rm.log" || fail 'o checksum antigo devia sair com o arquivo'
! grep -q '20250101' "$root/rm.log" || fail 'a copia verificada remota nao devia sair'
! grep -q 'outro\.txt' "$root/rm.log" || fail 'ficheiros fora do padrao nao podem sair'
grep -q 'get "/srv/gf/gabineteflow-20250101T000000Z.tar.gz.age"' "$root/get.log" || fail 'o piso remoto nao foi verificado'
rm -f -- "$root/rm.log" "$root/get.log"

# A listed floor whose content no longer matches the recorded hash protects nothing: delete nothing.
printf 'conteudo diferente\n' > "$root/remote-files/gabineteflow-20250101T000000Z.tar.gz.age"
guard_write 0 "gabineteflow-20250101T000000Z.tar.gz.age $floor_sha"$'\n'
upload dest-1 example.invalid 22 backup /srv/gf "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey" "$remote_archive" \
    || fail 'upload devia suceder com sftp simulado'
[[ ! -e $root/rm.log ]] || fail 'a retencao apagou copias com o piso remoto corrompido'

# A verified entry written before hashes were kept cannot be confirmed either.
guard_write 0 'gabineteflow-20250101T000000Z.tar.gz.age'$'\n'
upload dest-1 example.invalid 22 backup /srv/gf "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey" "$remote_archive" \
    || fail 'upload devia suceder com sftp simulado'
[[ ! -e $root/rm.log ]] || fail 'a retencao apagou copias sem hash registado'

# An entry absent from this destination protects nothing there, even when it is the newest verified.
printf 'conteudo remoto verificado\n' > "$root/remote-files/gabineteflow-20250101T000000Z.tar.gz.age"
guard_write 0 gabineteflow-20260601T000000Z.tar.gz.age$'\n'
upload dest-1 example.invalid 22 backup /srv/gf "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey" "$remote_archive" \
    || fail 'upload devia suceder com sftp simulado'
[[ ! -e $root/rm.log ]] || fail 'destino sem copia verificada perdeu copias'
guard_write 1 gabineteflow-20250101T000000Z.tar.gz.age$'\n'
upload dest-1 example.invalid 22 backup /srv/gf "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFakeKey" "$remote_archive" \
    || fail 'upload devia suceder com sftp simulado'
[[ ! -e $root/rm.log ]] || fail 'a retencao remota correu apesar do bloqueio'
rm -f -- "$BACKUP_DIR"/.restore-guard* "$BACKUP_DIR"/gabineteflow-*

echo 'Agente de backup: sucesso, falha, repeticao espaçada, disco cheio, SIGTERM, limpeza de .work.* e guarda de restauro verificados.'

# Manual backup (backup.sh) with docker replaced by a stub: age policy, safe failure and compatibility.
[[ $EUID == 0 ]] || fail 'o backup manual exige root: execute no contentor de CI (.github/workflows/ci.yml)'
vps=$root/vps manual=$root/vps/.local/backups
mkdir -p "$vps/secrets" "$root/bin"
cp -- "$(dirname "$(readlink -f "$0")")/../backup.sh" "$vps/backup.sh"
printf 'DOMAIN=review.invalid\n' > "$vps/.env"
printf certificate > "$vps/secrets/data-protection.pfx"
export STUB_LOG=$root/docker.log STUB_INPUT=$root/age-input
cat > "$root/bin/docker" <<'DOCKER'
#!/usr/bin/env bash
# Stand-in for docker compose: records calls, answers the policy queries and emulates age in the backup image.
printf '%s\n' "$*" >> "$STUB_LOG"
case " $* " in
    *' exec -T postgres psql '*)
        [[ $STUB_PSQL == ok ]] || exit 2
        case $* in *to_regclass*) printf '%s\n' "$STUB_SCHEMA" ;; *) printf '%s\n' "$STUB_RECIPIENTS" ;; esac ;;
    *' exec -T postgres pg_dump '*)
        if [[ ${STUB_SLOW_DUMP:-0} == 1 ]]; then
            touch "$STUB_DUMP_READY"
            echo 'dump paciente=Ficticio'
            exec sleep 30
        fi
        echo 'dump paciente=Ficticio' ;;
    *' exec -T postgres pg_restore '*) cat > /dev/null ;;
    *' --entrypoint tar app '*) echo keys ;;
    *' --entrypoint age backup '*)
        if [[ $STUB_AGE == slow ]]; then
            sleep 30 &
            printf '%s\n' "$!" > "$STUB_AGE_CHILD_PID"
            printf '%s\n' "$$" > "$STUB_AGE_PID"
            touch "$STUB_AGE_READY"
            wait
            exit 0
        fi
        cat > "$STUB_INPUT"
        case $STUB_AGE in
            fail) echo 'age: erro' >&2; exit 1 ;;
            empty) ;;
            *) printf 'age-encryption.org/v1\n'; sha256sum < "$STUB_INPUT" | awk '{ print $1 }' ;;
        esac ;;
    *) echo "chamada inesperada: $*" >&2; exit 99 ;;
esac
DOCKER
chmod +x "$root/bin/docker"
key1=age1$(printf 'q%.0s' {1..58}) key2=age1$(printf 'x%.0s' {1..58})
old_plain=gabineteflow-20200101T000000Z.tar.gz old_age=gabineteflow-20200102T000000Z.tar.gz.age
recent=gabineteflow-20260101T000000Z.tar.gz

manual_backup() { # success|failure -> sets created (new archive names)
    rm -rf -- "$manual" "$STUB_INPUT"
    mkdir -p "$manual"
    printf old > "$manual/$old_plain"; printf sha > "$manual/$old_plain.sha256"; printf old > "$manual/$old_age"; printf recent > "$manual/$recent"
    touch -d '40 days ago' "$manual/$old_plain" "$manual/$old_age"
    [[ $manual_guard == none ]] || printf "$manual_guard" > "$manual/.restore-guard"
    : > "$STUB_LOG"
    local status=0
    PATH="$root/bin:$PATH" bash "$vps/backup.sh" > "$root/out" 2> "$root/err" || status=$?
    if [[ $1 == success ]]; then
        (( status == 0 )) || fail "backup manual devia funcionar: $(cat "$root/err")"
    else
        (( status != 0 )) || fail 'backup manual devia falhar'
    fi
    created=$(find "$manual" -maxdepth 1 -type f -name 'gabineteflow-*' \
        ! -name "$old_plain" ! -name "$old_plain.sha256" ! -name "$old_age" ! -name "$recent" -printf '%f\n')
    [[ -z $(find "$manual" -mindepth 1 -maxdepth 1 -name 'backup.*') ]] || fail 'ficou uma pasta de trabalho'
    [[ -f $manual/$old_age && -f $manual/$recent ]] || fail 'um backup anterior foi apagado'
    if [[ $1 == failure ]]; then
        [[ -z $created ]] || fail "uma falha publicou $created"
        [[ -f $manual/$old_plain ]] || fail 'uma falha nao pode aplicar a retencao'
        ! grep -q 'Backup criado' "$root/out" || fail 'uma falha anunciou um backup'
        grep -q 'backups anteriores foram mantidos' "$root/err" || fail "falha sem mensagem clara: $(cat "$root/err")"
    fi
}
plain_ok() { # name -> the former unencrypted archive, with a warning and without age
    [[ $1 =~ ^gabineteflow-[0-9]{8}T[0-9]{6}Z\.tar\.gz$ ]] || fail "arquivo local inesperado: $1"
    # No grep -q on a pipe: an early exit sends SIGPIPE to tar and pipefail turns that into a flaky failure.
    tar -tzf "$manual/$1" | grep -x database.dump > /dev/null || fail 'arquivo local sem dump'
    [[ ! -e $manual/$old_plain && ! -e $manual/$old_plain.sha256 ]] || fail 'a retencao local de 30 dias deixou de ser aplicada'
    grep -q 'NAO cifrada' "$root/err" || fail 'falta o aviso de copia nao cifrada'
    ! grep -q -- '--entrypoint age' "$STUB_LOG" || fail 'sem chaves nao se chama age'
}
export STUB_PSQL=ok STUB_AGE=ok STUB_SCHEMA=t STUB_RECIPIENTS=''
recent_sha=$(printf %s recent | sha256sum | awk '{ print $1 }')
verified_guard="version=1
blocked=0
verified=$recent $recent_sha
"

# Without a verified copy here, after a failed restore test or with an unreadable state nothing is deleted.
for manual_guard in none "version=1
blocked=1
verified=$recent
" 'lixo
' 'version=1
blocked=0
'     'version=1
blocked=0
verified=gabineteflow-20260202T000000Z.tar.gz
'; do
    manual_backup success
    [[ -f $manual/$old_plain ]] || fail "backup manual apagou copias com a guarda: $manual_guard"
    grep -q 'copias antigas mantidas' "$root/err" || fail 'falta o aviso de copias mantidas'
done
manual_guard=$verified_guard

# Installation older than the Admin schema: local unencrypted copy, as before.
STUB_SCHEMA=f
manual_backup success
plain_ok "$created"

# Schema present but no recipients configured: same compatible behaviour, with the warning.
STUB_SCHEMA=t STUB_RECIPIENTS=''
manual_backup success
plain_ok "$created"

# Recipients configured: only the encrypted archive is published, encrypted to every recipient.
STUB_RECIPIENTS=$key1$'\n'$key2
manual_backup success
[[ $created =~ ^gabineteflow-[0-9]{8}T[0-9]{6}Z\.tar\.gz\.age$ ]] || fail "devia publicar so o arquivo .age: $created"
grep -qF -- "--entrypoint age backup -r $key1 -r $key2" "$STUB_LOG" || fail 'age nao recebeu todas as chaves da politica'
[[ $(head -n1 "$manual/$created") == age-encryption.org/v1 ]] || fail 'o arquivo publicado nao e o resultado da cifra'
[[ $(sed -n 2p "$manual/$created") == "$(sha256sum < "$STUB_INPUT" | awk '{ print $1 }')" ]] || fail 'conteudo cifrado inesperado'
tar -xzOf "$STUB_INPUT" database.dump | grep Ficticio > /dev/null || fail 'a cifra nao recebeu o arquivo completo'
tar -tzf "$STUB_INPUT" | grep -x data-protection.pfx > /dev/null || fail 'a cifra nao recebeu o certificado'
! grep -q 'NAO cifrada' "$root/err" || fail 'aviso de copia nao cifrada indevido'
[[ ! -e $manual/$old_plain ]] || fail 'a retencao local deixou de ser aplicada'
grep -q "Backup criado: $manual/$created" "$root/out" || fail 'caminho do arquivo cifrado nao indicado'

# A protecting copy without a recorded hash, or whose content no longer matches it, keeps every
# older archive: the newest verified name may be the corrupt one.
manual_guard="version=1
blocked=0
verified=$recent
"
manual_backup success
[[ -f $manual/$old_plain && -f $manual/$old_plain.sha256 ]] || fail 'a retencao apagou copias sem hash registado'
grep -q 'nao corresponde ao hash' "$root/err" || fail 'falta o aviso de hash em falta'
manual_guard="version=1
blocked=0
verified=$recent $(printf %s deadbeef | sha256sum | awk '{ print $1 }')
"
manual_backup success
[[ -f $manual/$old_plain && -f $manual/$old_plain.sha256 ]] || fail 'a retencao apagou copias com a copia verificada divergente'
grep -q 'nao corresponde ao hash' "$root/err" || fail 'falta o aviso de hash divergente'
manual_guard=$verified_guard

# An invalid key (here a private key pasted by mistake) never downgrades to plaintext nor leaks the value.
STUB_RECIPIENTS=$key1$'\n'AGE-SECRET-KEY-1FICTICIA
manual_backup failure
! grep -q 'pg_dump' "$STUB_LOG" || fail 'uma politica invalida devia parar antes do dump'
! grep -q 'AGE-SECRET' "$root/err" "$root/out" || fail 'o valor da chave invalida foi mostrado'

# Encryption failures and an empty result.
STUB_RECIPIENTS=$key1
STUB_AGE=fail
manual_backup failure
STUB_AGE=empty
manual_backup failure
STUB_AGE=ok

# Unreadable policy or unexpected answer: stop before writing anything.
STUB_PSQL=fail
manual_backup failure
! grep -q 'pg_dump' "$STUB_LOG" || fail 'uma politica ilegivel devia parar antes do dump'
STUB_PSQL=ok STUB_SCHEMA=''
manual_backup failure

# An archive the agent published in the same second is never replaced.
rm -rf -- "$manual" "$root/stamp-used"
mkdir -p "$manual"
printf 'copia do agente' > "$manual/gabineteflow-20300101T000000Z.tar.gz"
cat > "$root/bin/date" <<'DATE'
#!/usr/bin/env bash
if [[ $* == '-u +%Y%m%dT%H%M%SZ' && ! -e $STUB_STAMP_USED ]]; then
    touch "$STUB_STAMP_USED"
    echo 20300101T000000Z
else
    exec /usr/bin/date "$@"
fi
DATE
chmod +x "$root/bin/date"
STUB_STAMP_USED="$root/stamp-used" STUB_PSQL=ok STUB_SCHEMA=f STUB_RECIPIENTS='' \
    PATH="$root/bin:$PATH" bash "$vps/backup.sh" > "$root/out" 2> "$root/err" || fail "colisao de nomes: $(cat "$root/err")"
rm -- "$root/bin/date"
[[ $(cat "$manual/gabineteflow-20300101T000000Z.tar.gz") == 'copia do agente' ]] || fail 'o backup manual substituiu uma copia publicada'
[[ $(find "$manual" -maxdepth 1 -type f -name 'gabineteflow-*.tar.gz' | wc -l) == 2 ]] || fail 'o backup manual nao publicou com outro nome'

# SIGTERM during manual backup removes the work folder and stale backup.* dirs without publishing an archive.
rm -rf -- "$manual" "$root/manual-dump-ready"
mkdir -p "$manual/backup.stale123"
printf 'dump antigo\n' > "$manual/backup.stale123/database.dump"
STUB_PSQL=ok STUB_SCHEMA=f STUB_RECIPIENTS='' STUB_SLOW_DUMP=1 STUB_DUMP_READY="$root/manual-dump-ready" \
    PATH="$root/bin:$PATH" bash "$vps/backup.sh" > "$root/out" 2> "$root/err" &
manual_pid=$!
for _ in {1..100}; do [[ -f $root/manual-dump-ready ]] && break; sleep 0.05; done
[[ -f $root/manual-dump-ready ]] || fail 'backup manual nao chegou ao pg_dump'
[[ ! -e $manual/backup.stale123 ]] || fail 'backup manual nao limpou backup.* antigo no arranque'
manual_work=$(find "$manual" -mindepth 1 -maxdepth 1 -type d -name 'backup.*' | head -n 1)
[[ -n $manual_work && $(stat -c %a "$manual_work") == 700 ]] || fail 'pasta de trabalho do backup manual sem modo 700'
kill -TERM "$manual_pid"
manual_term_status=0
wait "$manual_pid" || manual_term_status=$?
(( manual_term_status != 0 )) || fail 'backup manual interrompido devia devolver erro'
[[ -z $(find "$manual" -mindepth 1 -maxdepth 1 -name 'backup.*') ]] || fail 'SIGTERM deixou backup.* no backup manual'
[[ -z $(find "$manual" -maxdepth 1 -type f -name 'gabineteflow-*') ]] || fail 'SIGTERM publicou arquivo no backup manual'

# SIGTERM during encrypt_archive kills the entire tar | age process group before removing $work.
rm -rf -- "$manual" "$root/age-ready" "$root/age.pid" "$root/age-child.pid"
mkdir -p "$manual"
STUB_PSQL=ok STUB_SCHEMA=t STUB_RECIPIENTS=$key1 STUB_AGE=slow STUB_SLOW_DUMP=0 \
    STUB_AGE_READY="$root/age-ready" STUB_AGE_PID="$root/age.pid" STUB_AGE_CHILD_PID="$root/age-child.pid" \
    PATH="$root/bin:$PATH" bash "$vps/backup.sh" > "$root/out" 2> "$root/err" &
encrypt_pid=$!
for _ in {1..100}; do [[ -f $root/age-ready ]] && break; sleep 0.05; done
[[ -f $root/age-ready ]] || fail 'backup manual nao chegou ao encrypt_archive'
age_pid=$(cat "$root/age.pid")
age_child_pid=$(cat "$root/age-child.pid")
kill -TERM "$encrypt_pid"
encrypt_term_status=0
wait "$encrypt_pid" || encrypt_term_status=$?
(( encrypt_term_status != 0 )) || fail 'SIGTERM durante encrypt_archive devia devolver erro'
! kill -0 "$age_pid" 2>/dev/null || { kill -KILL "$age_pid" 2>/dev/null || true; fail 'SIGTERM durante encrypt_archive deixou o processo age vivo'; }
! kill -0 "$age_child_pid" 2>/dev/null || { kill -KILL "$age_child_pid" 2>/dev/null || true; fail 'SIGTERM durante encrypt_archive deixou processo filho do pipeline vivo'; }
[[ -z $(find "$manual" -mindepth 1 -maxdepth 1 -name 'backup.*') ]] || fail 'SIGTERM durante encrypt_archive deixou backup.*'
[[ -z $(find "$manual" -maxdepth 1 -type f -name 'gabineteflow-*') ]] || fail 'SIGTERM durante encrypt_archive publicou arquivo'

echo 'Backup manual: cifra pela politica, falha segura, retencao, SIGTERM e compatibilidade sem chaves verificadas.'
