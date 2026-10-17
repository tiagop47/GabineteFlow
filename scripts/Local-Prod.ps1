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
    & docker compose --project-name gabineteflow-local-prod --env-file $envFile -f $composeFile @args
    if ($LASTEXITCODE -ne 0) { throw 'Falhou o comando Docker Compose. Consulte o erro acima.' }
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
            Logs { Compose logs --tail 100 app proxy postgres }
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
            "CLINIC_ID=$([guid]::NewGuid())"
            "POSTGRES_PASSWORD=$(New-Secret)"
            "DATA_PROTECTION_PASSWORD=$dpPassword"
            "ADMIN_PASSWORD=Gf!$(New-Secret)A9"
        )
        [IO.File]::WriteAllLines($envFile, $lines, [Text.UTF8Encoding]::new($false))
    }
    if (-not (Test-Path (Join-Path $directory 'data-protection.pfx'))) { throw 'Falta o certificado Data Protection. Restaure-o da mesma instalacao; conserve o .env e os volumes.' }
    if ($XdProfile) {
        # Optional private JSON profile in XdOptions format. Never modify the XD server.
        $xd = Get-Content -LiteralPath $XdProfile -Raw | ConvertFrom-Json
        if (-not $xd.ConnectionString -or $null -eq $xd.CustomerEntityType -or [guid]$xd.ConnectionId -eq [guid]::Empty) { throw 'O perfil XD precisa de ConnectionString, ConnectionId e CustomerEntityType.' }
        if ($xd.ConnectionString -match "['`r`n]") { throw 'O perfil XD contem caracteres nao suportados pelo ficheiro .env local.' }
        $lines = @(Get-Content $envFile | Where-Object { $_ -notmatch '^XD_' }) + @(
            "XD_CONNECTION_ID=$($xd.ConnectionId)"
            "XD_CUSTOMER_TYPE=$($xd.CustomerEntityType)"
            "XD_CONNECTION_STRING='$($xd.ConnectionString)'"
        )
        [IO.File]::WriteAllLines($envFile, $lines, [Text.UTF8Encoding]::new($false))
    }
    Compose config --quiet
    Compose build app
    Compose up -d --wait --wait-timeout 120 postgres
    # Stop the existing app before applying migrations; preserve all volumes.
    Compose stop proxy app
    Compose run --rm --no-deps migrate
    Compose run --rm --no-deps initialize
    Compose up -d app proxy
    $ready = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        # Accept only this local test endpoint's Caddy internal certificate.
        & curl.exe --insecure --fail --silent --max-time 3 https://localhost:8443/health/live *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 2
    }
    if (-not $ready) { Compose logs --tail 60 app proxy; throw 'A stack arrancou mas ainda nao esta pronta. Consulte os logs.' }
    Write-Host 'Disponivel em https://localhost:8443 (HTTPS local; certificado interno do Caddy).'
    Write-Host 'Utilizador inicial: admin. Password inicial em .local/local-prod/.env; as contas existentes sao conservadas.'
    Write-Host 'Para confiar no HTTPS, siga deploy/local/README.md. Os contentores continuam ativos ao fechar esta consola.'
    if (-not $NoBrowser) { Start-Process 'https://localhost:8443' }
} catch {
    Write-Error $_
    exit 1
}
