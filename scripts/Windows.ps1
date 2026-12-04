[CmdletBinding()]
param(
    [switch]$InstallPrerequisites,
    [switch]$Rebuild,
    [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$backend = Join-Path $root 'backend'
$projectDirectory = Join-Path $backend 'src\GabineteFlow.Api'
$local = Join-Path $root '.local\windows'
$appDirectory = Join-Path $local 'app'
if (Test-Path (Join-Path $root 'app\GabineteFlow.Api.exe')) {
    $appDirectory = Join-Path $root 'app'
    $projectDirectory = $appDirectory
    $Rebuild = $false
} elseif ($InstallPrerequisites) {
    # The single installer also rebuilds source checkouts when updating.
    $Rebuild = $true
}
$executable = Join-Path $appDirectory 'GabineteFlow.Api.exe'
$url = 'https://localhost:7240'
$app = $null
$lock = $null
$savedEnvironment = @{}

function New-DesktopShortcut([string]$DesktopDirectory = [Environment]::GetFolderPath('Desktop')) {
    if (-not $DesktopDirectory -or -not (Test-Path -LiteralPath $DesktopDirectory -PathType Container)) {
        throw 'A pasta do Ambiente de Trabalho nao esta disponivel.'
    }
    $target = Join-Path $root 'scripts\Arrancar.cmd'
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw 'Nao foi encontrado o script interno de arranque.' }
    $shortcutPath = Join-Path $DesktopDirectory 'GabineteFlow.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    try {
        $shortcut.TargetPath = $target
        $shortcut.WorkingDirectory = $root
        $shortcut.Description = 'Abrir GabineteFlow'
        $shortcut.IconLocation = "$executable,0"
        $shortcut.WindowStyle = 1
        $shortcut.Save()
    } finally {
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) | Out-Null
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null
    }
    return $shortcutPath
}

function Refresh-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' +
        [Environment]::GetEnvironmentVariable('Path', 'User')
}

function Install-Package([string]$Id, [string]$Version = '') {
    if (-not $InstallPrerequisites) {
        throw "Falta um pre-requisito ($Id). Execute Instalar.cmd."
    }
    if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) {
        throw 'Instale o App Installer da Microsoft Store para disponibilizar winget e volte a executar Instalar.cmd.'
    }
    Write-Host "A instalar $Id. O Windows pode pedir autorizacao; o Docker pode exigir reinicio."
    $installArguments = @('install', '--id', $Id, '--exact', '--source', 'winget', '--accept-package-agreements', '--accept-source-agreements')
    if ($Version) { $installArguments += @('--version', $Version) }
    & winget.exe @installArguments
    if ($LASTEXITCODE -ne 0) {
        throw "A instalacao de $Id nao terminou. Se foi pedido um reinicio, reinicie e execute Instalar.cmd novamente."
    }
    Refresh-Path
}

function Test-Sdk {
    if (-not (Get-Command dotnet.exe -ErrorAction SilentlyContinue)) { return $false }
    Push-Location $backend
    try {
        $version = & dotnet.exe --version 2>$null
        return ($LASTEXITCODE -eq 0 -and "$version" -match '^10\.')
    } catch { return $false }
    finally { Pop-Location }
}

function Test-Node {
    if (-not (Get-Command node.exe -ErrorAction SilentlyContinue)) { return $false }
    $version = & node.exe -p 'process.versions.node'
    if ($LASTEXITCODE -ne 0) { return $false }
    $v = [version]$version
    return ($v.Major -ge 24 -or ($v.Major -eq 22 -and $v.Minor -ge 12) -or ($v.Major -eq 20 -and $v.Minor -ge 19))
}

try {
    New-Item -ItemType Directory -Path $local -Force | Out-Null
    try {
        $lock = [IO.File]::Open((Join-Path $local 'launcher.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    } catch { throw 'Ja existe um instalador ou uma sessao do GabineteFlow aberta nesta pasta.' }

    if (-not (Get-Command docker.exe -ErrorAction SilentlyContinue)) { Install-Package 'Docker.DockerDesktop' }
    if (-not (Get-Command docker.exe -ErrorAction SilentlyContinue)) { throw 'Reinicie o Windows apos instalar Docker Desktop e execute Instalar.cmd novamente.' }

    & docker.exe info --format '{{.OSType}}' *> $null
    if ($LASTEXITCODE -ne 0) {
        $desktop = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
        if (Test-Path -LiteralPath $desktop) { Start-Process -FilePath $desktop -WindowStyle Hidden }
        Write-Host 'A aguardar Docker Desktop (ate 2 minutos). No primeiro uso, conclua a configuracao na aplicacao Docker.'
        $deadline = [DateTime]::UtcNow.AddMinutes(2)
        do {
            Start-Sleep -Seconds 3
            & docker.exe info --format '{{.OSType}}' *> $null
            $dockerReady = $LASTEXITCODE -eq 0
        } until ($dockerReady -or [DateTime]::UtcNow -ge $deadline)
        if (-not $dockerReady) { throw 'Docker indisponivel. Abra Docker Desktop, ative WSL 2/virtualizacao se solicitado e volte a executar este script.' }
    }
    $dockerOs = & docker.exe info --format '{{.OSType}}'
    if ($LASTEXITCODE -ne 0 -or $dockerOs -ne 'linux') { throw 'Selecione Linux containers no Docker Desktop.' }
    & docker.exe compose version
    if ($LASTEXITCODE -ne 0) { throw 'Docker Compose indisponivel. Atualize Docker Desktop.' }

    $envFile = Join-Path $root '.env'
    if (-not (Test-Path -LiteralPath $envFile)) {
        $password = 'Gf!' + [guid]::NewGuid().ToString('N') + '9a'
        [IO.File]::WriteAllText($envFile, "POSTGRES_PASSWORD=$password`n", [Text.UTF8Encoding]::new($false))
        $password = $null
    }

    if ($Rebuild -or -not (Test-Path -LiteralPath $executable) -or
        -not (Test-Path -LiteralPath (Join-Path $appDirectory 'coreclr.dll')) -or
        -not (Test-Path -LiteralPath (Join-Path $projectDirectory 'wwwroot\index.html'))) {
        if (-not (Test-Path (Join-Path $backend 'global.json'))) { throw 'Pacote incompleto. Extraia novamente o ZIP self-contained.' }
        if (-not (Test-Sdk)) {
            $sdkVersion = (Get-Content (Join-Path $backend 'global.json') -Raw | ConvertFrom-Json).sdk.version
            Install-Package 'Microsoft.DotNet.SDK.10' $sdkVersion
        }
        if (-not (Test-Sdk)) { throw 'O SDK exigido em backend/global.json nao esta disponivel.' }
        if (-not (Test-Node)) { Install-Package 'OpenJS.NodeJS.LTS' }
        if (-not (Test-Node)) { throw 'Node.js incompativel. Instale Node.js LTS e reabra Instalar.cmd.' }
        Push-Location (Join-Path $root 'frontend')
        try {
            Write-Host 'A instalar e compilar a interface...'
            & npm.cmd ci --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw 'Falhou npm ci. Verifique a ligacao a Internet e volte a tentar.' }
            & npm.cmd run publish:api
            if ($LASTEXITCODE -ne 0) { throw 'Falhou a compilacao da interface.' }
        } finally { Pop-Location }
        Push-Location $backend
        try {
            Write-Host 'A preparar a aplicacao Windows...'
            # Each build gets its own intermediates, avoiding obj/bin files created
            # by Visual Studio, another account or a previous interrupted build.
            $artifactsDirectory = Join-Path $local ('build\' + [guid]::NewGuid().ToString('N'))
            Write-Host "Temporarios de compilacao: $artifactsDirectory"
            $runtime = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
            & dotnet.exe publish 'src\GabineteFlow.Api\GabineteFlow.Api.csproj' -c Release -r $runtime --self-contained true -p:UseAppHost=true --artifacts-path $artifactsDirectory -o $appDirectory --nologo -m:1 -nr:false
            if ($LASTEXITCODE -ne 0) { throw 'Falhou a publicacao .NET.' }
        } finally { Pop-Location }
    }

    . (Join-Path $PSScriptRoot 'Certificado-Local.ps1')
    $https = Get-LocalHttpsCertificate $local
    Push-Location $root
    try {
        Write-Host 'A iniciar PostgreSQL (os dados existentes sao conservados)...'
        & docker.exe compose up -d --wait --wait-timeout 120
        if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL nao arrancou. Verifique Docker, a porta 55432 e a password original do .env.' }
    } finally { Pop-Location }

    $listener = [Net.Sockets.TcpClient]::new()
    try {
        if ($listener.ConnectAsync('localhost', 7240).Wait(1000) -and $listener.Connected) {
            throw 'A porta 7240 ja esta ocupada. Feche a outra instancia antes de iniciar.'
        }
    } catch [System.Management.Automation.MethodInvocationException] {
        # Connection refused means the application port is available.
    } finally { $listener.Dispose() }

    foreach ($name in @('ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT', 'ASPNETCORE_URLS', 'ASPNETCORE_CONTENTROOT', 'Kestrel__Certificates__Default__Path', 'Kestrel__Certificates__Default__Password')) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    $env:ASPNETCORE_URLS = $url
    $env:ASPNETCORE_CONTENTROOT = $projectDirectory
    $env:Kestrel__Certificates__Default__Path = $https.Path
    $env:Kestrel__Certificates__Default__Password = $https.Password
    $stdout = Join-Path $local 'aplicacao.log'
    $stderr = Join-Path $local 'erros.log'
    $app = Start-Process -FilePath $executable -WorkingDirectory $projectDirectory -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    Write-Host 'A aguardar o arranque da aplicacao...'
    $deadline = [DateTime]::UtcNow.AddMinutes(2)
    $ready = $false
    do {
        $app.Refresh()
        if ($app.HasExited) { throw "A aplicacao terminou durante o arranque. Consulte $stdout e $stderr." }
        try {
            $response = Invoke-WebRequest "$url/health/live" -UseBasicParsing -TimeoutSec 3
            $ready = $response.StatusCode -eq 200
        } catch { Start-Sleep -Seconds 2 }
    } until ($ready -or [DateTime]::UtcNow -ge $deadline)
    if (-not $ready) { throw "Tempo de arranque excedido. Consulte $stdout e $stderr." }

    if ($InstallPrerequisites) {
        try {
            $shortcutPath = New-DesktopShortcut
            Write-Host "Atalho criado no Ambiente de Trabalho: $shortcutPath"
        } catch {
            Write-Warning "Nao foi possivel criar o atalho: $($_.Exception.Message). Execute Instalar.cmd novamente para tentar criar o atalho."
        }
    }
    Write-Host "GabineteFlow disponivel em $url" -ForegroundColor Green
    Write-Host 'Primeiro acesso: este pacote nao inclui o painel Admin nem cria contas. Sem uma empresa e um lider configurados no Admin nao e possivel entrar.'
    Write-Host 'Para uma instalacao completa, use a stack local (deploy/local) ou a VPS.'
    Write-Host "Registos: $local"
    Write-Host 'Mantenha esta janela aberta. Ctrl+C termina a aplicacao; o PostgreSQL permanece ativo.'
    if (-not $NoBrowser) { Start-Process $url }
    while (-not $app.WaitForExit(1000)) { }
    if ($app.ExitCode -ne 0) { throw "A aplicacao terminou com erro. Consulte $stdout e $stderr." }
} catch {
    Write-Host "ERRO: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
} finally {
    if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id -ErrorAction SilentlyContinue }
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
    if ($lock) { $lock.Dispose() }
}
