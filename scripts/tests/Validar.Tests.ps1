# Offline regressions for scripts/Validar.ps1: PowerShell/.cmd stubs replace git, dotnet, npm and docker,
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

$logHelper = @'
function Write-CallLog([string]$Entry) {
    $callsDir = Join-Path $PSScriptRoot 'calls'
    if (-not (Test-Path -LiteralPath $callsDir -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $callsDir | Out-Null
    }
    $stamp = [DateTime]::UtcNow.Ticks.ToString('D20') + '-' + [Guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText((Join-Path $callsDir "$stamp.log"), $Entry + "`n")
}
'@

$gitStub = $logHelper + @'
$cmdLine = ($args -join ' ')
Write-CallLog "git $cmdLine"
$stateDir = Join-Path $PSScriptRoot 'state'

# Strip leading -c <key=val> options so command matching works with core.quotepath=false.
$effArgs = @($args)
while ($effArgs.Count -ge 2 -and $effArgs[0] -eq '-c') {
    $effArgs = if ($effArgs.Count -gt 2) { @($effArgs[2..($effArgs.Count - 1)]) } else { @() }
}

if ($effArgs.Count -ge 2 -and $effArgs[0] -eq 'rev-parse' -and $effArgs[1] -eq 'HEAD') {
    $headFile = Join-Path $stateDir 'head.txt'
    $headSeqFile = Join-Path $stateDir 'head-seq.txt'
    if (Test-Path -LiteralPath $headSeqFile) {
        $lines = @([IO.File]::ReadAllLines($headSeqFile) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($lines.Count -gt 0) {
            $first = $lines[0].Trim()
            if ($lines.Count -gt 1) {
                [IO.File]::WriteAllLines($headSeqFile, $lines[1..($lines.Count - 1)])
            }
            Write-Output $first
            exit 0
        }
    }
    if (Test-Path -LiteralPath $headFile) { Write-Output ([IO.File]::ReadAllText($headFile).Trim()) } else { Write-Output '1111111111111111111111111111111111111111' }
    exit 0
}
if ($effArgs.Count -ge 1 -and $effArgs[0] -eq 'merge-base') {
    if (Test-Path -LiteralPath (Join-Path $stateDir 'no-base.txt')) { exit 128 }
    Write-Output '0000000000000000000000000000000000000000'
    exit 0
}
if ($effArgs.Count -eq 4 -and $effArgs[0] -eq 'diff' -and $effArgs[1] -eq '--name-only') {
    $diffFile = Join-Path $stateDir 'changed.txt'
    if (Test-Path -LiteralPath $diffFile) { [Console]::Out.Write([IO.File]::ReadAllText($diffFile)) }
    exit 0
}
if ($effArgs.Count -ge 2 -and $effArgs[0] -eq 'diff' -and $effArgs[1] -eq '--quiet') {
    $dirtyFile = Join-Path $stateDir 'dirty.txt'
    if (Test-Path -LiteralPath $dirtyFile) { exit 1 }
    exit 0
}
if ($effArgs.Count -ge 1 -and $effArgs[0] -eq 'ls-files') { exit 0 }
if ($effArgs.Count -ge 2 -and $effArgs[0] -eq 'diff' -and $effArgs[1] -eq '--check') { exit 0 }
exit 0
'@

$dotnetStub = $logHelper + @'
$cmdLine = ($args -join ' ')
Write-CallLog "dotnet $cmdLine"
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
        Write-CallLog 'dotnet-env-pg=SET'
    }
    if (-not [string]::IsNullOrWhiteSpace($env:GABINETEFLOW_TEST_XD_MARIADB)) {
        Write-CallLog 'dotnet-env-maria=SET'
    }
}
Write-Output "dotnet ok: $cmdLine"
exit 0
'@

$npmStub = $logHelper + @'
$cmdLine = ($args -join ' ')
Write-CallLog "npm $cmdLine"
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
    [IO.File]::WriteAllText((Join-Path $nm '.package-lock.json'), '{"installed":1}')
}
Write-Output "npm ok: $cmdLine"
exit 0
'@

$dockerStub = $logHelper + @'
$cmdLine = ($args -join ' ')
Write-CallLog "docker $cmdLine"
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
        [string[]]$CallsMustNotContain = @(),
        [string]$CustomNpmCommand = '',
        [scriptblock]$ExtraAssert = $null
    )
    $stateDir = Join-Path $stub 'state'
    if (Test-Path -LiteralPath $stateDir) { Remove-Item -LiteralPath $stateDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
    $callsDir = Join-Path $stub 'calls'
    if (Test-Path -LiteralPath $callsDir) { Remove-Item -LiteralPath $callsDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $callsDir | Out-Null
    $receiptDir = Join-Path (Join-Path $repo '.local') 'validar'
    if (Test-Path -LiteralPath $receiptDir) { Remove-Item -LiteralPath $receiptDir -Recurse -Force }
    foreach ($k in $StateFiles.Keys) { Write-Text (Join-Path $stateDir $k) $StateFiles[$k] }

    $npmCmdToUse = if ([string]::IsNullOrWhiteSpace($CustomNpmCommand)) { Join-Path $stub 'npm.ps1' } else { $CustomNpmCommand }

    $prevFlag = $env:GF_VALIDAR_TEST_RUNNING
    Remove-Item Env:GF_VALIDAR_TEST_RUNNING -ErrorAction SilentlyContinue
    $previousPref = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $allArgs = @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $validarScript,
            '-RepositoryRoot', $repo,
            '-GitCommand', (Join-Path $stub 'git.ps1'),
            '-DotnetCommand', (Join-Path $stub 'dotnet.ps1'),
            '-NpmCommand', $npmCmdToUse,
            '-DockerCommand', (Join-Path $stub 'docker.ps1')
        ) + $ExtraArgs
        $output = & $hostPath @allArgs 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPref
        if ($null -eq $prevFlag) { Remove-Item Env:GF_VALIDAR_TEST_RUNNING -ErrorAction SilentlyContinue } else { $env:GF_VALIDAR_TEST_RUNNING = $prevFlag }
    }

    $callLines = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $callsDir -PathType Container) {
        foreach ($f in (Get-ChildItem -LiteralPath $callsDir -File | Sort-Object Name)) {
            $callLines.Add(([IO.File]::ReadAllText($f.FullName)).TrimEnd("`r", "`n"))
        }
    }
    $calls = ($callLines -join "`n")

    $problems = New-Object System.Collections.Generic.List[string]
    if ($code -ne $ExpectedExit) { $problems.Add("codigo $code, esperado $ExpectedExit") }
    foreach ($text in $OutputContains) { if ($output -notlike "*$text*") { $problems.Add("saida sem '$text'") } }
    foreach ($text in $CallsContain) { if ($calls -notlike "*$text*") { $problems.Add("chamadas sem '$text'") } }
    foreach ($text in $CallsMustNotContain) { if ($calls -like "*$text*") { $problems.Add("chamada inesperada '$text'") } }
    if ($null -ne $ExtraAssert) {
        $extraErrs = @(& $ExtraAssert $output $calls $repo)
        foreach ($e in $extraErrs) {
            if (-not [string]::IsNullOrWhiteSpace($e)) { $problems.Add($e) }
        }
    }

    if ($problems.Count -gt 0) {
        $errors.Add("[$Name] $($problems -join '; ')`n--- OUTPUT ---`n$output`n--- CALLS ---`n$calls")
    }
    else {
        Write-Host "ok  $Name"
    }
}

try {
    New-Item -ItemType Directory -Force -Path $stub,
        (Join-Path $repo 'backend\Tests\Application.Tests'),
        (Join-Path $repo 'frontend\src\app\features\patients'),
        (Join-Path $repo 'frontend\src\app\features\cash-register'),
        (Join-Path $repo 'frontend\e2e\visual'),
        (Join-Path $repo 'scripts\tests') | Out-Null

    Write-Text (Join-Path $stub 'git.ps1') $gitStub
    Write-Text (Join-Path $stub 'dotnet.ps1') $dotnetStub
    Write-Text (Join-Path $stub 'npm.ps1') $npmStub
    Write-Text (Join-Path $stub 'docker.ps1') $dockerStub

    # Batch (.cmd) stub exercising Invoke-ExternalProcess .cmd/.bat launcher.
    $npmCmdPath = Join-Path $stub 'npm-stub.cmd'
    $callsDirEscaped = (Join-Path $stub 'calls')
    Write-Text $npmCmdPath @"
@echo off
echo npm-cmd %* > "$callsDirEscaped\99999999999999999999-cmd-%RANDOM%-%RANDOM%.log"
echo npm-cmd ok: %*
exit /b 0
"@

    Write-Text (Join-Path $repo 'GabineteFlow.slnx') '<Solution />'
    Write-Text (Join-Path $repo 'backend\Tests\Application.Tests\SampleTests.cs') '// sample'
    Write-Text (Join-Path $repo 'frontend\package.json') '{"name":"fake","version":"1.0.0"}'
    Write-Text (Join-Path $repo 'frontend\package-lock.json') '{"lockfileVersion":3,"packages":{"a":1}}'
    Write-Text (Join-Path $repo 'frontend\src\app\demo.ts') 'export const x = 1;'
    Write-Text (Join-Path $repo 'frontend\src\app\demo.spec.ts') 'it("ok", () => {});'
    Write-Text (Join-Path $repo 'frontend\src\app\features\patients\card.html') '<div>ok</div>'
    Write-Text (Join-Path $repo 'frontend\src\app\features\patients\card.css') '.card { color: #000; }'
    Write-Text (Join-Path $repo 'frontend\src\app\features\patients\card.ts') "import { Component } from '@angular/core';`nexport class CardComponent {}"
    Write-Text (Join-Path $repo 'frontend\src\app\features\patients\card.spec.ts') 'it("ok", () => {});'
    Write-Text (Join-Path $repo 'frontend\src\app\features\patients\patient-list.ts') "import {`n  ClinicApi`n} from '../../core/clinic-api';`nexport class PatientList {}"
    Write-Text (Join-Path $repo 'frontend\src\app\features\cash-register\cash-register.ts') "import { Component } from '@angular/core';`nexport class CashRegisterComponent {}"
    Write-Text (Join-Path $repo 'frontend\e2e\visual\agenda.spec.ts') 'test("ok", () => {});'
    Write-Text (Join-Path $repo 'frontend\e2e\visual\snap.png') 'png'

    $stubCallsEscaped = $callsDirEscaped.Replace("'", "''")
    $stubStateEscaped = (Join-Path $stub 'state').Replace("'", "''")
    Write-Text (Join-Path $repo 'scripts\Auditar-Dependencias.ps1') @"
`$stamp = [DateTime]::UtcNow.Ticks.ToString('D20') + '-' + [Guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path '$stubCallsEscaped' "`$stamp.log"), "audit-deps`n")
if (Test-Path -LiteralPath (Join-Path '$stubStateEscaped' 'fail-audit.txt')) {
    [Console]::Error.WriteLine('Simulated audit failure')
    exit 1
}
Write-Host 'Audit stub ok'
exit 0
"@
    Write-Text (Join-Path $repo 'scripts\tests\Auditar-Dependencias.Tests.ps1') @"
`$stamp = [DateTime]::UtcNow.Ticks.ToString('D20') + '-' + [Guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path '$stubCallsEscaped' "`$stamp.log"), "audit-tests`n")
Write-Host 'Audit tests stub ok'
exit 0
"@
    Write-Text (Join-Path $repo 'scripts\tests\Validar.Tests.ps1') @"
`$stamp = [DateTime]::UtcNow.Ticks.ToString('D20') + '-' + [Guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path '$stubCallsEscaped' "`$stamp.log"), "validar-self-tests`n")
Write-Host 'Validar self-tests stub ok'
exit 0
"@

    # 1. Conflicting mode flags must be rejected.
    Invoke-Scenario 'rapido-com-requireclean-rejeitado' @('-Rapido', '-RequireClean') -ExpectedExit 1 `
        -OutputContains @('nao pode ser combinado')
    Invoke-Scenario 'auto-com-completo-rejeitado' @('-Auto', '-Completo') -ExpectedExit 1 `
        -OutputContains @('mutuamente exclusivos')

    # 2. -Rapido with backend test file: no docker, filtered dotnet test, receipt written.
    Invoke-Scenario 'rapido-backend-filtrado' @('-Rapido') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "backend/Tests/Application.Tests/SampleTests.cs`n" } `
        -OutputContains @('NAO substitui o gate obrigatorio', 'Tempos por passo') `
        -CallsContain @('dotnet csharpier check Tests/Application.Tests/SampleTests.cs', 'dotnet test', '--filter FullyQualifiedName~SampleTests') `
        -CallsMustNotContain @('docker ', 'npm ') `
        -ExtraAssert {
            param($out, $calls, $r)
            $p = Join-Path $r '.local\validar\last-rapido.json'
            if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { return 'falta .local/validar/last-rapido.json' }
            $j = Get-Content -LiteralPath $p -Raw | ConvertFrom-Json
            if ($j.mode -ne 'rapido' -or $j.head -ne '1111111111111111111111111111111111111111') { return 'conteudo invalido em last-rapido.json' }
        }

    # 3. Full gate (no flags, NO deploy/ change, NO scripts/ change):
    #    - Runs ALL 4 VPS tests (Finding 1 regression)
    #    - Runs the 4 frontend lint targets in Phase 2, plus the isolated frontend test (Finding 4 coverage)
    #    - Runs the isolated frontend test BEFORE dotnet build (Vitest must not compete with MSBuild)
    #    - Runs dependency audit BEFORE starting Docker containers (Finding 3 regression)
    #    - Skips Validar.Tests.ps1 and Auditar-Dependencias.Tests.ps1 when scripts/ did not change (Finding 3 regression)
    #    - Exits 0 even when docker rm -fv returns exit code 1 (anomaly regression)
    #    - Writes .local/validar/last-completo.json
    Invoke-Scenario 'completo-sem-flags-corre-vps-e-auditoria-antes-docker' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "backend/src/Hosts/GabineteFlow.Api/Program.cs`n"; 'docker-rm-fail.txt' = '1' } `
        -OutputContains @('Validacao local concluida', 'Tempos por passo', 'sem alteracoes em scripts/') `
        -CallsContain @(
            'audit-deps', 'docker run -d', 'npm ci --no-audit --no-fund', 'npm run build',
            'npm run format:check', 'npm run lint', 'npm run lint:ui', 'npm run lint:contrast', 'npm run test',
            'dotnet csharpier check .', 'dotnet build', 'dotnet test', 'dotnet-env-pg=SET', 'dotnet-env-maria=SET',
            'instalar-test.sh', 'atualizar-test.sh', 'publicar-test.sh', 'backup-agent-test.sh', 'gf-clientes-test.sh', 'docker rm -fv'
        ) `
        -CallsMustNotContain @('validar-self-tests', 'audit-tests') `
        -ExtraAssert {
            param($out, $calls, $r)
            $idxAudit = $calls.IndexOf('audit-deps')
            $idxDocker = $calls.IndexOf('docker run -d')
            if ($idxAudit -lt 0 -or $idxDocker -lt 0 -or $idxAudit -gt $idxDocker) {
                return "audit-deps ($idxAudit) deve correr ANTES de docker run -d ($idxDocker)"
            }
            $idxFrontendTest = $calls.IndexOf('npm run test')
            $idxBackendBuild = $calls.IndexOf('dotnet build')
            if ($idxFrontendTest -lt 0 -or $idxBackendBuild -lt 0 -or $idxFrontendTest -gt $idxBackendBuild) {
                return "npm run test ($idxFrontendTest) deve correr isolado ANTES de dotnet build ($idxBackendBuild)"
            }
            $p = Join-Path $r '.local\validar\last-completo.json'
            if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { return 'falta .local/validar/last-completo.json' }
            $j = Get-Content -LiteralPath $p -Raw | ConvertFrom-Json
            if ($j.mode -ne 'completo' -or $j.head -ne '1111111111111111111111111111111111111111') { return 'conteudo invalido em last-completo.json' }
        }

    # 4. Full gate when dependency audit fails: must exit 1 and NEVER start containers (Finding 3 regression).
    Invoke-Scenario 'completo-falha-auditoria-sem-contentores' @() -ExpectedExit 1 `
        -StateFiles @{ 'changed.txt' = "backend/src/Hosts/GabineteFlow.Api/Program.cs`n"; 'fail-audit.txt' = '1' } `
        -OutputContains @('Falha na validacao', 'Auditoria de dependencias') `
        -CallsContain @('audit-deps') `
        -CallsMustNotContain @('docker run')

    # 5. Full gate when scripts/ changed: runs Auditar-Dependencias.Tests.ps1 and Validar.Tests.ps1 (Finding 3 regression).
    Invoke-Scenario 'completo-corre-validar-tests-quando-scripts-muda' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "scripts/Validar.ps1`n" } `
        -OutputContains @('Validacao local concluida') `
        -CallsContain @('audit-tests', 'validar-self-tests', 'instalar-test.sh')

    # 6. Full gate (unchanged package.json, package-lock.json, node_modules/.package-lock.json): skips npm ci, still runs VPS!
    Invoke-Scenario 'completo-ignora-npm-ci-com-triplo-hash' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('node_modules/.package-lock.json inalterados', 'Validacao local concluida') `
        -CallsContain @('instalar-test.sh', 'atualizar-test.sh', 'publicar-test.sh', 'backup-agent-test.sh', 'gf-clientes-test.sh') `
        -CallsMustNotContain @('npm ci')

    # 7. Full gate when node_modules/.package-lock.json is mutated while package-lock.json is unchanged (Finding 2 regression!).
    Write-Text (Join-Path $repo 'frontend\node_modules\.package-lock.json') '{"installed":999,"contaminated":true}'
    Invoke-Scenario 'completo-recorre-npm-ci-quando-node-modules-contaminado' @() -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('Validacao local concluida') `
        -CallsContain @('npm ci --no-audit --no-fund')

    # 8. Full gate when frontend/node_modules is a directory junction (ReparsePoint): must fail and NOT run npm ci (Finding 2 regression!).
    $realNm = Join-Path $repo 'frontend\node_modules'
    $junctionTarget = Join-Path $workRoot 'other-worktree-nm'
    New-Item -ItemType Directory -Force -Path $junctionTarget | Out-Null
    Write-Text (Join-Path $junctionTarget '.package-lock.json') '{"installed":1}'
    Remove-Item -LiteralPath $realNm -Recurse -Force
    $junctionCreated = $false
    try {
        New-Item -ItemType Junction -Path $realNm -Target $junctionTarget -ErrorAction Stop | Out-Null
        $junctionCreated = $true
    }
    catch {
        Write-Host "skip completo-rejeita-juncao-node-modules (ambiente sem permissao para criar juncao NTFS: $($_.Exception.Message))" -ForegroundColor Yellow
    }
    try {
        if ($junctionCreated) {
            Invoke-Scenario 'completo-rejeita-juncao-node-modules' @() -ExpectedExit 1 `
                -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
                -OutputContains @('juncao/symlink') `
                -CallsMustNotContain @('npm ci')
        }
    }
    finally {
        if ($junctionCreated -and (Test-Path -LiteralPath $realNm)) {
            [IO.Directory]::Delete($realNm, $false)
        }
        if (-not (Test-Path -LiteralPath $realNm -PathType Container)) {
            New-Item -ItemType Directory -Force -Path $realNm | Out-Null
            Write-Text (Join-Path $realNm '.package-lock.json') '{"installed":1}'
        }
    }

    # 9. -RequireClean with dirty tree must fail (Finding 4 coverage).
    Invoke-Scenario 'requireclean-rejeita-arvore-suja' @('-RequireClean') -ExpectedExit 1 `
        -StateFiles @{ 'dirty.txt' = '1'; 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('alteracoes guardadas num commit') `
        -CallsMustNotContain @('docker run')

    # 10. -RequireClean when HEAD changes mid-run must fail (Finding 4 coverage).
    Invoke-Scenario 'requireclean-rejeita-mudanca-head' @('-Auto', '-RequireClean') -ExpectedExit 1 `
        -StateFiles @{
            'changed.txt'  = "docs/TESTES.md`n"
            'head-seq.txt' = "1111111111111111111111111111111111111111`n2222222222222222222222222222222222222222`n"
        } `
        -OutputContains @('revisao mudou durante os testes')

    # 11. Parallel failure propagation: frontend lint fails -> exit 1 AND containers still cleaned up!
    Invoke-Scenario 'falha-paralela-propaga-e-limpa-contentores' @() -ExpectedExit 1 `
        -StateFiles @{ 'changed.txt' = "frontend/src/app/demo.ts`n"; 'fail-npm.txt' = 'run lint' } `
        -OutputContains @('Falha na validacao', 'frontend lint', 'Tempos por passo') `
        -CallsContain @('docker rm -fv')

    # 12. -Rapido with deleted *Tests.cs must NOT filter by deleted class name (Finding 5 regression).
    Invoke-Scenario 'rapido-teste-apagado-nao-filtra-inexistente' @('-Rapido') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "backend/Tests/Application.Tests/DeletedTests.cs`n" } `
        -CallsContain @('dotnet test') `
        -CallsMustNotContain @('FullyQualifiedName~DeletedTests')

    # 13. .cmd stub via -NpmCommand exercises batch launcher in Invoke-ExternalProcess (Finding 4 & 5 coverage).
    Invoke-Scenario 'rapido-stub-cmd-launcher' @('-Rapido') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "frontend/src/app/features/patients/card.ts`n" } `
        -CustomNpmCommand $npmCmdPath `
        -CallsContain @('npm-cmd run lint', 'npm-cmd run test -- --include src/app/features/patients/card.spec.ts')

    # 14. -Auto -RequireClean with light-set files only -> runs -Rapido, no docker, records last-rapido.json!
    $lightChanged = @(
        'docs/TESTES.md',
        'frontend/src/app/features/patients/card.html',
        'frontend/src/app/features/patients/card.css',
        'frontend/src/app/features/patients/card.ts',
        'frontend/e2e/visual/agenda.spec.ts',
        'frontend/e2e/visual/snap.png'
    ) -join "`n"
    Invoke-Scenario 'auto-conjunto-ligeiro-escolhe-rapido' @('-Auto', '-RequireClean') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "$lightChanged`n" } `
        -OutputContains @("escolhido 'rapido'", 'Validacao automatica concluida (-Rapido / conjunto ligeiro)') `
        -CallsContain @('npm run lint', 'npm run build') `
        -CallsMustNotContain @('docker ', 'dotnet ') `
        -ExtraAssert {
            param($out, $calls, $r)
            $p = Join-Path $r '.local\validar\last-rapido.json'
            if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { return 'falta .local/validar/last-rapido.json' }
            $j = Get-Content -LiteralPath $p -Raw | ConvertFrom-Json
            if ($j.mode -ne 'rapido' -or -not $j.auto -or -not $j.requireClean) { return 'metadados invalidos em last-rapido.json' }
        }

    # 15. -Auto -RequireClean with feature .ts importing from core/clinic-api (multi-line import) -> ESCALATES to full gate!
    Invoke-Scenario 'auto-escala-quando-ts-importa-core-api' @('-Auto', '-RequireClean') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "frontend/src/app/features/patients/patient-list.ts`n" } `
        -OutputContains @("escolhido 'completo'", 'Escalada para gate completo causada por:', 'patient-list.ts', '../../core/clinic-api') `
        -CallsContain @('audit-deps', 'docker run -d', 'dotnet test', 'instalar-test.sh') `
        -ExtraAssert {
            param($out, $calls, $r)
            $p = Join-Path $r '.local\validar\last-completo.json'
            if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { return 'falta .local/validar/last-completo.json' }
            $j = Get-Content -LiteralPath $p -Raw | ConvertFrom-Json
            if ($j.mode -ne 'completo' -or -not $j.auto -or -not $j.requireClean) { return 'metadados invalidos em last-completo.json' }
        }

    # 16. -Auto with sensitive domain (cash-register .ts) -> ESCALATES to full gate and prints file!
    Invoke-Scenario 'auto-escala-area-sensivel-cash' @('-Auto', '-DryRun') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "frontend/src/app/features/cash-register/cash-register.ts`n" } `
        -OutputContains @("escolhido 'completo'", 'cash-register.ts', 'SMS/cash/scheduling', 'Plano (-DryRun / Gate completo)') `
        -CallsMustNotContain @('docker ', 'dotnet ', 'npm ')

    # 17. -DryRun never runs docker, dotnet or npm, shows the isolated frontend test before Phase 2, and does not write receipt!
    Invoke-Scenario 'dryrun-sem-efeitos' @('-DryRun') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('Plano (-DryRun / Gate completo)', 'sempre obrigatorio no gate completo', 'frontend test (isolado', 'Frontend: format:check, lint, lint:ui, lint:contrast | Backend: dotnet build', 'IGNORAR] scripts/tests/Auditar-Dependencias.Tests.ps1') `
        -CallsMustNotContain @('docker ', 'dotnet ', 'npm ') `
        -ExtraAssert {
            param($out, $calls, $r)
            $idxTest = $out.IndexOf('frontend test (isolado')
            $idxPhase2 = $out.IndexOf('Fase 2] Frontend: format:check')
            if ($idxTest -lt 0 -or $idxPhase2 -lt 0 -or $idxTest -gt $idxPhase2) {
                return 'o plano deve mostrar o frontend test antes da fase paralela do backend'
            }
            if (Test-Path -LiteralPath (Join-Path $r '.local\validar\last-completo.json')) { return 'DryRun nao deve gravar recibo' }
        }

    # 18. Full-gate -DryRun with scripts/ changed plans both script test suites; without scripts/ it ignores them.
    Invoke-Scenario 'dryrun-scripts-mudanca-corre-testes-scripts' @('-DryRun') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "scripts/Validar.ps1`n" } `
        -OutputContains @('CORRER] scripts/tests/Auditar-Dependencias.Tests.ps1 (alteracoes em scripts/)', 'CORRER] scripts/tests/Validar.Tests.ps1 (alteracoes em scripts/)') `
        -CallsMustNotContain @('docker ', 'dotnet ', 'npm ')
    Invoke-Scenario 'dryrun-sem-scripts-ignora-testes-scripts' @('-DryRun') -ExpectedExit 0 `
        -StateFiles @{ 'changed.txt' = "docs/TESTES.md`n" } `
        -OutputContains @('IGNORAR] scripts/tests/Auditar-Dependencias.Tests.ps1 (sem alteracoes em scripts/)', 'IGNORAR] scripts/tests/Validar.Tests.ps1 (sem alteracoes em scripts/)') `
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
