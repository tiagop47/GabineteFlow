#!/usr/bin/env bash
# Persist the hold before starting any process over restored data.
set -Eeuo pipefail
umask 077
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
[[ $EUID == 0 && $# == 0 ]] || { echo 'Execute com sudo, sem opções.' >&2; exit 1; }
configuration=$(readlink -f -- "$directory/.env")
[[ -f $configuration ]] || exit 1
exec 9>"$(dirname -- "$configuration")/.install.lock"
flock -n 9 || { echo 'Existe uma operação em curso.' >&2; exit 1; }
printf '\nGF_DELIVERY_OVERRIDE=Off\nGF_SMS_RESTORE_BLOCK_THROUGH=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" >> "$configuration"
echo 'Pausa e bloqueio de planeamento persistidos. Reveja recusas e anonimizações antes de retomar.'
