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
real_mv=$(command -v mv)
mv() { return 1; }
run_scheduled
[[ $last_status == Failed ]] || fail "disco cheio devia falhar: $last_status"
[[ $(archives) == 0 ]] || fail 'nao deve ficar arquivo incompleto'
[[ ! -e $state/last-scheduled ]] || fail 'disco cheio nao pode contar para hoje'
unset -f mv
[[ -x $real_mv ]] || fail 'mv em falta'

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
kill -TERM "$startup_pid"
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

echo 'Agente de backup: sucesso, falha, repeticao espaçada, disco cheio, SIGTERM e limpeza de .work.* verificados.'

# Manual backup (backup.sh) with docker replaced by a stub: age policy, safe failure and compatibility.
[[ $EUID == 0 ]] || fail 'o backup manual exige root: execute no contentor de scripts/Validar.ps1'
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
    printf old > "$manual/$old_plain"; printf old > "$manual/$old_age"; printf recent > "$manual/$recent"
    touch -d '40 days ago' "$manual/$old_plain" "$manual/$old_age"
    : > "$STUB_LOG"
    local status=0
    PATH="$root/bin:$PATH" bash "$vps/backup.sh" > "$root/out" 2> "$root/err" || status=$?
    if [[ $1 == success ]]; then
        (( status == 0 )) || fail "backup manual devia funcionar: $(cat "$root/err")"
    else
        (( status != 0 )) || fail 'backup manual devia falhar'
    fi
    created=$(find "$manual" -maxdepth 1 -type f -name 'gabineteflow-*' \
        ! -name "$old_plain" ! -name "$old_age" ! -name "$recent" -printf '%f\n')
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
    [[ ! -e $manual/$old_plain ]] || fail 'a retencao local de 30 dias deixou de ser aplicada'
    grep -q 'NAO cifrada' "$root/err" || fail 'falta o aviso de copia nao cifrada'
    ! grep -q -- '--entrypoint age' "$STUB_LOG" || fail 'sem chaves nao se chama age'
}
export STUB_PSQL=ok STUB_AGE=ok STUB_SCHEMA=t STUB_RECIPIENTS=''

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
