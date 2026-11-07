# Offline regressions for scripts/Auditar-Dependencias.ps1: PowerShell stubs replace dotnet and npm,
# so no network, container or Pester is needed. All package names and URLs are fictitious.
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 would otherwise serialize some arrays as {"value":[...],"Count":n}.
if ($PSVersionTable.PSVersion.Major -lt 6) { Remove-TypeData -TypeName System.Array -ErrorAction SilentlyContinue }
$auditScript = Join-Path (Split-Path $PSScriptRoot -Parent) 'Auditar-Dependencias.ps1'
$hostPath = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
$workRoot = Join-Path ([IO.Path]::GetTempPath()) ('gf-audit-test-' + [Guid]::NewGuid().ToString('N'))
$repo = Join-Path $workRoot 'repo'
$stub = Join-Path $workRoot 'stub'
$utf8 = New-Object System.Text.UTF8Encoding $false
$errors = New-Object System.Collections.Generic.List[string]

function Write-Text([string]$Path, [string]$Text) { [IO.File]::WriteAllText($Path, $Text, $utf8) }

$stubBody = @'
$step = if ($args[0] -eq 'restore') { 'restore' } elseif ($args[0] -eq 'package') { 'nuget' } else { 'npm' }
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.log') -Value "$step cwd=$((Get-Location).Path) $([Environment]::CommandLine)"
$out = Join-Path $PSScriptRoot "$step.out"
if (Test-Path -LiteralPath $out) { [Console]::Out.Write([IO.File]::ReadAllText($out)) }
exit ([int]([IO.File]::ReadAllText((Join-Path $PSScriptRoot "$step.exit")).Trim()))
'@

function New-NuGetReport {
    param($Projects = $null, $Problems = $null, $Sources = @('https://nuget.example.invalid/v3/index.json'), $Version = 1)
    if ($null -eq $Projects) { $Projects = @($projectPaths | ForEach-Object { @{ path = $_ } }) }
    $report = @{ version = $Version; parameters = '--vulnerable --include-transitive'; sources = @($Sources); projects = @($Projects) }
    if ($null -ne $Problems) { $report.problems = @($Problems) }
    return ConvertTo-Json -InputObject $report -Depth 10
}

function New-VulnerableProject {
    param([string]$Path, [string]$Kind, [string]$Id)
    $package = @{ id = $Id; resolvedVersion = '1.0.0'; vulnerabilities = @(@{ severity = 'High'; advisoryurl = 'https://advisory.example.invalid/1' }) }
    if ($Kind -eq 'topLevelPackages') { $package.requestedVersion = '1.0.0' }
    return @{ path = $Path; frameworks = @(@{ framework = 'net10.0'; $Kind = @($package) }) }
}

function New-NpmReport {
    param([hashtable]$Vulnerabilities = @{}, [int]$Dev = 7)
    $counts = @{ info = 0; low = 0; moderate = 0; high = 0; critical = 0; total = $Vulnerabilities.Count }
    foreach ($entry in $Vulnerabilities.Values) { $counts[$entry.severity]++ }
    $report = @{ auditReportVersion = 2; vulnerabilities = $Vulnerabilities
        metadata = @{ vulnerabilities = $counts; dependencies = @{ prod = 5; dev = $Dev; optional = 0; peer = 0; peerOptional = 0; total = 5 + $Dev } } }
    return ConvertTo-Json -InputObject $report -Depth 10
}

function Invoke-Scenario {
    param([string]$Name, [int]$Expected, [hashtable]$Files = @{}, [string[]]$OutputContains = @(), [switch]$DefaultRoot, [switch]$BatchNpm)
    Get-ChildItem -LiteralPath $stub -File | Where-Object { $_.Extension -notin @('.ps1', '.cmd') } | Remove-Item -Force
    $state = @{ 'restore.out' = 'Restauro concluido.'; 'restore.exit' = '0'; 'nuget.out' = (New-NuGetReport); 'nuget.exit' = '0'
        'npm.out' = (New-NpmReport); 'npm.exit' = '0' }
    foreach ($key in $Files.Keys) { $state[$key] = $Files[$key] }
    foreach ($key in $state.Keys) { Write-Text (Join-Path $stub $key) $state[$key] }
    $reports = Join-Path $workRoot "reports-$Name"
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $runner = if ($DefaultRoot) { Join-Path $repo 'scripts/Auditar-Dependencias.ps1' } else { $auditScript }
        $repoArgs = if ($DefaultRoot) { @() } else { @('-RepositoryRoot', $repo) }
        $npmStub = if ($BatchNpm) { Join-Path $stub 'npm.cmd' } else { Join-Path $stub 'npm.ps1' }
        $output = & $hostPath -NoProfile -ExecutionPolicy Bypass -File $runner @repoArgs -ReportDirectory $reports `
            -DotnetCommand (Join-Path $stub 'dotnet.ps1') -NpmCommand $npmStub 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $problems = @()
    if ($code -ne $Expected) { $problems += "codigo $code, esperado $Expected" }
    foreach ($text in $OutputContains) { if ($output -notlike "*$text*") { $problems += "saida sem '$text'" } }
    if (-not (Test-Path -LiteralPath (Join-Path $reports 'resumo.txt'))) { $problems += 'sem resumo.txt' }
    if ($problems.Count) { $errors.Add("[$Name] $($problems -join '; ')`n$output") } else { Write-Host "ok  $Name" }
    return $reports
}

try {
    New-Item -ItemType Directory -Force -Path $stub, (Join-Path $repo 'frontend'), (Join-Path $repo 'scripts') | Out-Null
    Copy-Item -LiteralPath $auditScript -Destination (Join-Path $repo 'scripts/Auditar-Dependencias.ps1')
    Write-Text (Join-Path $stub 'dotnet.ps1') $stubBody
    Write-Text (Join-Path $stub 'npm.ps1') $stubBody
    Write-Text (Join-Path $stub 'npm.cmd') ('@echo off' + "`r`n" + '"' + $hostPath +
        '" -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $stub 'npm.ps1') + '" %*' + "`r`n")
    Write-Text (Join-Path $repo 'GabineteFlow.slnx') ('<Solution><Folder Name="/Backend/">' +
        '<Project Path="backend/src/Fake.Api/Fake.Api.csproj" /><Project Path="backend/Tests/Fake.Tests/Fake.Tests.csproj" />' +
        '</Folder></Solution>')
    $projectPaths = @('backend/src/Fake.Api/Fake.Api.csproj', 'backend/Tests/Fake.Tests/Fake.Tests.csproj') |
        ForEach-Object { [IO.Path]::GetFullPath((Join-Path $repo $_)) }
    $rootManifest = '{"name":"fake-root","private":true,"scripts":{"test":"echo"}}'
    Write-Text (Join-Path $repo 'package.json') $rootManifest
    Write-Text (Join-Path $repo 'frontend/package.json') '{"name":"fake-frontend","dependencies":{"fake-runtime":"1.0.0"},"devDependencies":{"fake-dev-tool":"1.0.0"}}'
    Write-Text (Join-Path $repo 'frontend/package-lock.json') '{"lockfileVersion":3,"packages":{}}'

    $clean = Invoke-Scenario 'limpo' 0 -OutputContains @('sem vulnerabilidades conhecidas')
    foreach ($file in @('nuget-restore.log', 'nuget.json', 'npm-frontend.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $clean $file))) { $errors.Add("[limpo] relatorio em falta: $file") }
    }
    $calls = [IO.File]::ReadAllText((Join-Path $stub 'calls.log'))
    foreach ($text in @('--force', 'NuGetAuditMode=all', '--vulnerable', '--include-transitive', '--format json',
            '--output-version 1', '--no-restore', '--package-lock-only', '--include=dev')) {
        if ($calls -notlike "*$text*") { $errors.Add("[limpo] argumento em falta: $text") }
    }
    $npmCalls = @($calls -split "`r?`n" | Where-Object { $_ -like 'npm *' })
    if ($npmCalls.Count -ne 1 -or $npmCalls[0] -notlike "*cwd=*frontend*") { $errors.Add('[limpo] npm audit devia correr so em frontend (raiz sem dependencias).') }
    Invoke-Scenario 'raiz-predefinida' 0 -DefaultRoot -OutputContains @('sem vulnerabilidades conhecidas') | Out-Null
    if ($env:OS -eq 'Windows_NT') {
        Invoke-Scenario 'npm-cmd' 0 -BatchNpm -OutputContains @('sem vulnerabilidades conhecidas') | Out-Null
    }

    # Vulnerabilities: dotnet exits 0, so only the report shows them.
    Invoke-Scenario 'nuget-transitiva' 1 @{ 'nuget.out' = (New-NuGetReport -Projects @(@{ path = $projectPaths[0] },
                (New-VulnerableProject $projectPaths[1] 'transitivePackages' 'Fake.Transitive'))) } @('NuGet transitiva: Fake.Transitive') | Out-Null
    Invoke-Scenario 'nuget-direta' 1 @{ 'nuget.out' = (New-NuGetReport -Projects @((New-VulnerableProject $projectPaths[0] 'topLevelPackages' 'Fake.Direct'),
                @{ path = $projectPaths[1] })) } @('NuGet direta: Fake.Direct') | Out-Null
    $devVulnerability = @{ 'fake-dev-tool' = @{ name = 'fake-dev-tool'; severity = 'moderate'; isDirect = $true; via = @('fake-transitive'); fixAvailable = $false }
        'fake-transitive' = @{ name = 'fake-transitive'; severity = 'low'; isDirect = $false; via = @(@{ source = 1; title = 'Fictitious advisory' }); fixAvailable = $false } }
    Invoke-Scenario 'npm-dev-e-transitiva' 1 @{ 'npm.out' = (New-NpmReport $devVulnerability); 'npm.exit' = '1' } `
        @('npm (frontend) direta: fake-dev-tool', 'npm (frontend) transitiva: fake-transitive') | Out-Null

    # Invalid, incomplete or failed queries must never look clean.
    Invoke-Scenario 'nuget-json-invalido' 2 @{ 'nuget.out' = '{"version":1,"projects":[' } @('NuGet: relatorio JSON invalido') | Out-Null
    Invoke-Scenario 'nuget-vazio' 2 @{ 'nuget.out' = '' } @('NuGet: relatorio JSON invalido') | Out-Null
    Invoke-Scenario 'nuget-consulta-falhou' 2 @{ 'nuget.out' = (New-NuGetReport -Problems @(@{ level = 'error'
                    text = 'Unable to load the service index for source https://nuget.example.invalid/v3/index.json.' })) } @('NuGet: consulta incompleta') | Out-Null
    Invoke-Scenario 'nuget-sem-fontes' 2 @{ 'nuget.out' = (New-NuGetReport -Sources @()) } @('fontes consultadas') | Out-Null
    Invoke-Scenario 'nuget-projeto-ausente' 2 @{ 'nuget.out' = (New-NuGetReport -Projects @(@{ path = $projectPaths[0] })) } @('Fake.Tests.csproj') | Out-Null
    Invoke-Scenario 'nuget-versao' 2 @{ 'nuget.out' = (New-NuGetReport -Version 2) } @('versao do relatorio') | Out-Null
    Invoke-Scenario 'nuget-codigo' 2 @{ 'nuget.exit' = '1' } @('dotnet package list falhou') | Out-Null
    Invoke-Scenario 'restore-falhou' 2 @{ 'restore.exit' = '1' } @('dotnet restore falhou') | Out-Null
    Invoke-Scenario 'restore-sem-dados' 2 @{ 'restore.out' = 'warning NU1900: Error occurred while getting package vulnerability data' } @('NU1900') | Out-Null
    Invoke-Scenario 'restore-inconsistente' 2 @{ 'restore.out' = "warning NU1903: Package 'Fake.Transitive' 1.0.0 has a known high severity vulnerability" } `
        @('que o relatorio nao contem') | Out-Null
    Invoke-Scenario 'npm-consulta-falhou' 2 @{ 'npm.out' = '{"error":{"code":"ENOTFOUND","summary":"request to https://registry.example.invalid failed"}}'; 'npm.exit' = '1' } `
        @('npm (frontend): consulta falhou (ENOTFOUND)') | Out-Null
    Invoke-Scenario 'npm-json-invalido' 2 @{ 'npm.out' = 'npm warn config something' } @('npm (frontend): relatorio JSON invalido') | Out-Null
    Invoke-Scenario 'npm-sem-dev' 2 @{ 'npm.out' = (New-NpmReport -Dev 0) } @('dependencias de desenvolvimento') | Out-Null
    Invoke-Scenario 'npm-codigo-sem-vulnerabilidades' 2 @{ 'npm.exit' = '1' } @('sem vulnerabilidades no relatorio') | Out-Null
    # A failure elsewhere still reports the vulnerabilities found, but the result is incomplete.
    Invoke-Scenario 'combinado' 2 @{ 'nuget.out' = (New-NuGetReport -Projects @(@{ path = $projectPaths[0] },
                (New-VulnerableProject $projectPaths[1] 'transitivePackages' 'Fake.Transitive'))); 'npm.exit' = '1'; 'npm.out' = '' } `
        @('Fake.Transitive', 'nao prova ausencia') | Out-Null

    Write-Text (Join-Path $repo 'package.json') '{"name":"fake-root","devDependencies":{"fake-cli":"1.0.0"}}'
    Invoke-Scenario 'raiz-sem-lock' 2 -OutputContains @('npm (raiz): package-lock.json em falta') | Out-Null
    Write-Text (Join-Path $repo 'package.json') $rootManifest
}
finally {
    $resolvedWork = [IO.Path]::GetFullPath($workRoot)
    $expectedParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedWork.StartsWith($expectedParent + 'gf-audit-test-', [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedWork -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($errors.Count) {
    foreach ($message in $errors) { Write-Host $message -ForegroundColor Red }
    Write-Host "Testes da auditoria de dependencias: $($errors.Count) falha(s)." -ForegroundColor Red
    exit 1
}
Write-Host 'Testes da auditoria de dependencias: todos os cenarios aprovados.' -ForegroundColor Green
exit 0
