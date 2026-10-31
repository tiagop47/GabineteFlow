#!/usr/bin/env bash
# Real Production Admin with disposable PostgreSQL, shared encrypted keys and browser cookies.
# Requires Docker, .NET SDK, OpenSSL and frontend Playwright dependencies/browser.
set -Eeuo pipefail
export MSYS_NO_PATHCONV=1
host_path() { (cd -- "$1" && { pwd -W 2>/dev/null || pwd; }); }
root=$(host_path "$(dirname -- "${BASH_SOURCE[0]}")/../../..")
run=gfadmin$RANDOM-$$
mkdir -p "$root/.local/deployment-tests"
work=$(host_path "$(mktemp -d "$root/.local/deployment-tests/admin.XXXXXX")")
image=${GF_ADMIN_TEST_IMAGE:-gabineteflow-admin:deployment-test}
cleanup() {
    docker rm -fv "$run-admin" "$run-pg" >/dev/null 2>&1 || true
    docker network rm "$run" >/dev/null 2>&1 || true
    [[ $work == "$root/.local/deployment-tests/admin."* ]] && rm -rf -- "$work"
}
trap cleanup EXIT
trap 'docker logs "$run-admin" 2>&1 | tail -30' ERR
mkdir -p "$work/keys" "$work/config"
chmod 777 "$work/keys"
if [[ -z ${GF_ADMIN_TEST_IMAGE:-} ]]; then docker build -q -f "$root/Dockerfile.admin" -t "$image" "$root"; fi
dotnet publish "$root/backend/Tests/Deployment.Probe/Deployment.Probe.csproj" -c Release \
    --artifacts-path "$work/artifacts" -o "$work/probe" --nologo >/dev/null
GF_DEPLOYMENT_TEST=1 dotnet "$work/probe/Deployment.Probe.dll" schema "$work"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=localhost' \
    -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1,IP:::1' -addext 'extendedKeyUsage=serverAuth' \
    -keyout "$work/key.pem" -out "$work/config/admin-tls.crt" 2>/dev/null
openssl pkcs12 -export -out "$work/config/admin-tls.pfx" -inkey "$work/key.pem" \
    -in "$work/config/admin-tls.crt" -passout pass:disposable
# Disposable certificates only; production TLS and Data Protection use separate certificates.
cp "$work/config/admin-tls.pfx" "$work/config/data-protection.pfx"
chmod 644 "$work/config/"*
docker network create "$run" >/dev/null
docker run -d --name "$run-pg" --network "$run" -p 127.0.0.1::5432 \
    -e POSTGRES_USER=gabineteflow -e POSTGRES_PASSWORD=pw -e POSTGRES_DB=gabineteflow postgres:18 >/dev/null
for _ in $(seq 60); do docker exec "$run-pg" pg_isready -U gabineteflow >/dev/null 2>&1 && break; sleep 1; done
sleep 2
docker exec -i "$run-pg" psql -X -q -v ON_ERROR_STOP=1 -U gabineteflow -d gabineteflow < "$work/operational.sql" >/dev/null
admin_env=(
    -e ASPNETCORE_ENVIRONMENT=Production -e 'AllowedHosts=localhost;127.0.0.1;[::1]'
    -e "ConnectionStrings__Admin=Host=$run-pg;Database=gabineteflow;Username=gabineteflow;Password=pw"
    -e DataProtection__Path=/data/keys -e IntegrationSecrets__Path=/data/keys/integrations
    -e DataProtection__CertificatePath=/config/data-protection.pfx -e DataProtection__CertificatePassword=disposable
    -e Kestrel__Endpoints__Http__Url=http://127.0.0.1:8080 -e Kestrel__Endpoints__Https__Url=https://+:8443
    -e Kestrel__Certificates__Default__Path=/config/admin-tls.pfx -e Kestrel__Certificates__Default__Password=disposable
    -e Setup__InitializeOnStart=false -e Communications__Delivery__Mode=Off
    -v "$work/config:/config:ro" -v "$work/keys:/data/keys"
)
docker run --rm --network "$run" "${admin_env[@]}" "$image" --migrate
export PlatformOwner__Username=backup-admin
export PlatformOwner__PasswordHash
PlatformOwner__PasswordHash=$(printf '%s\n' 'DisposableAdmin123!' | docker run --rm -i --network none "$image" --hash-admin-password)
docker run --rm --network "$run" "${admin_env[@]}" -e PlatformOwner__Username -e PlatformOwner__PasswordHash \
    "$image" --provision-admin | grep -F 'Administrator created.'
port=$(docker port "$run-pg" 5432/tcp | sed 's/.*://')
probe() {
    GF_DEPLOYMENT_TEST=1 ASPNETCORE_ENVIRONMENT=Production \
    ConnectionStrings__Admin="Host=127.0.0.1;Port=$port;Database=gabineteflow;Username=gabineteflow;Password=pw" \
    IntegrationSecrets__Path="$work/keys/integrations" \
    DataProtection__CertificatePath="$work/config/data-protection.pfx" \
    DataProtection__CertificatePassword=disposable \
        dotnet "$work/probe/Deployment.Probe.dll" "$1" "$work/manifest.json"
}
probe seed
PlatformOwner__PasswordHash=$(printf '%s\n' 'DifferentAdmin123!' | docker run --rm -i --network none "$image" --hash-admin-password)
docker run --rm --network "$run" "${admin_env[@]}" -e PlatformOwner__Username -e PlatformOwner__PasswordHash \
    "$image" --provision-admin | grep -F 'Administrator already exists; credentials unchanged.'
unset PlatformOwner__Username PlatformOwner__PasswordHash
chmod -R a+rX "$work/keys"
docker run -d --name "$run-admin" --network "$run" -p 127.0.0.1::8443 "${admin_env[@]}" "$image" >/dev/null
binding=$(docker inspect --format '{{(index (index .HostConfig.PortBindings "8443/tcp") 0).HostIp}}' "$run-admin")
[[ $binding == 127.0.0.1 ]] || { echo 'Admin publicado fora de loopback.'; exit 1; }
admin_port=$(docker port "$run-admin" 8443/tcp | sed 's/.*://')
origin="https://localhost:$admin_port"
ready() {
    for _ in $(seq 30); do curl --fail --silent --max-time 2 --cacert "$work/config/admin-tls.crt" "$origin/health/live" >/dev/null && return; sleep 1; done
    return 1
}
ready
node "$root/deploy/vps/tests/admin-browser-test.cjs" "$origin" "$work" login
probe verify
docker restart "$run-admin" >/dev/null
# Docker may allocate a different ephemeral host port after restart; production uses a fixed port.
admin_port=$(docker port "$run-admin" 8443/tcp | sed 's/.*://')
origin="https://localhost:$admin_port"
ready
node "$root/deploy/vps/tests/admin-browser-test.cjs" "$origin" "$work" restart
echo 'Admin Production: HTTPS, assets, cookies, integracoes, isolamento de porta e reinicio verificados.'
