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

echo 'Agente de backup: sucesso, falha, repeticao espaçada e disco cheio verificados.'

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
    *' exec -T postgres pg_dump '*) echo 'dump paciente=Ficticio' ;;
    *' exec -T postgres pg_restore '*) cat > /dev/null ;;
    *' --entrypoint tar app '*) echo keys ;;
    *' --entrypoint age backup '*)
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

echo 'Backup manual: cifra pela politica, falha segura, retencao e compatibilidade sem chaves verificadas.'
