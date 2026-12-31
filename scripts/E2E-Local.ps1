[CmdletBinding()]
param(
    [switch]$Keep,
    [string]$Grep = '',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$runId = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$pgContainer = "gf-e2e-pg-$runId"
$artifactsDir = Join-Path $root '.local\e2e-build'
$workDir = Join-Path $root ".local\ui-e1\runs\$runId"
$apiProjectDir = Join-Path $root 'backend\src\Hosts\GabineteFlow.Api'
$adminProjectDir = Join-Path $root 'backend\src\Hosts\GabineteFlow.Admin.Api'
$frontendDir = Join-Path $root 'frontend'
$apiUrl = 'https://localhost:7247'

$savedEnvironment = @{}
$envNames = @(
    'POSTGRES_PASSWORD',
    'ASPNETCORE_ENVIRONMENT',
    'DOTNET_ENVIRONMENT',
    'ASPNETCORE_URLS',
    'ASPNETCORE_CONTENTROOT',
    'AllowedHosts',
    'ConnectionStrings__Clinic',
    'ConnectionStrings__Admin',
    'ConnectionStrings__Entitlements',
    'DataProtection__Path',
    'IntegrationSecrets__Path',
    'DataProtection__CertificatePath',
    'DataProtection__CertificatePassword',
    'Kestrel__Certificates__Default__Path',
    'Kestrel__Certificates__Default__Password',
    'Kestrel__Endpoints__Http__Url',
    'Kestrel__Endpoints__Https__Url',
    'Setup__InitializeOnStart',
    'Communications__Delivery__Mode',
    'PlatformOwner__Username',
    'PlatformOwner__PasswordHash',
    'GF_E2E_URL',
    'GF_E2E_USER',
    'GF_E2E_PASSWORD',
    'GF_RESPONSIVE_DIR',
    'GF_E2E_ADMIN_URL',
    'GF_E2E_ADMIN_USER',
    'GF_E2E_ADMIN_PASSWORD',
    'DOTNET_PROCESSOR_COUNT',
    'MSBUILDDISABLENODEREUSE'
)
foreach ($name in $envNames) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

$containerStarted = $false
$adminProcess = $null
$apiProcess = $null
$playwrightExit = 1

function Invoke-Native {
    param([string]$Command, [string[]]$Arguments)
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $Command @Arguments
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    if ($code -ne 0) {
        throw "Falhou: $Command $($Arguments -join ' ') (codigo $code)."
    }
}

function Test-PortInUse([int]$Port) {
    $client = [Net.Sockets.TcpClient]::new()
    try {
        if ($client.ConnectAsync('127.0.0.1', $Port).Wait(400) -and $client.Connected) {
            return $true
        }
        return $false
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Get-FreeLoopbackPort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try {
        return ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    }
    finally {
        $listener.Stop()
    }
}

function New-DisposableCertificate([string]$PfxPath, [string]$Password) {
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    try {
        $req = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=localhost',
            $rsa,
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1
        )
        $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $san.AddDnsName('localhost')
        $san.AddIpAddress([Net.IPAddress]::Loopback)
        $san.AddIpAddress([Net.IPAddress]::IPv6Loopback)
        $req.CertificateExtensions.Add($san.Build())
        $cert = $req.CreateSelfSigned(
            [DateTimeOffset]::UtcNow.AddMinutes(-5),
            [DateTimeOffset]::UtcNow.AddDays(2)
        )
        try {
            $bytes = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $Password)
            [IO.File]::WriteAllBytes($PfxPath, $bytes)
        }
        finally {
            $cert.Dispose()
        }
    }
    finally {
        $rsa.Dispose()
    }
}

function New-E2EPassword([string]$Prefix) {
    $bytes = New-Object byte[] 18
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return "$Prefix-$([BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant())-Aa9"
}

function Wait-HttpLive([string]$Url, [System.Diagnostics.Process]$Process, [string]$Name, [string]$OutLog, [string]$ErrLog) {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $Process.Refresh()
        if ($Process.HasExited) {
            $errText = if (Test-Path $ErrLog) { (Get-Content $ErrLog -Tail 30) -join "`n" } else { '' }
            $outText = if (Test-Path $OutLog) { (Get-Content $OutLog -Tail 30) -join "`n" } else { '' }
            throw "$Name terminou durante o arranque (codigo $($Process.ExitCode)).`n$outText`n$errText"
        }
        & curl.exe --insecure --fail --silent --max-time 2 "$Url/health/live" *> $null
        if ($LASTEXITCODE -eq 0) {
            return
        }
        Start-Sleep -Milliseconds 500
    }
    $errTail = if (Test-Path $ErrLog) { (Get-Content $ErrLog -Tail 30) -join "`n" } else { '' }
    $outTail = if (Test-Path $OutLog) { (Get-Content $OutLog -Tail 30) -join "`n" } else { '' }
    throw "Tempo esgotado a aguardar $Name em $Url/health/live.`n$outTail`n$errTail"
}

try {
    # Never inherit a host POSTGRES_PASSWORD from another project on the Windows machine.
    [Environment]::SetEnvironmentVariable('POSTGRES_PASSWORD', $null, 'Process')
    $env:DOTNET_PROCESSOR_COUNT = '2'
    $env:MSBUILDDISABLENODEREUSE = '1'

    if (Test-PortInUse 7247) {
        throw 'A porta 7247 ja esta ocupada. Termine a instancia de testes anterior antes de executar E2E-Local.ps1.'
    }

    Invoke-Native 'docker' @('info', '--format', '{{.OSType}}')

    $apiDll = Join-Path $artifactsDir 'bin\GabineteFlow.Api\debug\GabineteFlow.Api.dll'
    $adminDll = Join-Path $artifactsDir 'bin\GabineteFlow.Admin.Api\debug\GabineteFlow.Admin.Api.dll'
    $wwwrootIndex = Join-Path $apiProjectDir 'wwwroot\index.html'

    if (-not $SkipBuild -or -not (Test-Path $apiDll) -or -not (Test-Path $adminDll) -or -not (Test-Path $wwwrootIndex)) {
        Write-Host '1/6 A compilar frontend (publish:api) e backend (--artifacts-path .local/e2e-build)...'
        Push-Location $frontendDir
        try {
            Invoke-Native 'npm.cmd' @('run', 'publish:api')
        }
        finally {
            Pop-Location
        }
        Invoke-Native 'dotnet' @(
            'build', (Join-Path $apiProjectDir 'GabineteFlow.Api.csproj'),
            '--artifacts-path', $artifactsDir, '--disable-build-servers', '-m:1', '--nologo'
        )
        Invoke-Native 'dotnet' @(
            'build', (Join-Path $adminProjectDir 'GabineteFlow.Admin.Api.csproj'),
            '--artifacts-path', $artifactsDir, '--disable-build-servers', '-m:1', '--nologo'
        )
    }
    else {
        Write-Host '1/6 Compilacao ignorada (-SkipBuild); a reutilizar artefactos existentes.'
    }

    New-Item -ItemType Directory -Path (Join-Path $workDir 'keys\integrations') -Force | Out-Null
    $certPassword = 'Cert!' + [Guid]::NewGuid().ToString('N') + '9aA'
    $pfxPath = Join-Path $workDir 'localhost.pfx'
    New-DisposableCertificate -PfxPath $pfxPath -Password $certPassword

    $pgPassword = 'GfPg!' + [Guid]::NewGuid().ToString('N') + '742A'
    Write-Host "2/6 A iniciar PostgreSQL 18 descartavel ($pgContainer)..."
    $containerStarted = $true
    Invoke-Native 'docker' @(
        'run', '-d', '--name', $pgContainer,
        '-p', '127.0.0.1::5432',
        '-e', 'POSTGRES_USER=gabineteflow',
        '-e', "POSTGRES_PASSWORD=$pgPassword",
        '-e', 'POSTGRES_DB=gabineteflow',
        'postgres:18'
    )

    $pgReady = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $pgContainer pg_isready -U gabineteflow -d gabineteflow *> $null
        if ($LASTEXITCODE -eq 0) {
            $pgReady = $true
            break
        }
        Start-Sleep -Seconds 1
    }
    if (-not $pgReady) {
        throw 'O contentor PostgreSQL 18 descartavel nao ficou pronto.'
    }

    $published = & docker port $pgContainer '5432/tcp'
    if ($LASTEXITCODE -ne 0 -or $published -notmatch '^127\.0\.0\.1:(\d+)\s*$') {
        throw "Nao foi possivel obter a porta do PostgreSQL descartavel ($published)."
    }
    $pgPort = $Matches[1]
    $connectionString = "Host=127.0.0.1;Port=$pgPort;Database=gabineteflow;Username=gabineteflow;Password=$pgPassword;Include Error Detail=false"

    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:AllowedHosts = 'localhost;127.0.0.1;[::1]'
    $env:ConnectionStrings__Clinic = $connectionString
    $env:ConnectionStrings__Admin = $connectionString
    $env:ConnectionStrings__Entitlements = $connectionString
    $env:DataProtection__Path = (Join-Path $workDir 'keys')
    $env:IntegrationSecrets__Path = (Join-Path $workDir 'keys\integrations')
    $env:DataProtection__CertificatePath = $pfxPath
    $env:DataProtection__CertificatePassword = $certPassword
    $env:Kestrel__Certificates__Default__Path = $pfxPath
    $env:Kestrel__Certificates__Default__Password = $certPassword
    $env:Setup__InitializeOnStart = 'false'
    $env:Communications__Delivery__Mode = 'Off'

    # Confirm offline that SMS and email delivery are disabled before running migrations or starting servers.
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $commCheck = & dotnet $apiDll --check-communications 2>&1
        $commExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    $commText = ($commCheck | Out-String)
    if ($commExit -ne 2 -or $commText -notmatch 'Modo de envio:\s*Off' -or $commText -notmatch 'sms:\s*bloqueado' -or $commText -notmatch 'email:\s*bloqueado') {
        throw "Verificacao de seguranca das comunicacoes falhou (exit $commExit):`n$commText"
    }

    Write-Host "3/6 A aplicar migrations na base descartavel (127.0.0.1:$pgPort)..."
    $env:ASPNETCORE_CONTENTROOT = $apiProjectDir
    Invoke-Native 'dotnet' @($apiDll, '--migrate')
    $env:ASPNETCORE_CONTENTROOT = $adminProjectDir
    Invoke-Native 'dotnet' @($adminDll, '--migrate')
    $env:ASPNETCORE_CONTENTROOT = $apiProjectDir
    Invoke-Native 'dotnet' @($apiDll, '--check-migrations')

    Write-Host '4/6 A provisionar empresa e lider pelo caminho oficial do Admin...'
    $adminUser = 'e2e-admin'
    $adminPassword = New-E2EPassword 'GfAdmin'
    $hashLines = $adminPassword | & dotnet $adminDll --hash-admin-password
    if ($LASTEXITCODE -ne 0) {
        throw 'Falhou a geracao de hash da password do administrador.'
    }
    $env:PlatformOwner__Username = $adminUser
    $env:PlatformOwner__PasswordHash = ($hashLines | Select-Object -Last 1).Trim()
    $env:ASPNETCORE_CONTENTROOT = $adminProjectDir
    Invoke-Native 'dotnet' @($adminDll, '--provision-admin')
    [Environment]::SetEnvironmentVariable('PlatformOwner__Username', $null, 'Process')
    [Environment]::SetEnvironmentVariable('PlatformOwner__PasswordHash', $null, 'Process')

    $adminHttpPort = Get-FreeLoopbackPort
    $adminPort = Get-FreeLoopbackPort
    while ($adminPort -eq $adminHttpPort) {
        $adminPort = Get-FreeLoopbackPort
    }
    $adminUrl = "https://localhost:$adminPort"
    $adminOut = Join-Path $workDir 'admin.out.log'
    $adminErr = Join-Path $workDir 'admin.err.log'
    $env:ASPNETCORE_CONTENTROOT = $adminProjectDir
    $env:ASPNETCORE_URLS = $adminUrl
    $env:Kestrel__Endpoints__Http__Url = "http://127.0.0.1:$adminHttpPort"
    $env:Kestrel__Endpoints__Https__Url = $adminUrl
    $adminProcess = Start-Process -FilePath 'dotnet' -ArgumentList @($adminDll) -WorkingDirectory $adminProjectDir -WindowStyle Hidden -PassThru -RedirectStandardOutput $adminOut -RedirectStandardError $adminErr
    [Environment]::SetEnvironmentVariable('Kestrel__Endpoints__Http__Url', $null, 'Process')
    [Environment]::SetEnvironmentVariable('Kestrel__Endpoints__Https__Url', $null, 'Process')

    $apiOut = Join-Path $workDir 'api.out.log'
    $apiErr = Join-Path $workDir 'api.err.log'
    $env:ASPNETCORE_CONTENTROOT = $apiProjectDir
    $env:ASPNETCORE_URLS = $apiUrl
    Write-Host "5/6 A arrancar API em $apiUrl..."
    $apiProcess = Start-Process -FilePath 'dotnet' -ArgumentList @($apiDll) -WorkingDirectory $apiProjectDir -WindowStyle Hidden -PassThru -RedirectStandardOutput $apiOut -RedirectStandardError $apiErr

    Wait-HttpLive -Url $adminUrl -Process $adminProcess -Name 'GabineteFlow.Admin.Api' -OutLog $adminOut -ErrLog $adminErr
    Wait-HttpLive -Url $apiUrl -Process $apiProcess -Name 'GabineteFlow.Api' -OutLog $apiOut -ErrLog $apiErr

    $leaderUser = 'lider.e2e'
    $leaderPassword = New-E2EPassword 'GfLeader'
    $env:GF_E2E_ADMIN_URL = $adminUrl
    $env:GF_E2E_ADMIN_USER = $adminUser
    $env:GF_E2E_ADMIN_PASSWORD = $adminPassword
    $env:GF_E2E_URL = $apiUrl
    $env:GF_E2E_USER = $leaderUser
    $env:GF_E2E_PASSWORD = $leaderPassword
    if (-not $env:GF_RESPONSIVE_DIR) {
        $env:GF_RESPONSIVE_DIR = (Join-Path $root '.local\ui-e1\responsive')
    }

    Invoke-Native 'node' @((Join-Path $PSScriptRoot 'e2e\provision.cjs'))

    # Stop the temporary Admin host as soon as provisioning completes.
    [Environment]::SetEnvironmentVariable('GF_E2E_ADMIN_URL', $null, 'Process')
    [Environment]::SetEnvironmentVariable('GF_E2E_ADMIN_USER', $null, 'Process')
    [Environment]::SetEnvironmentVariable('GF_E2E_ADMIN_PASSWORD', $null, 'Process')
    if ($adminProcess -and -not $adminProcess.HasExited) {
        Stop-Process -Id $adminProcess.Id -Force -ErrorAction SilentlyContinue
        $adminProcess.WaitForExit(5000) | Out-Null
    }

    Write-Host '6/6 A executar Playwright E2E...'
    Push-Location $frontendDir
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $pwArgs = @('playwright', 'test')
        if ($Grep) {
            $pwArgs += @('--grep', $Grep)
        }
        & npx.cmd @pwArgs
        $playwrightExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
        Pop-Location
    }
}
finally {
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($adminProcess -and -not $adminProcess.HasExited) {
            Stop-Process -Id $adminProcess.Id -Force -ErrorAction SilentlyContinue
            $adminProcess.WaitForExit(5000) | Out-Null
        }
        if (-not $Keep) {
            if ($apiProcess -and -not $apiProcess.HasExited) {
                Stop-Process -Id $apiProcess.Id -Force -ErrorAction SilentlyContinue
                $apiProcess.WaitForExit(5000) | Out-Null
            }
            if ($containerStarted) {
                & docker rm -fv $pgContainer *> $null
            }
            if (Test-Path $workDir) {
                Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        else {
            Write-Host "Stack mantida (-Keep): contentor=$pgContainer (porta $pgPort), API PID=$($apiProcess.Id) em $apiUrl, pasta=$workDir" -ForegroundColor Yellow
        }
    }
    finally {
        foreach ($name in $savedEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
        }
        $ErrorActionPreference = $previousPreference
    }
}

exit $playwrightExit
