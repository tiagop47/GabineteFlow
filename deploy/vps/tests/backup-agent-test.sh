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
