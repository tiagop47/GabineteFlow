param(
    [ValidateSet('Start', 'Stop', 'Logs', 'Status')][string]$Action = 'Start',
    [switch]$NoBrowser,
    [string]$XdProfile
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$directory = Join-Path $root '.local/local-prod'
$envFile = Join-Path $directory '.env'
$composeFile = Join-Path $root 'deploy/local/compose.yaml'
function Compose {
    $savedSettings = @{}
    foreach ($name in 'POSTGRES_PASSWORD', 'DATA_PROTECTION_PASSWORD', 'ADMIN_TLS_PASSWORD', 'ADMIN_PASSWORD', 'PLATFORM_ADMIN_USERNAME') {
        $savedSettings[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }
    try {
        & docker compose --project-name gabineteflow-local-prod --env-file $envFile -f $composeFile @args
        if ($LASTEXITCODE -ne 0) { throw 'Falhou o comando Docker Compose. Consulte o erro acima.' }
    } finally {
        foreach ($name in $savedSettings.Keys) { [Environment]::SetEnvironmentVariable($name, $savedSettings[$name], 'Process') }
    }
}
function New-Secret {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return ([BitConverter]::ToString($bytes)).Replace('-', '').ToLowerInvariant()
}
try {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Instale e abra o Docker Desktop.' }
    & docker info --format '{{.OSType}}'
    if ($LASTEXITCODE -ne 0) { throw 'Sem acesso ao motor Docker. Abra o Docker Desktop e execute este script numa consola do seu utilizador.' }
    if ($Action -ne 'Start') {
        if (-not (Test-Path $envFile)) { throw 'Esta stack ainda nao foi preparada. Execute primeiro sem -Action.' }
        switch ($Action) {
            Stop { Compose stop }
            Logs { Compose logs --tail 100 app admin proxy postgres }
            Status { Compose ps }
        }
        exit 0
    }
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    if (-not (Test-Path $envFile)) {
        $dpPassword = New-Secret
        $rsa = [Security.Cryptography.RSACng]::new(3072)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                'CN=GabineteFlow Local Data Protection', $rsa,
                [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddYears(10))
            try {
                [IO.File]::WriteAllBytes((Join-Path $directory 'data-protection.pfx'), $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $dpPassword))
            } finally { $certificate.Dispose() }
        } finally { $rsa.Dispose() }
        $lines = @(
                        "POSTGRES_PASSWORD=$(New-Secret)"
            "DATA_PROTECTION_PASSWORD=$dpPassword"
            "ADMIN_PASSWORD=Gf!$(New-Secret)A9"
        )
        [IO.File]::WriteAllLines($envFile, $lines, [Text.UTF8Encoding]::new($false))
    }
    if (-not (Test-Path (Join-Path $directory 'data-protection.pfx'))) { throw 'Falta o certificado Data Protection. Restaure-o da mesma instalacao; conserve o .env e os volumes.' }
    if ($XdProfile) { throw 'Configure a ligacao XD no painel Admin desta instalacao.' }
    $settings = @{}
    Get-Content $envFile | ForEach-Object { if ($_ -match '^([A-Za-z_]+)=(.*)$') { $settings[$matches[1]] = $matches[2].Trim("'") } }
    if ($settings.ContainsKey('CLINIC_ID')) { throw 'Esta stack antiga de gabinete unico exige migracao explicita. Conserve a configuracao, certificado e volumes; nao recrie nem apague dados para continuar.' }
    if (-not $settings['ADMIN_TLS_PASSWORD']) {
        $settings['ADMIN_TLS_PASSWORD'] = New-Secret
        [IO.File]::AppendAllLines($envFile, [string[]]@("ADMIN_TLS_PASSWORD=$($settings['ADMIN_TLS_PASSWORD'])"), [Text.UTF8Encoding]::new($false))
    }
    $adminPfx = Join-Path $directory 'admin-tls.pfx'
    if (-not (Test-Path $adminPfx)) {
        $rsa = [Security.Cryptography.RSA]::Create(3072)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
            $san.AddDnsName('localhost'); $san.AddIpAddress([Net.IPAddress]::Loopback)
            $request.CertificateExtensions.Add($san.Build())
            $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddYears(2))
            try {
                [IO.File]::WriteAllBytes($adminPfx, $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $settings['ADMIN_TLS_PASSWORD']))
                [IO.File]::WriteAllBytes((Join-Path $directory 'admin-tls.crt'), $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
            } finally { $certificate.Dispose() }
        } finally { $rsa.Dispose() }
    }
    Compose config --quiet
    Compose build app admin
    Compose up -d --wait --wait-timeout 120 postgres
    # Stop the existing app before applying migrations; preserve all volumes.
    Compose stop proxy app admin
    Compose run --rm --no-deps migrate
    Compose run --rm --no-deps admin-migrate
    $savedHash = $env:PLATFORM_ADMIN_PASSWORD_HASH
    try {
        $adminImage = (Compose config --images admin | Where-Object { $_ -like '*admin*' } | Select-Object -First 1); $hash = $settings['ADMIN_PASSWORD'] | docker run --rm -i --network none $adminImage --hash-admin-password
        $env:PLATFORM_ADMIN_PASSWORD_HASH = ($hash | Select-Object -Last 1).Trim()
        Compose run --rm --no-deps admin-provision
    } finally { $env:PLATFORM_ADMIN_PASSWORD_HASH = $savedHash }
    Compose up -d app admin proxy
    $ready = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        # Accept only this local test endpoint's Caddy internal certificate.
        & curl.exe --insecure --fail --silent --max-time 3 https://localhost:8443/health/live *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 2
    }
    if (-not $ready) { Compose logs --tail 60 app proxy; throw 'A stack arrancou mas ainda nao esta pronta. Consulte os logs.' }
    Write-Host 'Disponivel em https://localhost:8443 (HTTPS local; certificado interno do Caddy).'
    Write-Host 'Configure a empresa e o lider no painel https://localhost:7242. Conta inicial do painel: admin; password ADMIN_PASSWORD em .local/local-prod/.env. Contas existentes conservadas.'
    Write-Host 'Para confiar no HTTPS, siga deploy/local/README.md. Os contentores continuam ativos ao fechar esta consola.'
    if (-not $NoBrowser) { Start-Process 'https://localhost:8443' }
} catch {
    Write-Error $_
    exit 1
}
