#!/usr/bin/env bash
# Run only inside a disposable container with the repository mounted at /source:ro.
set -Eeuo pipefail
[[ ${GF_PUBLISH_TEST_CONTAINER:-} == 1 && ! -e /opt/gabineteflow ]] || {
    echo 'Este teste exige um contentor descartável sem instalação existente.' >&2
    exit 1
}
base=/opt/gabineteflow
mkdir -p "$base/deploy/vps/secrets" "$base/deploy/vps/.local" "$base/.releases" /tmp/mock-bin /tmp/release/deploy/vps
printf 'DOMAIN=review.invalid\n' > "$base/deploy/vps/.env"
printf preserved > "$base/deploy/vps/secrets/admin-tls.pfx"
cat > /tmp/release/deploy/vps/atualizar.sh <<'INSTALL'
#!/usr/bin/env bash
set -Eeuo pipefail
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
[[ -L $directory/.env && -L $directory/secrets && -L $directory/.local ]]
[[ $(cat "$directory/secrets/admin-tls.pfx") == preserved ]]
[[ $DEPLOY_REVISION =~ ^[0-9a-f]{40}$ ]]
printf '%s\n' "$DEPLOY_REVISION" > "$directory/installed-revision"
INSTALL
cat > /tmp/mock-bin/curl <<'CURL'
#!/usr/bin/env bash
printf '{"status":"alive","revision":"%s"}' "${MOCK_BAD_REVISION:-$DEPLOY_REVISION}"
CURL
chmod +x /tmp/mock-bin/curl
export PATH="/tmp/mock-bin:$PATH"
first=0000000000000000000000000000000000000001
second=0000000000000000000000000000000000000002
tar -czf "$base/.releases/$first.tar.gz" -C /tmp/release .
bash /source/deploy/vps/publicar.sh "$first"
[[ $(readlink "$base/.releases/current") == "$base/.releases/$first" ]]
[[ $(cat "$base/.releases/$first/deploy/vps/installed-revision") == "$first" ]]
tar -czf "$base/.releases/$second.tar.gz" -C /tmp/release .
if MOCK_BAD_REVISION=incorrect bash /source/deploy/vps/publicar.sh "$second"; then
    echo 'Falha: uma revisão HTTP incorreta foi aceite.' >&2
    exit 1
fi
[[ $(readlink "$base/.releases/current") == "$base/.releases/$first" ]]
if bash /source/deploy/vps/publicar.sh "$first"; then
    echo 'Falha: uma pasta de revisão existente foi reutilizada.' >&2
    exit 1
fi
# Old releases are pruned to RELEASE_KEEP; the current one and unrelated entries stay.
mkdir -p "$base/.releases/notes"
for n in 3 4 5 6; do
    revision=$(printf '%040d' "$n")
    tar -czf "$base/.releases/$revision.tar.gz" -C /tmp/release .
    sleep 1
    RELEASE_KEEP=2 bash /source/deploy/vps/publicar.sh "$revision"
done
mapfile -t kept < <(find "$base/.releases" -mindepth 1 -maxdepth 1 -type d -name '0*' -printf '%f
' | sort)
[[ ${kept[*]} == "$(printf '%040d' 5) $(printf '%040d' 6)" ]] || {
    echo "Falha: releases mantidas inesperadas: ${kept[*]}" >&2
    exit 1
}
[[ ! -e $base/.releases/$first.tar.gz && -f $base/.releases/$(printf '%040d' 6).tar.gz ]]
[[ -d $base/.releases/notes && $(readlink "$base/.releases/current") == "$base/.releases/$(printf '%040d' 6)" ]]
echo 'Publicador: sucesso, revisão incorreta, repetição de pasta e retenção de releases verificados.'
