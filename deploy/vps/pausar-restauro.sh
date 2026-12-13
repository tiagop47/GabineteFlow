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
compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
hold_through_now() {
    local staged
    staged=$(mktemp "$configuration.XXXXXX")
    # Each call replaces the lines: the file must keep exactly one of each key.
    # The staged copy holds secrets: it must not survive a failed write.
    if ! {
        sed -e '/^GF_DELIVERY_OVERRIDE=/d' -e '/^GF_SMS_RESTORE_BLOCK_THROUGH=/d' "$configuration" > "$staged" &&
            chmod --reference="$configuration" "$staged" &&
            printf '\nGF_DELIVERY_OVERRIDE=Off\nGF_SMS_RESTORE_BLOCK_THROUGH=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" >> "$staged" &&
            mv -f -- "$staged" "$configuration"
    }; then
        rm -f -- "$staged"
        return 1
    fi
}
# Held first, so no start from here on can send.
hold_through_now
"${compose[@]}" stop --timeout 45 app admin backup
running=$("${compose[@]}" ps -q app)
[[ -z $running ]] || { echo 'A aplicação continua em execução. Pare-a e repita antes de repor a cópia.' >&2; exit 1; }
# The sender that was running never read the hold: move the limit past the moment it stopped.
hold_through_now
echo 'Aplicação, painel e backup parados. Pausa e bloqueio de planeamento persistidos. Reveja recusas e anonimizações antes de retomar.'
