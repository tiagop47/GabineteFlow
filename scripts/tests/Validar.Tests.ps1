# Offline regressions for scripts/Validar.ps1: PowerShell stubs replace git, dotnet, npm and docker,
# so no network, container or Pester is needed.
$ErrorActionPreference = 'Stop'
$validarScript = Join-Path (Split-Path $PSScriptRoot -Parent) 'Validar.ps1'
$hostPath = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
$workRoot = Join-Path ([IO.Path]::GetTempPath()) ('gf-validar-test-' + [Guid]::NewGuid().ToString('N'))
$repo = Join-Path $workRoot 'repo'
$stub = Join-Path $workRoot 'stub'
$utf8 = New-Object System.Text.UTF8Encoding $false
$errors = New-Object System.Collections.Generic.List[string]

function Write-Text([string]$Path, [string]$Text) {
    $dir = Split-Path $Path -Parent
    if ($dir -and -not (Test-Path -LiteralPath $dir -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    [IO.File]::WriteAllText($Path, $Text, $utf8)
}

$gitStub = @'
$cmdLine = ($args -join ' ')
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "git $cmdLine"
$stateDir = Join-Path $PSScriptRoot 'state'
if ($args[0] -eq 'rev-parse' -and $args[1] -eq 'HEAD') {
    $headFile = Join-Path $stateDir 'head.txt'
    if (Test-Path -LiteralPath $headFile) { Write-Output ([IO.File]::ReadAllText($headFile).Trim()) } else { Write-Output '1111111111111111111111111111111111111111' }
    exit 0
}
if ($args[0] -eq 'merge-base') {
    Write-Output '0000000000000000000000000000000000000000'
    exit 0
}
if ($args[0] -eq 'diff' -and $args[1] -eq '--name-only' -and $args.Count -eq 4) {
    $diffFile = Join-Path $stateDir 'changed.txt'
    if (Test-Path -LiteralPath $diffFile) { [Console]::Out.Write([IO.File]::ReadAllText($diffFile)) }
    exit 0
}
if ($args[0] -eq 'diff' -and $args[1] -eq '--quiet') {
    $dirtyFile = Join-Path $stateDir 'dirty.txt'
    if (Test-Path -LiteralPath $dirtyFile) { exit 1 }
    exit 0
}
if ($args[0] -eq 'ls-files') { exit 0 }
if ($args[0] -eq 'diff' -and $args[1] -eq '--check') { exit 0 }
exit 0
'@

$dotnetStub = @'
$cmdLine = ($args -join ' ')
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "dotnet $cmdLine"
$stateDir = Join-Path $PSScriptRoot 'state'
$failFile = Join-Path $stateDir 'fail-dotnet.txt'
if (Test-Path -LiteralPath $failFile) {
    $pattern = ([IO.File]::ReadAllText($failFile)).Trim()
    if ($cmdLine -like "*$pattern*") {
        [Console]::Error.WriteLine("Simulated dotnet failure for $pattern")
        exit 1
    }
}
if ($args[0] -eq 'test') {
    if (-not [string]::IsNullOrWhiteSpace($env:GABINETEFLOW_TEST_POSTGRES)) {
        Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "dotnet-env-pg=SET"
    }
    if (-not [string]::IsNullOrWhiteSpace($env:GABINETEFLOW_TEST_XD_MARIADB)) {
        Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "dotnet-env-maria=SET"
    }
}
Write-Output "dotnet ok: $cmdLine"
exit 0
'@

$npmStub = @'
$cmdLine = ($args -join ' ')
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "npm $cmdLine"
$stateDir = Join-Path $PSScriptRoot 'state'
$failFile = Join-Path $stateDir 'fail-npm.txt'
if (Test-Path -LiteralPath $failFile) {
    $pattern = ([IO.File]::ReadAllText($failFile)).Trim()
    if ($cmdLine -like "*$pattern*") {
        [Console]::Error.WriteLine("Simulated npm failure for $pattern")
        exit 1
    }
}
if ($args[0] -eq 'ci') {
    $nm = Join-Path (Get-Location).Path 'node_modules'
    New-Item -ItemType Directory -Force -Path $nm | Out-Null
    [IO.File]::WriteAllText((Join-Path $nm '.package-lock.json'), '{}')
}
Write-Output "npm ok: $cmdLine"
exit 0
'@

$dockerStub = @'
$cmdLine = ($args -join ' ')
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "docker $cmdLine"
$stateDir = Join-Path $PSScriptRoot 'state'
if ($args[0] -eq 'port') {
    if ($args[2] -eq '5432/tcp') { Write-Output '127.0.0.1:55432'; exit 0 }
    if ($args[2] -eq '3306/tcp') { Write-Output '127.0.0.1:53306'; exit 0 }
}
if ($args[0] -eq 'rm') {
    $rmFail = Join-Path $stateDir 'docker-rm-fail.txt'
    if (Test-Path -LiteralPath $rmFail) {
        [Console]::Error.WriteLine('Error response from daemon: No such container')
        exit 1
    }
    exit 0
}
exit 0
'@

function Invoke-Scenario {
    param(
        [string]$Name,
        [string[]]$ExtraArgs = @(),
        [int]$ExpectedExit = 0,
        [hashtable]$StateFiles = @{},
        [string[]]$OutputContains = @(),
        [string[]]$CallsContain = @(),
        [string[]]$CallsMustNotContain = @()
    )
    $stateDir = Join-Path $stub 'state'
    if (Test-Path -LiteralPath $stateDir) { Remove-Item -LiteralPath $stateDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
    $callsPath = Join-Path $stub 'calls.log'
    if (Test-Path -LiteralPath $callsPath) { Remove-Item -LiteralPath $callsPath -Force }
    foreach ($k in $StateFiles.Keys) { Write-Text (Join-Path $stateDir $k) $StateFiles[$k] }

    $prevFlag = $env:GF_VALIDAR_TEST_RUNNING
    $env:GF_VALIDAR_TEST_RUNNING = '1'
    $previousPref = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $allArgs = @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $validarScript,
            '-RepositoryRoot', $repo,
            '-GitCommand', (Join-Path $stub 'git.ps1'),
            '-DotnetCommand', (Join-Path $stub 'dotnet.ps1'),
            '-NpmCommand', (Join-Path $stub 'npm.ps1'),
            '-DockerCommand', (Join-Path $stub 'docker.ps1')
        ) + $ExtraArgs
        $output = & $hostPath @allArgs 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPref
        if ($null -eq $prevFlag) { Remove-Item Env:GF_VALIDAR_TEST_RUNNING -ErrorAction SilentlyContinue } else { $env:GF_VALIDAR_TEST_RUNNING = $prevFlag }
    }

    $calls = if (Test-Path -LiteralPath $callsPath) { [IO.File]::ReadAllText($callsPath) } else { '' }
    $problems = @()
    if ($code -ne $ExpectedExit) { $problems += "codigo $code, esperado $ExpectedExit" }
    foreach ($text in $OutputContains) { if ($output -notlike "*$text*") { $problems += "saida sem '$text'" } }
    foreach ($text in $CallsContain) { if ($calls -notlike "*$text*") { $problems += "chamadas sem '$text'" } }
    foreach ($text in $CallsMustNotContain) { if ($calls -like "*$text*") { $problems += "chamada inesperada '$text'" } }

    if ($problems.Count -gt 0) {
        $errors.Add("[$Name] $($problems -join '; ')`n--- OUTPUT ---`n$output`n--- CALLS ---`n$calls")
    }
    else {
        Write-Host "ok  $Name"
    }
}

try {
    New-Item -ItemType Directory -Force -Path $stub, (Join-Path $repo 'backend\Tests\Application.Tests'),
        (Join-Path $repo 'frontend\src\app'), (Join-Path $repo 'scripts\tests') | Out-Null

    Write-Text (Join-Path $stub 'git.ps1') $gitStub
    Write-Text (Join-Path $stub 'dotnet.ps1') $dotnetStub
    Write-Text (Join-Path $stub 'npm.ps1') $npmStub
    Write-Text (Join-Path $stub 'docker.ps1') $dockerStub

    Write-Text (Join-Path $repo 'GabineteFlow.slnx') '<Solution />'
    Write-Text (Join-Path $repo 'backend\Tests\Application.Tests\SampleTests.cs') '// sample'
    Write-Text (Join-Path $repo 'frontend\package.json') '{"name":"fake"}'
    Write-Text (Join-Path $repo 'frontend\package-lock.json') '{"lockfileVersion":3,"packages":{"a":1}}'
    Write-Text (Join-Path $repo 'frontend\src\app\demo.ts') 'export const x = 1;'
    Write-Text (Join-Path $repo 'frontend\src\app\demo.spec.ts') 'it("ok", () => {});'
    Write-Text (Join-Path $repo 'scripts\Auditar-Dependencias.ps1') "Write-Host 'Audit stub ok'; exit 0"
    Write-Text (Join-Path $repo 'scripts\tests\Auditar-Dependencias.Tests.ps1') "Write-Host 'Audit tests stub ok'; exit 0"

    # 1. -Rapido + -RequireClean must be rejected.
    Invoke-Scenario 'rapido-com-requireclean-rejeitado' @('-Rapido', '-RequireClean') -ExpectedExit 1 `
        -OutputContains @('nao pode ser combinado')

    # 2. -Rapido with backend test file: no docker, filtered dotnet test, explicit NOT-the-gate notice, timings printed.
    Invoke-Scenario 'rapido-backend-filtrado' @('-Rapido') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "backend/Tests/Application.Tests/SampleTests.cs`n" } `
        -OutputContains @('NAO substitui o gate obrigatorio', 'Tempos por passo') `
        -CallsContain @('dotnet csharpier check Tests/Application.Tests/SampleTests.cs', 'dotnet test', '--filter FullyQualifiedName~SampleTests') `
        -CallsMustNotContain @('docker ', 'npm ')

    # 3. Full mode (first run): runs npm ci, writes hash marker, starts containers early, skips VPS when deploy/ unchanged,
    #    AND exits 0 even when docker rm -fv in finally returns exit code 1 (anomaly #3 regression!).
    Invoke-Scenario 'completo-primeiro-e-anomalia-exit0' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "backend/src/GabineteFlow.Api/Program.cs`n"; 'docker-rm-fail.txt' = '1' } `
        -OutputContains @('Validacao local concluida', 'Tempos por passo', 'IGNORADO') `
        -CallsContain @('docker run -d', 'npm ci --no-audit --no-fund', 'npm run build', 'dotnet csharpier check .', 'dotnet build', 'dotnet test', 'dotnet-env-pg=SET', 'dotnet-env-maria=SET', 'docker rm -fv') `
        -CallsMustNotContain @('instalar-test.sh')

    # 4. Full mode (second run with unchanged package-lock.json): skips npm ci!
    Invoke-Scenario 'completo-ignora-npm-ci-com-hash' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('package-lock.json inalterado', 'Validacao local concluida') `
        -CallsMustNotContain @('npm ci', 'instalar-test.sh')

    # 5. Full mode when package-lock.json changes: re-runs npm ci!
    Write-Text (Join-Path $repo 'frontend\package-lock.json') '{"lockfileVersion":3,"packages":{"a":2}}'
    Invoke-Scenario 'completo-corre-npm-ci-quando-lock-muda' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "frontend/package-lock.json`n" } `
        -OutputContains @('Validacao local concluida') `
        -CallsContain @('npm ci --no-audit --no-fund')

    # 6. Full mode with deploy/ change: runs all 4 VPS script tests!
    Invoke-Scenario 'completo-vps-quando-deploy-muda' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "deploy/vps/instalar.sh`n" } `
        -OutputContains @('Validacao local concluida') `
        -CallsContain @('instalar-test.sh', 'atualizar-test.sh', 'publicar-test.sh', 'backup-agent-test.sh')

    # 7. -Completo (or -RequireClean) forces VPS script tests even when deploy/ did NOT change!
    Invoke-Scenario 'completo-flag-forca-vps' @('-Completo') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('Validacao local concluida') `
        -CallsContain @('instalar-test.sh', 'atualizar-test.sh', 'publicar-test.sh', 'backup-agent-test.sh')

    # 8. Parallel failure propagation: frontend lint fails while backend runs -> exit 1 AND containers still cleaned up!
    Invoke-Scenario 'falha-paralela-propaga-e-limpa-contentores' @() -ExpectedExit 1 `
        -StateFiles @{ 'changed.txt' = "frontend/src/app/demo.ts`n"; 'fail-npm.txt' = 'run lint' } `
        -OutputContains @('Falha na validacao', 'frontend lint', 'Tempos por passo') `
        -CallsContain @('docker rm -fv')

    # 9. -Rapido with frontend file runs filtered spec!
    Invoke-Scenario 'rapido-frontend-spec-filtrado' @('-Rapido') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "frontend/src/app/demo.ts`n" } `
        -OutputContains @('NAO substitui o gate obrigatorio') `
        -CallsContain @('npm run format:check', 'npm run lint', 'npm run build', 'npm run test -- --include src/app/demo.spec.ts') `
        -CallsMustNotContain @('docker ', 'dotnet ')

    # 10. -DryRun never runs docker, dotnet or npm!
    Invoke-Scenario 'dryrun-sem-efeitos' @('-DryRun') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('Plano (-DryRun / Gate completo)') `
        -CallsMustNotContain @('docker ', 'dotnet ', 'npm ')
}
finally {
    $resolvedWork = [IO.Path]::GetFullPath($workRoot)
    $expectedParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedWork.StartsWith($expectedParent + 'gf-validar-test-', [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedWork -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($errors.Count -gt 0) {
    foreach ($message in $errors) { Write-Host $message -ForegroundColor Red }
    Write-Host "Testes de Validar.ps1: $($errors.Count) falha(s)." -ForegroundColor Red
    exit 1
}
Write-Host 'Testes de Validar.ps1: todos os cenarios aprovados.' -ForegroundColor Green
exit 0
