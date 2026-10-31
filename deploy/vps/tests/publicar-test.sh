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
echo 'Publicador: sucesso, revisão incorreta e repetição de pasta verificados.'
