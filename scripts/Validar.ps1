[CmdletBinding()]
param([switch]$RequireClean)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$ownedContainer = 'gf-validation-' + [Guid]::NewGuid().ToString('N')
$ownedMariaDb = 'gf-validation-xd-' + [Guid]::NewGuid().ToString('N')
$savedEnvironment = @{}
foreach ($name in @('GABINETEFLOW_TEST_POSTGRES', 'GABINETEFLOW_TEST_XD_MARIADB', 'DOTNET_PROCESSOR_COUNT', 'MSBUILDDISABLENODEREUSE')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$initialHead = $null
$containerRequested = $false

function Invoke-Check {
    param([string]$Command, [string[]]$Arguments)
    # Windows PowerShell wraps native stderr in ErrorRecords; inspect the exit code instead.
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $Command @Arguments
        $commandExit = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousPreference }
    if ($commandExit -ne 0) { throw "Falhou: $Command (codigo $commandExit)." }
}

function Assert-Clean {
    # Compare normalized content: generated files may only change LF/CRLF on Windows.
    & git diff --quiet HEAD --
    $contentExit = $LASTEXITCODE
    if ($contentExit -gt 1) { throw 'Nao foi possivel comparar a arvore Git.' }
    $untracked = & git ls-files --others --exclude-standard
    if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel verificar ficheiros novos.' }
    if ($contentExit -eq 1 -or $untracked) {
        throw 'O push exige todas as alteracoes guardadas num commit antes da validacao.'
    }
}

Push-Location $taskRoot
try {
    if ($RequireClean) { Assert-Clean }
    $initialHead = & git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel obter a revisao Git.' }
    Write-Host 'Validacao local: dependencias, formatacao, lint, builds, testes e scripts VPS.'
    Invoke-Check 'git' @('diff', '--check')

    # Runs before any container; exit 1 = known vulnerabilities, 2 = query failed or report incomplete.
    & (Join-Path (Join-Path $PSScriptRoot 'tests') 'Auditar-Dependencias.Tests.ps1')
    if ($LASTEXITCODE -ne 0) { throw "Falhou: testes da auditoria de dependencias (codigo $LASTEXITCODE)." }
    & (Join-Path $PSScriptRoot 'Auditar-Dependencias.ps1')
    if ($LASTEXITCODE -ne 0) { throw "Falhou: auditoria de dependencias (codigo $LASTEXITCODE). Relatorios em .local/dependency-audit." }

    Push-Location (Join-Path $taskRoot 'backend')
    try {
        Invoke-Check 'dotnet' @('tool', 'restore')
        Invoke-Check 'dotnet' @('csharpier', 'check', '.')
    }
    finally { Pop-Location }

    Push-Location (Join-Path $taskRoot 'frontend')
    try {
        $npmCommand = if ($env:OS -eq 'Windows_NT') { 'npm.cmd' } else { 'npm' }
        Invoke-Check $npmCommand @('ci', '--no-audit', '--no-fund')
        foreach ($target in @('format:check', 'lint', 'lint:ui', 'lint:contrast', 'build', 'test')) {
            Invoke-Check $npmCommand @('run', $target)
        }
    }
    finally { Pop-Location }

    if ($RequireClean) { Assert-Clean }

    $testPassword = 'Disposable' + [Guid]::NewGuid().ToString('N')
    $containerRequested = $true
    Invoke-Check 'docker' @('run', '-d', '--name', $ownedContainer, '-p', '127.0.0.1::5432',
        '-e', "POSTGRES_PASSWORD=$testPassword", 'postgres:18')
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $ownedContainer pg_isready -U postgres *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'O PostgreSQL descartavel nao ficou pronto.' }
    $published = & docker port $ownedContainer '5432/tcp'
    if ($LASTEXITCODE -ne 0 -or $published -notmatch '^127\.0\.0\.1:(\d+)\s*$') {
        throw 'Nao foi possivel obter a porta do PostgreSQL descartavel.'
    }
    $env:GABINETEFLOW_TEST_POSTGRES = "Host=127.0.0.1;Port=$($Matches[1]);Database=postgres;Username=postgres;Password=$testPassword;Include Error Detail=false"

    # The only write to the XD is proved here against MariaDB, with an empty disposable database; never the real XD.
    Invoke-Check 'docker' @('run', '-d', '--name', $ownedMariaDb, '-p', '127.0.0.1::3306',
        '-e', "MARIADB_ROOT_PASSWORD=$testPassword", 'mariadb:10.11')
    $ready = $false
    # While starting it writes to stderr, which Windows PowerShell would otherwise treat as a terminating error.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        for ($attempt = 0; $attempt -lt 90; $attempt++) {
            & docker exec $ownedMariaDb healthcheck.sh --connect --innodb_initialized *> $null
            if ($LASTEXITCODE -eq 0) { $ready = $true; break }
            Start-Sleep -Seconds 1
        }
    }
    finally { $ErrorActionPreference = $previousPreference }
    if (-not $ready) { throw 'O MariaDB descartavel nao ficou pronto.' }
    $published = & docker port $ownedMariaDb '3306/tcp'
    if ($LASTEXITCODE -ne 0 -or $published -notmatch '^127\.0\.0\.1:(\d+)\s*$') {
        throw 'Nao foi possivel obter a porta do MariaDB descartavel.'
    }
    $env:GABINETEFLOW_TEST_XD_MARIADB = "Server=127.0.0.1;Port=$($Matches[1]);User ID=root;Password=$testPassword;SslMode=Preferred"

    & (Join-Path $PSScriptRoot 'Testes.ps1') -Configuration Release

    Invoke-Check 'docker' @('run', '--rm', '--network', 'none', '--entrypoint', 'bash',
        '--mount', "type=bind,source=$taskRoot,target=/source,readonly",
        'python:3.13-slim', '/source/deploy/vps/tests/gf-clientes-test.sh')
    foreach ($target in @('instalar', 'atualizar', 'publicar', 'backup-agent')) {
        Invoke-Check 'docker' @('run', '--rm', '--network', 'none', '--entrypoint', 'bash',
            '-e', 'GF_PUBLISH_TEST_CONTAINER=1', '--mount', "type=bind,source=$taskRoot,target=/source,readonly",
            'postgres:18', "/source/deploy/vps/tests/$target-test.sh")
    }

    if ($RequireClean) {
        Assert-Clean
        if ((& git rev-parse HEAD) -ne $initialHead) { throw 'A revisao mudou durante os testes; repita a validacao.' }
    }
    Write-Host 'Validacao local concluida: todos os controlos aprovados.' -ForegroundColor Green
}
finally {
    # Only this invocation owns this generated container; never stop the development database.
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        if ($containerRequested) { & docker rm -fv $ownedContainer $ownedMariaDb *> $null }
    }
    finally { $ErrorActionPreference = $previousPreference }
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
    Pop-Location
}
