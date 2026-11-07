# Gate for known vulnerabilities in NuGet (direct and transitive) and npm (including dev) dependencies.
# Exit codes: 0 clean, 1 vulnerabilities found, 2 query failed or report invalid/incomplete.
# Exit code 0 from a tool is never taken as "clean": every report is parsed and checked.
[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [string]$ReportDirectory,
    # Overridable so the offline regressions can replace the tools with stubs.
    [string]$DotnetCommand = 'dotnet',
    [string]$NpmCommand = $(if ($env:OS -eq 'Windows_NT') { 'npm.cmd' } else { 'npm' })
)

$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding $false
$failures = New-Object System.Collections.Generic.List[string]
$findings = New-Object System.Collections.Generic.List[string]

function Get-Property {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Get-Items {
    param($Object, [string]$Name)
    $value = Get-Property $Object $Name
    if ($null -eq $value) { return , @() }
    return , @($value)
}

function Test-JsonObject {
    param($Value)
    return $Value -is [System.Management.Automation.PSCustomObject]
}

function Get-PropertyCount {
    param($Object)
    if (-not (Test-JsonObject $Object)) { return 0 }
    return @($Object.PSObject.Properties).Count
}

function Test-Count {
    param($Value)
    return ($Value -is [int] -or $Value -is [long]) -and $Value -ge 0
}

function ConvertFrom-Report {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
    try { return ($Text | ConvertFrom-Json) }
    catch { return $null }
}

function Save-Report {
    param([string]$FileName, [string]$Text)
    [IO.File]::WriteAllText((Join-Path $ReportDirectory $FileName), [string]$Text, $utf8)
}

function ConvertTo-ProcessArgument {
    param([string]$Value)
    if ($Value -eq '') { return '""' }
    if ($Value -notmatch '[\s"]') { return $Value }
    return '"' + (($Value -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

function Invoke-Tool {
    param([string]$Command, [string[]]$Arguments, [string]$WorkingDirectory)
    $prefix = $null
    if ($Command -like '*.ps1') {
        if (Test-Path -LiteralPath $Command -PathType Leaf) {
            $prefix = @([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName, '-NoProfile',
                '-ExecutionPolicy', 'Bypass', '-File', (Resolve-Path -LiteralPath $Command).Path)
        }
    }
    else {
        $found = Get-Command $Command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -ne $found) { $prefix = @($found.Path) }
    }
    if ($null -eq $prefix) {
        return [pscustomobject]@{ ExitCode = $null; Output = ''; ErrorText = "Comando nao encontrado: $Command" }
    }
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $prefix[0]
    $info.Arguments = (@(@($prefix | Select-Object -Skip 1) + $Arguments | ForEach-Object { ConvertTo-ProcessArgument $_ }) -join ' ')
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8
    $info.StandardErrorEncoding = [Text.Encoding]::UTF8
    # A first-run banner on stdout would corrupt the JSON report.
    $info.EnvironmentVariables['DOTNET_NOLOGO'] = '1'
    if ([IO.Path]::GetExtension($prefix[0]) -in @('.cmd', '.bat')) {
        # Invoke batch shims as data through PowerShell; never interpolate paths into cmd.exe text.
        $launcher = @'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$toolArgs = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:GF_AUDIT_ARGUMENTS)))
& $env:GF_AUDIT_COMMAND @toolArgs
exit $LASTEXITCODE
'@
        $info.FileName = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
        $info.Arguments = '-NoProfile -ExecutionPolicy Bypass -EncodedCommand ' +
            [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($launcher))
        $info.EnvironmentVariables['GF_AUDIT_COMMAND'] = $prefix[0]
        $info.EnvironmentVariables['GF_AUDIT_ARGUMENTS'] = [Convert]::ToBase64String(
            [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject @($Arguments) -Compress)))
    }
    try {
        $process = [Diagnostics.Process]::Start($info)
        $errorTask = $process.StandardError.ReadToEndAsync()
        $output = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        return [pscustomobject]@{ ExitCode = $process.ExitCode; Output = $output; ErrorText = $errorTask.Result }
    }
    catch {
        return [pscustomobject]@{ ExitCode = $null; Output = ''; ErrorText = $_.Exception.Message }
    }
}

function Test-NuGet {
    $solution = Join-Path $RepositoryRoot 'GabineteFlow.slnx'
    if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) { $failures.Add('NuGet: GabineteFlow.slnx nao encontrado.'); return }
    [xml]$solutionXml = [IO.File]::ReadAllText($solution)
    $expected = @($solutionXml.SelectNodes('//Project') | ForEach-Object {
            [IO.Path]::GetFullPath((Join-Path $RepositoryRoot $_.GetAttribute('Path')))
        })
    if ($expected.Count -eq 0) { $failures.Add('NuGet: a solucao nao tem projetos.'); return }

    # Forced so the audit is evaluated again; warnings stay warnings here so findings are reported, not a restore error.
    $restore = Invoke-Tool $DotnetCommand @('restore', $solution, '--force', '--disable-build-servers',
        '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low', '-p:TreatWarningsAsErrors=false') $RepositoryRoot
    $restoreLog = [string]$restore.Output + [string]$restore.ErrorText
    Save-Report 'nuget-restore.log' $restoreLog
    if ($restore.ExitCode -ne 0) { $failures.Add("NuGet: dotnet restore falhou (codigo $($restore.ExitCode))."); return }
    if ($restoreLog -match '\bNU190[05]\b') { $failures.Add('NuGet: o restore nao obteve dados de vulnerabilidades (NU1900/NU1905).') }
    $restoreReportsVulnerabilities = $restoreLog -match '\bNU190[1-4]\b'

    $list = Invoke-Tool $DotnetCommand @('package', 'list', '--project', $solution, '--vulnerable', '--include-transitive',
        '--format', 'json', '--output-version', '1', '--no-restore') $RepositoryRoot
    Save-Report 'nuget.json' $list.Output
    Save-Report 'nuget.stderr.txt' $list.ErrorText
    if ($list.ExitCode -ne 0) { $failures.Add("NuGet: dotnet package list falhou (codigo $($list.ExitCode))."); return }
    $report = ConvertFrom-Report $list.Output
    if (-not (Test-JsonObject $report)) { $failures.Add('NuGet: relatorio JSON invalido ou vazio.'); return }
    if ((Get-Property $report 'version') -ne 1) { $failures.Add('NuGet: versao do relatorio nao suportada.'); return }
    foreach ($problem in (Get-Items $report 'problems')) {
        if ((Get-Property $problem 'level') -ne 'info') {
            $failures.Add("NuGet: consulta incompleta ($(Get-Property $problem 'level')): $(Get-Property $problem 'text')")
        }
    }
    if ((Get-Items $report 'sources').Count -eq 0) { $failures.Add('NuGet: o relatorio nao indica fontes consultadas.') }

    $reported = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $before = $findings.Count
    foreach ($project in (Get-Items $report 'projects')) {
        $path = [string](Get-Property $project 'path')
        if (-not $path) { $failures.Add('NuGet: projeto sem caminho no relatorio.'); continue }
        [void]$reported.Add([IO.Path]::GetFullPath($path))
        foreach ($framework in (Get-Items $project 'frameworks')) {
            foreach ($kind in @(@('topLevelPackages', 'direta'), @('transitivePackages', 'transitiva'))) {
                foreach ($package in (Get-Items $framework $kind[0])) {
                    $severities = @((Get-Items $package 'vulnerabilities') | ForEach-Object { "$(Get-Property $_ 'severity') $(Get-Property $_ 'advisoryurl')" }) -join '; '
                    $findings.Add("NuGet $($kind[1]): $(Get-Property $package 'id') $(Get-Property $package 'resolvedVersion') em $([IO.Path]::GetFileName($path)) [$(Get-Property $framework 'framework')] $severities")
                }
            }
        }
    }
    foreach ($path in $expected) {
        if (-not $reported.Contains($path)) { $failures.Add("NuGet: projeto ausente do relatorio: $([IO.Path]::GetFileName($path))") }
    }
    if ($restoreReportsVulnerabilities -and $findings.Count -eq $before) {
        $failures.Add('NuGet: o restore indicou vulnerabilidades (NU1901-NU1904) que o relatorio nao contem.')
    }
}

function Test-Npm {
    param([string]$Relative, [string]$Name, [bool]$Required)
    $directory = if ($Relative) { Join-Path $RepositoryRoot $Relative } else { $RepositoryRoot }
    $manifestPath = Join-Path $directory 'package.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        if ($Required) { $failures.Add("npm ($Name): package.json nao encontrado.") }
        return
    }
    $manifest = ConvertFrom-Report ([IO.File]::ReadAllText($manifestPath))
    if (-not (Test-JsonObject $manifest)) { $failures.Add("npm ($Name): package.json invalido."); return }
    $declared = 0
    foreach ($field in @('dependencies', 'devDependencies', 'optionalDependencies', 'peerDependencies')) {
        $declared += Get-PropertyCount (Get-Property $manifest $field)
    }
    $hasDev = (Get-PropertyCount (Get-Property $manifest 'devDependencies')) -gt 0
    if ($declared -eq 0) { Write-Host "npm ($Name): sem dependencias declaradas; nada a auditar."; return }
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'package-lock.json') -PathType Leaf)) {
        $failures.Add("npm ($Name): package-lock.json em falta; a arvore transitiva nao pode ser auditada.")
        return
    }

    $audit = Invoke-Tool $NpmCommand @('audit', '--json', '--package-lock-only', '--include=dev') $directory
    Save-Report "npm-$Name.json" $audit.Output
    Save-Report "npm-$Name.stderr.txt" $audit.ErrorText
    if ($null -eq $audit.ExitCode) { $failures.Add("npm ($Name): $($audit.ErrorText)"); return }
    $report = ConvertFrom-Report $audit.Output
    if (-not (Test-JsonObject $report)) { $failures.Add("npm ($Name): relatorio JSON invalido ou vazio (codigo $($audit.ExitCode))."); return }
    $errorInfo = Get-Property $report 'error'
    if ($null -ne $errorInfo) {
        $summary = ([string](Get-Property $errorInfo 'summary') -split "`n")[0]
        $failures.Add("npm ($Name): consulta falhou ($(Get-Property $errorInfo 'code')): $summary")
        return
    }
    if ((Get-Property $report 'auditReportVersion') -ne 2) { $failures.Add("npm ($Name): versao do relatorio nao suportada."); return }
    $metadata = Get-Property $report 'metadata'
    $total = Get-Property (Get-Property $metadata 'vulnerabilities') 'total'
    $dependencies = Get-Property $metadata 'dependencies'
    $dependencyTotal = Get-Property $dependencies 'total'
    $devTotal = Get-Property $dependencies 'dev'
    $vulnerabilities = Get-Property $report 'vulnerabilities'
    if (-not (Test-Count $total) -or -not (Test-Count $dependencyTotal) -or $dependencyTotal -eq 0 -or -not (Test-JsonObject $vulnerabilities)) {
        $failures.Add("npm ($Name): relatorio incompleto (metadados em falta ou sem dependencias).")
        return
    }
    if ($hasDev -and (-not (Test-Count $devTotal) -or $devTotal -eq 0)) {
        $failures.Add("npm ($Name): o relatorio nao inclui as dependencias de desenvolvimento.")
        return
    }
    $entries = @($vulnerabilities.PSObject.Properties)
    foreach ($entry in $entries) {
        $kind = if ((Get-Property $entry.Value 'isDirect') -eq $true) { 'direta' } else { 'transitiva' }
        $findings.Add("npm ($Name) ${kind}: $($entry.Name) ($(Get-Property $entry.Value 'severity'))")
    }
    if ($entries.Count -eq 0 -and $total -gt 0) { $findings.Add("npm ($Name): $total vulnerabilidades sem detalhe no relatorio.") }
    if ($entries.Count -eq 0 -and $total -eq 0 -and $audit.ExitCode -ne 0) {
        $failures.Add("npm ($Name): npm audit terminou com codigo $($audit.ExitCode) sem vulnerabilidades no relatorio.")
    }
}

try {
    if (-not $RepositoryRoot) { $RepositoryRoot = Split-Path $PSScriptRoot -Parent }
    $RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
    if (-not $ReportDirectory) {
        $stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        $ReportDirectory = Join-Path (Join-Path (Join-Path $RepositoryRoot '.local') 'dependency-audit') $stamp
    }
    New-Item -ItemType Directory -Force -Path $ReportDirectory | Out-Null
    $ReportDirectory = (Resolve-Path -LiteralPath $ReportDirectory).Path
    Write-Host 'Auditoria de dependencias: NuGet (diretas e transitivas) e npm (incluindo desenvolvimento).'

    Test-NuGet
    # The root manifest only holds Postman scripts today; it is audited as soon as it declares dependencies.
    Test-Npm -Relative '' -Name 'raiz' -Required $false
    Test-Npm -Relative 'frontend' -Name 'frontend' -Required $true
}
catch {
    $failures.Add("Auditoria interrompida: $($_.Exception.Message)")
}

$status = if ($failures.Count) { 'falha da consulta' } elseif ($findings.Count) { 'vulnerabilidades' } else { 'limpo' }
$summary = @("Data: $((Get-Date).ToString('o'))", "Resultado: $status") + @($findings | ForEach-Object { "Vulnerabilidade: $_" }) + @($failures | ForEach-Object { "Falha: $_" })
if ($ReportDirectory -and (Test-Path -LiteralPath $ReportDirectory)) {
    Save-Report 'resumo.txt' (($summary -join [Environment]::NewLine) + [Environment]::NewLine)
    Write-Host "Relatorios: $ReportDirectory"
}
foreach ($finding in $findings) { Write-Host "Vulnerabilidade: $finding" -ForegroundColor Yellow }
foreach ($failure in $failures) { Write-Host "Falha: $failure" -ForegroundColor Red }
if ($failures.Count) {
    Write-Host 'Auditoria de dependencias incompleta: o resultado nao prova ausencia de vulnerabilidades.' -ForegroundColor Red
    exit 2
}
if ($findings.Count) {
    Write-Host "Auditoria de dependencias: $($findings.Count) pacote(s) com vulnerabilidades conhecidas." -ForegroundColor Red
    exit 1
}
Write-Host 'Auditoria de dependencias: sem vulnerabilidades conhecidas nas fontes consultadas.' -ForegroundColor Green
exit 0
