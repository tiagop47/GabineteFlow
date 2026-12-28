[CmdletBinding()]
param(
    [switch]$RequireClean,
    [switch]$Rapido,
    [switch]$Completo,
    [switch]$Auto,
    [string]$BaseRef = '',
    [switch]$DryRun,
    # Test/override hooks for offline regression tests (scripts/tests/Validar.Tests.ps1).
    [string]$RepositoryRoot = '',
    [string]$GitCommand = 'git',
    [string]$DotnetCommand = 'dotnet',
    [string]$NpmCommand = '',
    [string]$DockerCommand = 'docker'
)

$ErrorActionPreference = 'Stop'
$overallStopwatch = [Diagnostics.Stopwatch]::StartNew()
$taskRoot = if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    Split-Path $PSScriptRoot -Parent
}
else {
    [IO.Path]::GetFullPath($RepositoryRoot)
}
$resolvedNpmCommand = if (-not [string]::IsNullOrWhiteSpace($NpmCommand)) {
    $NpmCommand
}
elseif ($env:OS -eq 'Windows_NT') {
    'npm.cmd'
}
else {
    'npm'
}

$ownedContainer = 'gf-validation-' + [Guid]::NewGuid().ToString('N')
$ownedMariaDb = 'gf-validation-xd-' + [Guid]::NewGuid().ToString('N')
$savedEnvironment = @{}
foreach ($name in @('GABINETEFLOW_TEST_POSTGRES', 'GABINETEFLOW_TEST_XD_MARIADB', 'DOTNET_PROCESSOR_COUNT', 'MSBUILDDISABLENODEREUSE')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$initialHead = $null
$containerRequested = $false
$exitCode = 1
$stepTimings = New-Object System.Collections.Generic.List[object]

function ConvertTo-ProcessArgument {
    param([string]$Value)
    if ($null -eq $Value -or $Value -eq '') { return '""' }
    if ($Value -notmatch '[\s"]') { return $Value }
    return '"' + (($Value -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

function Invoke-ExternalProcess {
    param(
        [string]$Command,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = (Get-Location).Path,
        [hashtable]$EnvironmentOverrides = @{}
    )
    $prefix = $null
    if ($Command -like '*.ps1') {
        if (Test-Path -LiteralPath $Command -PathType Leaf) {
            $prefix = @(
                [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName,
                '-NoProfile',
                '-ExecutionPolicy', 'Bypass',
                '-File', (Resolve-Path -LiteralPath $Command).Path
            )
        }
    }
    else {
        $found = Get-Command $Command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -ne $found) { $prefix = @($found.Path) }
    }
    if ($null -eq $prefix) {
        return [pscustomobject]@{
            ExitCode  = -1
            Output    = ''
            ErrorText = "Comando nao encontrado: $Command"
        }
    }

    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $prefix[0]
    $allArgs = @(@($prefix | Select-Object -Skip 1) + @($Arguments))
    $info.Arguments = (@($allArgs | ForEach-Object { ConvertTo-ProcessArgument ([string]$_) }) -join ' ')
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8
    $info.StandardErrorEncoding = [Text.Encoding]::UTF8

    if ([IO.Path]::GetExtension($prefix[0]) -in @('.cmd', '.bat')) {
        # Invoke batch shims as data through PowerShell; never interpolate paths into cmd.exe text.
        $launcher = @'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$rawJson = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:GF_VAL_ARGUMENTS))
$toolArgs = if ($rawJson -eq '[]') { @() } else { @(ConvertFrom-Json $rawJson) }
& $env:GF_VAL_COMMAND @toolArgs
exit $LASTEXITCODE
'@
        $info.FileName = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
        $info.Arguments = '-NoProfile -ExecutionPolicy Bypass -EncodedCommand ' +
            [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($launcher))
        $info.EnvironmentVariables['GF_VAL_COMMAND'] = $prefix[0]
        $info.EnvironmentVariables['GF_VAL_ARGUMENTS'] = [Convert]::ToBase64String(
            [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject @($Arguments) -Compress)))
    }

    foreach ($key in $EnvironmentOverrides.Keys) {
        $val = $EnvironmentOverrides[$key]
        if ($null -eq $val) {
            if ($info.EnvironmentVariables.ContainsKey($key)) { $info.EnvironmentVariables.Remove($key) }
        }
        else {
            $info.EnvironmentVariables[$key] = [string]$val
        }
    }

    $process = $null
    try {
        $process = [Diagnostics.Process]::Start($info)
        $errorTask = $process.StandardError.ReadToEndAsync()
        $output = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        return [pscustomobject]@{
            ExitCode  = $process.ExitCode
            Output    = $output
            ErrorText = $errorTask.Result
        }
    }
    catch {
        return [pscustomobject]@{
            ExitCode  = -1
            Output    = ''
            ErrorText = $_.Exception.Message
        }
    }
    finally {
        if ($null -ne $process) { $process.Dispose() }
    }
}

function Get-FileSha256 {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try {
            $hashBytes = $sha.ComputeHash($stream)
            return ([BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
        }
        finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }
}

function Add-StepTiming {
    param(
        [string]$Name,
        [string]$Status,
        [double]$Seconds,
        [string]$Note = ''
    )
    $stepTimings.Add([pscustomobject]@{
        Name    = $Name
        Status  = $Status
        Seconds = $Seconds
        Note    = $Note
    })
}

function Write-StepOutput {
    param(
        [string]$Header,
        [string]$Output,
        [string]$ErrorText
    )
    $hasOut = -not [string]::IsNullOrWhiteSpace($Output)
    $hasErr = -not [string]::IsNullOrWhiteSpace($ErrorText)
    if ($hasOut -or $hasErr) {
        Write-Host "--- $Header ---" -ForegroundColor DarkCyan
        if ($hasOut) { Write-Host $Output.TrimEnd("`r", "`n") }
        if ($hasErr) { Write-Host $ErrorText.TrimEnd("`r", "`n") }
    }
}

function Invoke-TimedCheck {
    param(
        [string]$Name,
        [string]$Command,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = $taskRoot,
        [hashtable]$EnvironmentOverrides = @{},
        [switch]$QuietOnSuccess
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $res = Invoke-ExternalProcess -Command $Command -Arguments $Arguments -WorkingDirectory $WorkingDirectory -EnvironmentOverrides $EnvironmentOverrides
    $sw.Stop()
    $secs = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
    if ($res.ExitCode -ne 0) {
        Write-StepOutput -Header "$Name (FALHOU, codigo $($res.ExitCode))" -Output $res.Output -ErrorText $res.ErrorText
        Add-StepTiming -Name $Name -Status 'FALHOU' -Seconds $secs -Note "codigo $($res.ExitCode)"
        throw "Falhou: $Name (codigo $($res.ExitCode))."
    }
    if (-not $QuietOnSuccess) {
        Write-StepOutput -Header "$Name (${secs}s)" -Output $res.Output -ErrorText $res.ErrorText
    }
    Add-StepTiming -Name $Name -Status 'OK' -Seconds $secs
    return $res
}

function Assert-Clean {
    # Compare normalized content: generated files may only change LF/CRLF on Windows.
    $diffRes = Invoke-ExternalProcess -Command $GitCommand -Arguments @('diff', '--quiet', 'HEAD', '--') -WorkingDirectory $taskRoot
    if ($diffRes.ExitCode -gt 1 -or $diffRes.ExitCode -lt 0) {
        throw 'Nao foi possivel comparar a arvore Git.'
    }
    $untrackedRes = Invoke-ExternalProcess -Command $GitCommand -Arguments @('ls-files', '--others', '--exclude-standard') -WorkingDirectory $taskRoot
    if ($untrackedRes.ExitCode -ne 0) {
        throw 'Nao foi possivel verificar ficheiros novos.'
    }
    $hasUntracked = -not [string]::IsNullOrWhiteSpace($untrackedRes.Output)
    if ($diffRes.ExitCode -eq 1 -or $hasUntracked) {
        throw 'O push exige todas as alteracoes guardadas num commit antes da validacao.'
    }
}

function Get-ChangedFiles {
    param([string]$RequestedBaseRef)

    $resolvedBaseLabel = ''
    $baseCommit = $null

    if (-not [string]::IsNullOrWhiteSpace($RequestedBaseRef)) {
        $mb = Invoke-ExternalProcess -Command $GitCommand -Arguments @('merge-base', 'HEAD', $RequestedBaseRef) -WorkingDirectory $taskRoot
        if ($mb.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($mb.Output)) {
            $baseCommit = $mb.Output.Trim()
            $resolvedBaseLabel = "merge-base(HEAD, $RequestedBaseRef) [$($baseCommit.Substring(0, [Math]::Min(8, $baseCommit.Length)))]"
        }
        else {
            $rev = Invoke-ExternalProcess -Command $GitCommand -Arguments @('rev-parse', '--verify', $RequestedBaseRef) -WorkingDirectory $taskRoot
            if ($rev.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($rev.Output)) {
                throw "BaseRef invalida ou inexistente: $RequestedBaseRef"
            }
            $baseCommit = $rev.Output.Trim()
            $resolvedBaseLabel = "$RequestedBaseRef [$($baseCommit.Substring(0, [Math]::Min(8, $baseCommit.Length)))]"
        }
    }
    else {
        foreach ($candidate in @('@{upstream}', 'main', 'origin/main')) {
            $mb = Invoke-ExternalProcess -Command $GitCommand -Arguments @('merge-base', 'HEAD', $candidate) -WorkingDirectory $taskRoot
            if ($mb.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($mb.Output)) {
                $baseCommit = $mb.Output.Trim()
                $resolvedBaseLabel = "merge-base(HEAD, $candidate) [$($baseCommit.Substring(0, [Math]::Min(8, $baseCommit.Length)))]"
                break
            }
        }
        if ($null -eq $baseCommit) {
            $resolvedBaseLabel = 'HEAD (apenas alteracoes locais)'
        }
    }

    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $queries = New-Object System.Collections.Generic.List[object]
    if ($null -ne $baseCommit) {
        $queries.Add(@('-c', 'core.quotepath=false', 'diff', '--name-only', $baseCommit, 'HEAD'))
    }
    $queries.Add(@('-c', 'core.quotepath=false', 'diff', '--name-only'))
    $queries.Add(@('-c', 'core.quotepath=false', 'diff', '--cached', '--name-only'))
    $queries.Add(@('-c', 'core.quotepath=false', 'ls-files', '--others', '--exclude-standard'))

    foreach ($q in $queries) {
        $res = Invoke-ExternalProcess -Command $GitCommand -Arguments $q -WorkingDirectory $taskRoot
        if ($res.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($res.Output)) {
            foreach ($line in ($res.Output -split "`r?`n")) {
                $clean = $line.Trim().Replace('\', '/')
                if (-not [string]::IsNullOrWhiteSpace($clean)) {
                    [void]$set.Add($clean)
                }
            }
        }
    }

    $sorted = @($set | Sort-Object)
    return [pscustomobject]@{
        BaseLabel = $resolvedBaseLabel
        BaseHash  = $baseCommit
        Files     = $sorted
    }
}

function Test-IsReparsePoint {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    return (([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Get-NpmCiFingerprint {
    param([string]$FrontendDir)
    $pkgFile = Join-Path $FrontendDir 'package.json'
    $lockFile = Join-Path $FrontendDir 'package-lock.json'
    $npmInternalLock = Join-Path (Join-Path $FrontendDir 'node_modules') '.package-lock.json'
    if (-not (Test-Path -LiteralPath $pkgFile -PathType Leaf)) { return $null }
    if (-not (Test-Path -LiteralPath $lockFile -PathType Leaf)) { return $null }
    if (-not (Test-Path -LiteralPath $npmInternalLock -PathType Leaf)) { return $null }
    $pkgHash = Get-FileSha256 -Path $pkgFile
    $lockHash = Get-FileSha256 -Path $lockFile
    $internalHash = Get-FileSha256 -Path $npmInternalLock
    return "package.json=$pkgHash`npackage-lock.json=$lockHash`nnode_modules/.package-lock.json=$internalHash"
}

function Test-NpmCiCanSkip {
    param([string]$FrontendDir)
    $pkgFile = Join-Path $FrontendDir 'package.json'
    $lockFile = Join-Path $FrontendDir 'package-lock.json'
    $nodeModules = Join-Path $FrontendDir 'node_modules'
    $npmInternalLock = Join-Path $nodeModules '.package-lock.json'
    $markerFile = Join-Path $nodeModules '.validar-lock.sha256'

    if (-not (Test-Path -LiteralPath $pkgFile -PathType Leaf)) {
        return [pscustomobject]@{ CanSkip = $false; IsJunction = $false; Reason = 'package.json ausente'; MarkerPath = $markerFile }
    }
    if (-not (Test-Path -LiteralPath $lockFile -PathType Leaf)) {
        return [pscustomobject]@{ CanSkip = $false; IsJunction = $false; Reason = 'package-lock.json ausente'; MarkerPath = $markerFile }
    }
    if (-not (Test-Path -LiteralPath $nodeModules -PathType Container)) {
        return [pscustomobject]@{ CanSkip = $false; IsJunction = $false; Reason = 'node_modules ausente'; MarkerPath = $markerFile }
    }
    if (Test-IsReparsePoint -Path $nodeModules) {
        return [pscustomobject]@{ CanSkip = $false; IsJunction = $true; Reason = 'node_modules e uma juncao/symlink (proibido; use npm ci proprio)'; MarkerPath = $markerFile }
    }
    if (-not (Test-Path -LiteralPath $npmInternalLock -PathType Leaf)) {
        return [pscustomobject]@{ CanSkip = $false; IsJunction = $false; Reason = 'node_modules sem .package-lock.json'; MarkerPath = $markerFile }
    }
    if (-not (Test-Path -LiteralPath $markerFile -PathType Leaf)) {
        return [pscustomobject]@{ CanSkip = $false; IsJunction = $false; Reason = 'marcador de hash ausente'; MarkerPath = $markerFile }
    }
    $currentFingerprint = Get-NpmCiFingerprint -FrontendDir $FrontendDir
    $stored = ([IO.File]::ReadAllText($markerFile)).Replace("`r`n", "`n").Trim()
    if ($null -ne $currentFingerprint -and $stored -ceq $currentFingerprint) {
        return [pscustomobject]@{ CanSkip = $true; IsJunction = $false; Reason = 'package.json, package-lock.json e node_modules/.package-lock.json inalterados'; MarkerPath = $markerFile }
    }
    return [pscustomobject]@{ CanSkip = $false; IsJunction = $false; Reason = 'conteudo de dependencias ou node_modules alterado'; MarkerPath = $markerFile }
}

function Invoke-ParallelLanes {
    param(
        [hashtable[]]$Lanes
    )
    if ($Lanes.Count -eq 0) { return }

    $iss = [System.Management.Automation.Runspaces.InitialSessionState]::CreateDefault()
    foreach ($fnName in @('ConvertTo-ProcessArgument', 'Invoke-ExternalProcess', 'Get-FileSha256', 'Test-IsReparsePoint', 'Get-NpmCiFingerprint', 'Test-NpmCiCanSkip')) {
        $def = (Get-Item "Function:$fnName").Definition
        $iss.Commands.Add((New-Object System.Management.Automation.Runspaces.SessionStateFunctionEntry -ArgumentList $fnName, $def))
    }

    $pool = [RunspaceFactory]::CreateRunspacePool(1, [Math]::Max(1, $Lanes.Count), $iss, $Host)
    $pool.Open()
    $handles = New-Object System.Collections.Generic.List[object]

    try {
        foreach ($lane in $Lanes) {
            $ps = [PowerShell]::Create()
            $ps.RunspacePool = $pool
            [void]$ps.AddScript($lane.ScriptBlock)
            foreach ($argKey in $lane.Parameters.Keys) {
                [void]$ps.AddParameter($argKey, $lane.Parameters[$argKey])
            }
            $async = $ps.BeginInvoke()
            $handles.Add([pscustomobject]@{
                Name  = $lane.Name
                PS    = $ps
                Async = $async
            })
        }

        while ($true) {
            $allDone = $true
            foreach ($h in $handles) {
                if (-not $h.Async.IsCompleted) { $allDone = $false; break }
            }
            if ($allDone) { break }
            Start-Sleep -Milliseconds 150
        }

        $laneFailures = New-Object System.Collections.Generic.List[string]
        foreach ($h in $handles) {
            Write-Host "=== Grupo paralelo: $($h.Name) ===" -ForegroundColor Cyan
            try {
                $results = $h.PS.EndInvoke($h.Async)
                foreach ($step in $results) {
                    if ($null -eq $step) { continue }
                    Add-StepTiming -Name $step.Name -Status $step.Status -Seconds $step.Seconds -Note $step.Note
                    $header = if ([string]::IsNullOrWhiteSpace($step.Note)) {
                        "$($step.Name) [$($step.Status), $($step.Seconds)s]"
                    }
                    else {
                        "$($step.Name) [$($step.Status), $($step.Seconds)s - $($step.Note)]"
                    }
                    Write-StepOutput -Header $header -Output $step.Output -ErrorText $step.ErrorText
                    if ($step.Status -eq 'FALHOU') {
                        $laneFailures.Add("$($step.Name) ($($step.Note))")
                    }
                }
                if ($h.PS.HadErrors) {
                    foreach ($err in $h.PS.Streams.Error) {
                        Write-Host $err.ToString() -ForegroundColor Red
                        $laneFailures.Add("$($h.Name): $($err.Exception.Message)")
                    }
                }
            }
            catch {
                Write-Host $_.Exception.Message -ForegroundColor Red
                $laneFailures.Add("$($h.Name): $($_.Exception.Message)")
            }
            finally {
                $h.PS.Dispose()
            }
        }

        if ($laneFailures.Count -gt 0) {
            throw ("Falharam passos em paralelo: " + ($laneFailures -join '; '))
        }
    }
    finally {
        $pool.Close()
        $pool.Dispose()
    }
}

function Get-RapidoPlan {
    param([string[]]$ChangedFiles)

    $changedPs1 = New-Object System.Collections.Generic.List[string]
    $runAuditTests = $false
    $runValidarTests = $false
    $backendChanged = $false
    $backendCsFiles = New-Object System.Collections.Generic.List[string]
    $backendFullFormat = $false
    $buildProjects = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $unitTestProjects = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $specificTestFilters = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $broadBackendChange = $false
    $skippedIntegrationNotes = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    $frontendChanged = $false
    $frontendSpecs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $frontendBroadChange = $false
    $deployChanged = $false

    foreach ($file in $ChangedFiles) {
        if ($file -like 'scripts/*.ps1' -or $file -like 'scripts/tests/*.ps1') {
            $full = Join-Path $taskRoot ($file -replace '/', [IO.Path]::DirectorySeparatorChar)
            if (Test-Path -LiteralPath $full -PathType Leaf) { $changedPs1.Add($file) }
            if ($file -eq 'scripts/Auditar-Dependencias.ps1' -or $file -eq 'scripts/tests/Auditar-Dependencias.Tests.ps1') {
                $runAuditTests = $true
            }
            if ($file -eq 'scripts/Validar.ps1' -or $file -eq 'scripts/tests/Validar.Tests.ps1') {
                $runValidarTests = $true
            }
        }

        if ($file -like 'deploy/*') {
            $deployChanged = $true
        }

        if ($file -eq 'GabineteFlow.slnx' -or $file -like 'backend/*') {
            $backendChanged = $true
            if ($file -like '*.cs') {
                $full = Join-Path $taskRoot ($file -replace '/', [IO.Path]::DirectorySeparatorChar)
                if (Test-Path -LiteralPath $full -PathType Leaf) {
                    $backendCsFiles.Add(($file -replace '^backend/', ''))
                }
            }
            elseif ($file -like '*.csproj' -or $file -like 'backend/Directory.Build.props' -or $file -like 'backend/.config/*' -or $file -eq 'GabineteFlow.slnx') {
                $backendFullFormat = $true
            }

            if ($file -like 'backend/src/Core/GabineteFlow.Domain/*') {
                $broadBackendChange = $true
                [void]$unitTestProjects.Add('backend/Tests/Domain.Tests/Domain.Tests.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Infrastructure.Tests/Infrastructure.Tests.csproj')
            }
            elseif ($file -like 'backend/src/Modules/Communications/GabineteFlow.Communications/*') {
                $broadBackendChange = $true
                [void]$unitTestProjects.Add('backend/Tests/Domain.Tests/Domain.Tests.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
            }
            elseif ($file -like 'backend/src/Modules/Scheduling/GabineteFlow.Scheduling/*' -or $file -like 'backend/src/Core/GabineteFlow.Application/*') {
                $broadBackendChange = $true
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
            }
            elseif ($file -like 'backend/src/Core/GabineteFlow.Infrastructure/*') {
                $broadBackendChange = $true
                [void]$unitTestProjects.Add('backend/Tests/Infrastructure.Tests/Infrastructure.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Infrastructure.Integration.Tests requer contentores PostgreSQL/MariaDB')
            }
            elseif ($file -like 'backend/src/Hosts/GabineteFlow.Api/*') {
                $broadBackendChange = $true
                [void]$buildProjects.Add('backend/src/Hosts/GabineteFlow.Api/GabineteFlow.Api.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Api.Integration.Tests requer contentor PostgreSQL')
            }
            elseif ($file -like 'backend/src/Hosts/GabineteFlow.Admin.*' -or $file -like 'backend/src/Modules/Admin/*') {
                [void]$buildProjects.Add('backend/src/Hosts/GabineteFlow.Admin.Api/GabineteFlow.Admin.Api.csproj')
                [void]$buildProjects.Add('backend/Tests/Admin.Tests/Admin.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Admin.Tests requer PostgreSQL no fixture')
            }
            elseif ($file -like 'backend/src/Modules/Invoicing/*') {
                $broadBackendChange = $true
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Infrastructure.Integration.Tests requer contentores PostgreSQL/MariaDB')
            }
            elseif ($file -like 'backend/src/Hosts/GabineteFlow.Hosting/*' -or $file -like 'backend/src/Core/GabineteFlow.Persistence.Postgres/*') {
                $broadBackendChange = $true
                [void]$buildProjects.Add('backend/src/Hosts/GabineteFlow.Api/GabineteFlow.Api.csproj')
                [void]$buildProjects.Add('backend/src/Hosts/GabineteFlow.Admin.Api/GabineteFlow.Admin.Api.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Infrastructure.Tests/Infrastructure.Tests.csproj')
            }
            elseif ($file -like 'backend/Tests/Domain.Tests/*') {
                [void]$unitTestProjects.Add('backend/Tests/Domain.Tests/Domain.Tests.csproj')
                $fullTest = Join-Path $taskRoot ($file -replace '/', [IO.Path]::DirectorySeparatorChar)
                if ($file -match '/([^/]+Tests)\.cs$' -and (Test-Path -LiteralPath $fullTest -PathType Leaf)) { [void]$specificTestFilters.Add("FullyQualifiedName~$($Matches[1])") } else { $broadBackendChange = $true }
            }
            elseif ($file -like 'backend/Tests/Application.Tests/*') {
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
                $fullTest = Join-Path $taskRoot ($file -replace '/', [IO.Path]::DirectorySeparatorChar)
                if ($file -match '/([^/]+Tests)\.cs$' -and (Test-Path -LiteralPath $fullTest -PathType Leaf)) { [void]$specificTestFilters.Add("FullyQualifiedName~$($Matches[1])") } else { $broadBackendChange = $true }
            }
            elseif ($file -like 'backend/Tests/Infrastructure.Tests/*') {
                [void]$unitTestProjects.Add('backend/Tests/Infrastructure.Tests/Infrastructure.Tests.csproj')
                $fullTest = Join-Path $taskRoot ($file -replace '/', [IO.Path]::DirectorySeparatorChar)
                if ($file -match '/([^/]+Tests)\.cs$' -and (Test-Path -LiteralPath $fullTest -PathType Leaf)) { [void]$specificTestFilters.Add("FullyQualifiedName~$($Matches[1])") } else { $broadBackendChange = $true }
            }
            elseif ($file -like 'backend/Tests/Api.Integration.Tests/*') {
                [void]$buildProjects.Add('backend/Tests/Api.Integration.Tests/Api.Integration.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Api.Integration.Tests requer contentor PostgreSQL')
            }
            elseif ($file -like 'backend/Tests/Infrastructure.Integration.Tests/*') {
                [void]$buildProjects.Add('backend/Tests/Infrastructure.Integration.Tests/Infrastructure.Integration.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Infrastructure.Integration.Tests requer contentores PostgreSQL/MariaDB')
            }
            elseif ($file -like 'backend/Tests/Admin.Tests/*') {
                [void]$buildProjects.Add('backend/Tests/Admin.Tests/Admin.Tests.csproj')
                [void]$skippedIntegrationNotes.Add('Admin.Tests requer PostgreSQL no fixture')
            }
            else {
                $broadBackendChange = $true
                [void]$unitTestProjects.Add('backend/Tests/Domain.Tests/Domain.Tests.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Application.Tests/Application.Tests.csproj')
                [void]$unitTestProjects.Add('backend/Tests/Infrastructure.Tests/Infrastructure.Tests.csproj')
            }
        }

        if ($file -like 'frontend/*') {
            $frontendChanged = $true
            $relFrontend = $file -replace '^frontend/', ''
            if ($relFrontend -match '\.spec\.ts$') {
                $fullSpec = Join-Path (Join-Path $taskRoot 'frontend') ($relFrontend -replace '/', [IO.Path]::DirectorySeparatorChar)
                if (Test-Path -LiteralPath $fullSpec -PathType Leaf) {
                    [void]$frontendSpecs.Add($relFrontend)
                }
            }
            elseif ($relFrontend -match '^src/.*\.ts$') {
                $candidateSpec = $relFrontend -replace '\.ts$', '.spec.ts'
                $fullSpec = Join-Path (Join-Path $taskRoot 'frontend') ($candidateSpec -replace '/', [IO.Path]::DirectorySeparatorChar)
                if (Test-Path -LiteralPath $fullSpec -PathType Leaf) {
                    [void]$frontendSpecs.Add($candidateSpec)
                }
                else {
                    $frontendBroadChange = $true
                }
            }
            else {
                $frontendBroadChange = $true
            }
        }
    }

    # Any unit test project already compiles its referenced src projects; remove duplicates from build-only list.
    foreach ($tp in $unitTestProjects) { [void]$buildProjects.Remove($tp) }

    $dotnetFilter = ''
    if (-not $broadBackendChange -and $specificTestFilters.Count -gt 0 -and $specificTestFilters.Count -le 10) {
        $dotnetFilter = (@($specificTestFilters | Sort-Object) -join '|')
    }

    return [pscustomobject]@{
        ChangedPs1              = @($changedPs1 | Sort-Object)
        RunAuditTests           = $runAuditTests
        RunValidarTests         = $runValidarTests
        BackendChanged          = $backendChanged
        BackendCsFiles          = @($backendCsFiles | Sort-Object -Unique)
        BackendFullFormat       = $backendFullFormat
        BuildOnlyProjects       = @($buildProjects | Sort-Object)
        UnitTestProjects        = @($unitTestProjects | Sort-Object)
        DotnetFilter            = $dotnetFilter
        SkippedIntegrationNotes = @($skippedIntegrationNotes | Sort-Object)
        FrontendChanged         = $frontendChanged
        FrontendSpecs           = @($frontendSpecs | Sort-Object)
        FrontendBroadChange     = $frontendBroadChange
        DeployChanged           = $deployChanged
    }
}

function Get-AutoModeDecision {
    param(
        [object]$Changes,
        [string]$RepoRoot
    )
    $escalations = New-Object System.Collections.Generic.List[object]

    if ($null -eq $Changes.BaseHash -or $Changes.Files.Count -eq 0) {
        $reason = if ($null -eq $Changes.BaseHash) {
            'sem base Git (upstream/main) para comparar'
        }
        else {
            'sem ficheiros alterados face a base (escalar por seguranca)'
        }
        $escalations.Add([pscustomobject]@{ File = '(base/diff)'; Reason = $reason })
        return [pscustomobject]@{
            Mode        = 'completo'
            Escalations = $escalations.ToArray()
        }
    }

    foreach ($file in $Changes.Files) {
        # 1. Docs, markdown, PNG snapshots, visual e2e.
        if ($file -match '^(?i)docs/' -or $file -match '(?i)\.md$' -or $file -match '(?i)\.png$' -or $file -match '^(?i)frontend/e2e/visual/') {
            continue
        }

        # 2. Pure UI templates and stylesheets under frontend/src/app/features/.
        if ($file -match '^(?i)frontend/src/app/features/.+\.(html|css|scss)$') {
            continue
        }

        # 3. Component .ts under frontend/src/app/features/ without sensitive domain or core/api/auth/guards/interceptors imports.
        if ($file -match '^(?i)frontend/src/app/features/.+\.ts$') {
            if ($file -match '(?i)(^|/)(sms|cash|cash-register|scheduling|smart-scheduling)(/|[._-])') {
                $escalations.Add([pscustomobject]@{ File = $file; Reason = 'area sensivel (SMS/cash/scheduling)' })
                continue
            }
            if ($file -match '(?i)(^|[._-])(api|auth|guards?|interceptors?|service)s?\.ts$') {
                $escalations.Add([pscustomobject]@{ File = $file; Reason = 'ficheiro de servico/api/auth/guard/interceptor' })
                continue
            }
            $fullPath = Join-Path $RepoRoot ($file -replace '/', [IO.Path]::DirectorySeparatorChar)
            if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
                $escalations.Add([pscustomobject]@{ File = $file; Reason = 'ficheiro .ts removido (nao verificavel)' })
                continue
            }
            $content = [IO.File]::ReadAllText($fullPath)
            $importMatches = [regex]::Matches($content, '(?im)\bfrom\s+[''"]([^''"]+)[''"]|\bimport\s*(?:\(\s*)?[''"]([^''"]+)[''"]')
            $blockedImport = $null
            foreach ($m in $importMatches) {
                $spec = if ($m.Groups[1].Success) { $m.Groups[1].Value } else { $m.Groups[2].Value }
                if ($spec -notmatch '^@angular/core$' -and $spec -match '(?i)(^|/)core(/|$)|(^|/|[._-])(api|auth|guards?|interceptors?)([._/-]|$)') {
                    $blockedImport = $spec
                    break
                }
            }
            if ($null -ne $blockedImport) {
                $escalations.Add([pscustomobject]@{ File = $file; Reason = "importa core/api/auth/guard/interceptor ('$blockedImport')" })
                continue
            }
            continue
        }

        # 4. Anything else escalates to the full gate.
        $escalations.Add([pscustomobject]@{ File = $file; Reason = 'fora do conjunto ligeiro' })
    }

    $mode = if ($escalations.Count -eq 0) { 'rapido' } else { 'completo' }
    return [pscustomobject]@{
        Mode        = $mode
        Escalations = $escalations.ToArray()
    }
}

function Write-ValidationReceipt {
    param(
        [string]$RepoRoot,
        [string]$Mode,
        [string]$Head,
        [string]$BaseLabel,
        [string[]]$ChangedFiles,
        [object[]]$Escalations = @(),
        [bool]$AutoMode = $false,
        [bool]$RequireCleanMode = $false
    )
    $dir = Join-Path (Join-Path $RepoRoot '.local') 'validar'
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    $receiptPath = Join-Path $dir "last-$Mode.json"
    $payload = [ordered]@{
        mode           = $Mode
        head           = $Head
        timestampUtc   = [DateTime]::UtcNow.ToString('o')
        auto           = $AutoMode
        requireClean   = $RequireCleanMode
        base           = $BaseLabel
        changedFiles   = @($ChangedFiles)
        escalatedFiles = @($Escalations | ForEach-Object { "$($_.File): $($_.Reason)" })
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    [IO.File]::WriteAllText($receiptPath, ($payload | ConvertTo-Json -Depth 4), $utf8NoBom)
    return $receiptPath
}

function Write-TimingSummary {
    $overallStopwatch.Stop()
    $totalSeconds = [Math]::Round($overallStopwatch.Elapsed.TotalSeconds, 2)
    if ($stepTimings.Count -gt 0) {
        Write-Host ''
        Write-Host '=== Tempos por passo ===' -ForegroundColor Cyan
        foreach ($item in $stepTimings) {
            $statusPadded = $item.Status.PadRight(8)
            $secsText = ('{0,7:N2}s' -f $item.Seconds)
            $suffix = if ([string]::IsNullOrWhiteSpace($item.Note)) { '' } else { " ($($item.Note))" }
            Write-Host ("  [{0}] {1}  {2}{3}" -f $statusPadded, $secsText, $item.Name, $suffix)
        }
        Write-Host ("  Tempo total (relogio): {0:N2}s" -f $totalSeconds) -ForegroundColor Cyan
    }
}

Push-Location $taskRoot
try {
    if ($Rapido -and ($RequireClean -or $Completo -or $Auto)) {
        throw 'O modo -Rapido nao pode ser combinado com -RequireClean, -Completo ou -Auto. Use -Auto -RequireClean (pre-push) ou o gate completo.'
    }
    if ($Auto -and $Completo) {
        throw 'Os modos -Auto e -Completo sao mutuamente exclusivos.'
    }

    if ($RequireClean) { Assert-Clean }
    $headRes = Invoke-ExternalProcess -Command $GitCommand -Arguments @('rev-parse', 'HEAD') -WorkingDirectory $taskRoot
    if ($headRes.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($headRes.Output)) {
        throw 'Nao foi possivel obter a revisao Git.'
    }
    $initialHead = $headRes.Output.Trim()

    $scriptsDir = Join-Path $taskRoot 'scripts'
    $changes = Get-ChangedFiles -RequestedBaseRef $BaseRef

    $autoDecision = $null
    $effectiveRapido = [bool]$Rapido
    if ($Auto) {
        $autoDecision = Get-AutoModeDecision -Changes $changes -RepoRoot $taskRoot
        $effectiveRapido = ($autoDecision.Mode -eq 'rapido')
        Write-Host "Modo -Auto: base $($changes.BaseLabel) ($($changes.Files.Count) ficheiro(s) alterado(s)) -> escolhido '$($autoDecision.Mode)'." -ForegroundColor Cyan
        if (-not $effectiveRapido) {
            Write-Host 'Escalada para gate completo causada por:' -ForegroundColor Yellow
            foreach ($esc in $autoDecision.Escalations) {
                Write-Host "  - $($esc.File) ($($esc.Reason))" -ForegroundColor Yellow
            }
        }
    }

    if ($effectiveRapido) {
        $plan = Get-RapidoPlan -ChangedFiles $changes.Files
        Write-Host 'Validacao rapida (-Rapido): sem contentores, apenas areas afetadas. NAO substitui o gate obrigatorio.' -ForegroundColor Yellow
        Write-Host "Base de comparacao: $($changes.BaseLabel) ($($changes.Files.Count) ficheiro(s) alterado(s))."

        if ($DryRun) {
            Write-Host '=== Plano (-DryRun / -Rapido) ===' -ForegroundColor Cyan
            Write-Host '  [CORRER] git diff --check'
            if ($plan.ChangedPs1.Count -gt 0) {
                Write-Host "  [CORRER] Parse PowerShell: $($plan.ChangedPs1 -join ', ')"
            }
            if ($plan.RunAuditTests) { Write-Host '  [CORRER] scripts/tests/Auditar-Dependencias.Tests.ps1' }
            if ($plan.RunValidarTests) { Write-Host '  [CORRER] scripts/tests/Validar.Tests.ps1' }
            if ($plan.BackendChanged) {
                if ($plan.BackendFullFormat -or $plan.BackendCsFiles.Count -eq 0) {
                    Write-Host '  [CORRER] dotnet tool restore + dotnet csharpier check .'
                }
                else {
                    Write-Host "  [CORRER] dotnet tool restore + dotnet csharpier check ($($plan.BackendCsFiles.Count) ficheiro(s) .cs)"
                }
                foreach ($p in $plan.BuildOnlyProjects) { Write-Host "  [CORRER] dotnet build $p (artefactos isolados)" }
                foreach ($p in $plan.UnitTestProjects) {
                    $filterInfo = if ($plan.DotnetFilter) { " --filter `"$($plan.DotnetFilter)`"" } else { '' }
                    Write-Host "  [CORRER] dotnet test $p$filterInfo (artefactos isolados)"
                }
            }
            else {
                Write-Host '  [IGNORAR] Backend (sem alteracoes em backend/ ou GabineteFlow.slnx)'
            }
            if ($plan.FrontendChanged) {
                Write-Host '  [CORRER] frontend: format:check, lint, lint:ui, lint:contrast, build'
                if (-not $plan.FrontendBroadChange -and $plan.FrontendSpecs.Count -gt 0) {
                    Write-Host "  [CORRER] frontend: npm run test -- --include $($plan.FrontendSpecs -join ', ')"
                }
                else {
                    Write-Host '  [CORRER] frontend: npm run test (suite unitaria)'
                }
            }
            else {
                Write-Host '  [IGNORAR] Frontend (sem alteracoes em frontend/)'
            }
            Write-Host '  [IGNORAR] Auditoria de dependencias, contentores PostgreSQL/MariaDB, testes de integracao e scripts VPS (-Rapido)'
            Write-Host 'AVISO: Modo -Rapido (DryRun). Isto NAO e o gate obrigatorio.' -ForegroundColor Yellow
            $exitCode = 0
        }
        else {
            Invoke-TimedCheck -Name 'git diff --check' -Command $GitCommand -Arguments @('diff', '--check') | Out-Null

            if ($plan.ChangedPs1.Count -gt 0) {
                $sw = [Diagnostics.Stopwatch]::StartNew()
                $parseFailures = New-Object System.Collections.Generic.List[string]
                foreach ($psRel in $plan.ChangedPs1) {
                    $fullPath = Join-Path $taskRoot ($psRel -replace '/', [IO.Path]::DirectorySeparatorChar)
                    $tokens = $null
                    $parseErrors = $null
                    [void][System.Management.Automation.Language.Parser]::ParseFile($fullPath, [ref]$tokens, [ref]$parseErrors)
                    if ($parseErrors -and $parseErrors.Count -gt 0) {
                        foreach ($pe in $parseErrors) {
                            $parseFailures.Add("${psRel}:$($pe.Extent.StartLineNumber): $($pe.Message)")
                        }
                    }
                }
                $sw.Stop()
                $secs = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
                if ($parseFailures.Count -gt 0) {
                    Add-StepTiming -Name 'Parse PowerShell' -Status 'FALHOU' -Seconds $secs -Note "$($parseFailures.Count) erro(s)"
                    throw ("Erros de sintaxe PowerShell:`n" + ($parseFailures -join "`n"))
                }
                Add-StepTiming -Name 'Parse PowerShell' -Status 'OK' -Seconds $secs -Note "$($plan.ChangedPs1.Count) ficheiro(s)"
            }

            if ($plan.RunAuditTests) {
                $auditTestScript = Join-Path (Join-Path $scriptsDir 'tests') 'Auditar-Dependencias.Tests.ps1'
                Invoke-TimedCheck -Name 'Testes Auditar-Dependencias' -Command $auditTestScript | Out-Null
            }

            if ($plan.RunValidarTests -and $env:GF_VALIDAR_TEST_RUNNING -ne '1') {
                $validarTestScript = Join-Path (Join-Path $scriptsDir 'tests') 'Validar.Tests.ps1'
                if (Test-Path -LiteralPath $validarTestScript -PathType Leaf) {
                    Invoke-TimedCheck -Name 'Testes Validar.ps1' -Command $validarTestScript | Out-Null
                }
            }

            if ($plan.BackendChanged) {
                $backendDir = Join-Path $taskRoot 'backend'
                Invoke-TimedCheck -Name 'dotnet tool restore' -Command $DotnetCommand -Arguments @('tool', 'restore') -WorkingDirectory $backendDir -QuietOnSuccess | Out-Null
                if ($plan.BackendFullFormat -or $plan.BackendCsFiles.Count -eq 0) {
                    Invoke-TimedCheck -Name 'csharpier check' -Command $DotnetCommand -Arguments @('csharpier', 'check', '.') -WorkingDirectory $backendDir -QuietOnSuccess | Out-Null
                }
                else {
                    $csArgs = @('csharpier', 'check') + $plan.BackendCsFiles
                    Invoke-TimedCheck -Name "csharpier check ($($plan.BackendCsFiles.Count) .cs)" -Command $DotnetCommand -Arguments $csArgs -WorkingDirectory $backendDir -QuietOnSuccess | Out-Null
                }

                $rapidoArtifacts = Join-Path (Join-Path $taskRoot '.local\validar-rapido') ([Guid]::NewGuid().ToString('N'))
                $rapidoProcCount = if ($env:DOTNET_PROCESSOR_COUNT) { $env:DOTNET_PROCESSOR_COUNT } else { [string]([Math]::Max(2, [Math]::Min(4, [Environment]::ProcessorCount))) }
                $dotnetEnv = @{
                    DOTNET_PROCESSOR_COUNT  = $rapidoProcCount
                    MSBUILDDISABLENODEREUSE = '1'
                }

                foreach ($proj in $plan.BuildOnlyProjects) {
                    $projName = [IO.Path]::GetFileNameWithoutExtension($proj)
                    $projPath = Join-Path $taskRoot ($proj -replace '/', [IO.Path]::DirectorySeparatorChar)
                    Invoke-TimedCheck -Name "dotnet build $projName" -Command $DotnetCommand -Arguments @(
                        'build', $projPath, '--artifacts-path', $rapidoArtifacts, '--disable-build-servers', "-m:$rapidoProcCount"
                    ) -EnvironmentOverrides $dotnetEnv -QuietOnSuccess | Out-Null
                }

                foreach ($proj in $plan.UnitTestProjects) {
                    $projName = [IO.Path]::GetFileNameWithoutExtension($proj)
                    $projPath = Join-Path $taskRoot ($proj -replace '/', [IO.Path]::DirectorySeparatorChar)
                    $testArgs = @('test', $projPath, '--artifacts-path', $rapidoArtifacts, '--disable-build-servers', "-m:$rapidoProcCount")
                    if (-not [string]::IsNullOrWhiteSpace($plan.DotnetFilter)) {
                        $testArgs += @('--filter', $plan.DotnetFilter)
                    }
                    Invoke-TimedCheck -Name "dotnet test $projName" -Command $DotnetCommand -Arguments $testArgs -EnvironmentOverrides $dotnetEnv | Out-Null
                }
            }
            else {
                Add-StepTiming -Name 'Backend' -Status 'IGNORADO' -Seconds 0 -Note 'sem alteracoes'
            }

            if ($plan.FrontendChanged) {
                $frontendDir = Join-Path $taskRoot 'frontend'
                $nmDir = Join-Path $frontendDir 'node_modules'
                if (-not (Test-Path -LiteralPath $nmDir -PathType Container)) {
                    throw 'frontend/node_modules em falta; execute "npm ci" em frontend/ antes de correr -Rapido.'
                }
                if (Test-IsReparsePoint -Path $nmDir) {
                    throw 'frontend/node_modules e uma juncao/symlink (proibido; remova a juncao e execute npm ci proprio).'
                }
                foreach ($target in @('format:check', 'lint', 'lint:ui', 'lint:contrast', 'build')) {
                    Invoke-TimedCheck -Name "frontend $target" -Command $resolvedNpmCommand -Arguments @('run', $target) -WorkingDirectory $frontendDir -QuietOnSuccess | Out-Null
                }
                if ($RequireClean) { Assert-Clean }
                if (-not $plan.FrontendBroadChange -and $plan.FrontendSpecs.Count -gt 0) {
                    $ngArgs = @('run', 'test', '--')
                    foreach ($spec in $plan.FrontendSpecs) { $ngArgs += @('--include', $spec) }
                    Invoke-TimedCheck -Name "frontend test filtrado ($($plan.FrontendSpecs.Count) spec)" -Command $resolvedNpmCommand -Arguments $ngArgs -WorkingDirectory $frontendDir | Out-Null
                }
                else {
                    Invoke-TimedCheck -Name 'frontend test' -Command $resolvedNpmCommand -Arguments @('run', 'test') -WorkingDirectory $frontendDir | Out-Null
                }
            }
            else {
                Add-StepTiming -Name 'Frontend' -Status 'IGNORADO' -Seconds 0 -Note 'sem alteracoes'
            }

            Add-StepTiming -Name 'Auditoria de dependencias' -Status 'IGNORADO' -Seconds 0 -Note 'modo -Rapido'
            Add-StepTiming -Name 'Contentores e testes de integracao' -Status 'IGNORADO' -Seconds 0 -Note 'modo -Rapido'
            Add-StepTiming -Name 'Testes VPS (deploy/vps)' -Status 'IGNORADO' -Seconds 0 -Note 'modo -Rapido'

            if ($RequireClean) {
                Assert-Clean
                $finalHeadRes = Invoke-ExternalProcess -Command $GitCommand -Arguments @('rev-parse', 'HEAD') -WorkingDirectory $taskRoot
                if ($finalHeadRes.ExitCode -ne 0 -or $finalHeadRes.Output.Trim() -ne $initialHead) {
                    throw 'A revisao mudou durante os testes; repita a validacao.'
                }
            }

            $receiptPath = Write-ValidationReceipt -RepoRoot $taskRoot -Mode 'rapido' -Head $initialHead -BaseLabel $changes.BaseLabel -ChangedFiles $changes.Files -AutoMode ([bool]$Auto) -RequireCleanMode ([bool]$RequireClean)
            Write-Host ''
            if ($plan.SkippedIntegrationNotes.Count -gt 0) {
                Write-Host 'Notas sobre suites nao executadas em -Rapido:' -ForegroundColor Yellow
                foreach ($note in $plan.SkippedIntegrationNotes) { Write-Host "  - $note" -ForegroundColor Yellow }
            }
            if ($plan.DeployChanged) {
                Write-Host '  - Alteracoes em deploy/ detetadas: testes VPS exigem contentores (execute o gate completo).' -ForegroundColor Yellow
            }
            if ($Auto) {
                Write-Host "Validacao automatica concluida (-Rapido / conjunto ligeiro). Registo: $receiptPath" -ForegroundColor Green
            }
            else {
                Write-Host "AVISO: Modo -Rapido concluido. Isto NAO substitui o gate obrigatorio (scripts/Validar.ps1 ou -Auto) antes de entregar ou fazer push. Registo: $receiptPath" -ForegroundColor Yellow
            }
            $exitCode = 0
        }
    }
    else {
        # --- FULL GATE MODE (default, -Completo, or -Auto escalation) ---
        $frontendDir = Join-Path $taskRoot 'frontend'
        $backendDir = Join-Path $taskRoot 'backend'
        $npmSkipInfo = Test-NpmCiCanSkip -FrontendDir $frontendDir
        $scriptsChanged = (@($changes.Files | Where-Object { $_ -like 'scripts/*' }).Count -gt 0)

        if ($DryRun) {
            Write-Host '=== Plano (-DryRun / Gate completo) ===' -ForegroundColor Cyan
            Write-Host "  Base de comparacao: $($changes.BaseLabel)"
            if ($RequireClean) { Write-Host '  [CORRER] Assert-Clean (inicio, apos build frontend e fim) + verificacao HEAD' }
            Write-Host '  [CORRER] git diff --check'
            if ($scriptsChanged) {
                Write-Host '  [CORRER] scripts/tests/Auditar-Dependencias.Tests.ps1 (alteracoes em scripts/)'
                Write-Host '  [CORRER] scripts/tests/Validar.Tests.ps1 (alteracoes em scripts/)'
            }
            else {
                Write-Host '  [IGNORAR] scripts/tests/Auditar-Dependencias.Tests.ps1 (sem alteracoes em scripts/)'
                Write-Host '  [IGNORAR] scripts/tests/Validar.Tests.ps1 (sem alteracoes em scripts/)'
            }
            Write-Host '  [CORRER] scripts/Auditar-Dependencias.ps1 (antes de qualquer contentor)'
            Write-Host '  [CORRER] Arranque de contentores descartaveis (postgres:18 e mariadb:10.11) em segundo plano apos auditoria'
            $npmCiPlan = if ($npmSkipInfo.IsJunction) { "FALHAR ($($npmSkipInfo.Reason))" } elseif ($npmSkipInfo.CanSkip) { "IGNORAR ($($npmSkipInfo.Reason))" } else { "CORRER ($($npmSkipInfo.Reason))" }
            Write-Host "  [PARALELO - Fase 1] Frontend: npm ci [$npmCiPlan] -> npm run build | Backend: dotnet tool restore -> csharpier check ."
            Write-Host '  [CORRER] frontend test (isolado, antes do build/test .NET; evita timeouts do Vitest sob carga)'
            Write-Host '  [PARALELO - Fase 2] Frontend: format:check, lint, lint:ui, lint:contrast | Backend: dotnet build (Release) -> aguardar Postgres/MariaDB -> dotnet test (Release)'
            Write-Host '  [PARALELO - Fase 3] Testes VPS (instalar, atualizar, publicar, backup-agent, gf-clientes) [sempre obrigatorio no gate completo]'
            $exitCode = 0
        }
        else {
            Write-Host 'Validacao local: dependencias, formatacao, lint, builds, testes e scripts VPS.'
            Invoke-TimedCheck -Name 'git diff --check' -Command $GitCommand -Arguments @('diff', '--check') -QuietOnSuccess | Out-Null

            # Dependency audit runs before ANY container is started and before parallel backend work (dotnet restore --force writes to obj/).
            # Both script test suites only run when scripts/ changed, like Validar.Tests.ps1.
            $auditTestsPath = Join-Path (Join-Path $scriptsDir 'tests') 'Auditar-Dependencias.Tests.ps1'
            # A missing suite must fail the gate, never be skipped silently.
            if ($scriptsChanged) {
                Invoke-TimedCheck -Name 'Testes Auditar-Dependencias' -Command $auditTestsPath | Out-Null
            }
            elseif (-not $scriptsChanged) {
                Add-StepTiming -Name 'Testes Auditar-Dependencias' -Status 'IGNORADO' -Seconds 0 -Note 'sem alteracoes em scripts/'
            }
            $validarTestsPath = Join-Path (Join-Path $scriptsDir 'tests') 'Validar.Tests.ps1'
            if ($scriptsChanged -and $env:GF_VALIDAR_TEST_RUNNING -ne '1' -and (Test-Path -LiteralPath $validarTestsPath -PathType Leaf)) {
                Invoke-TimedCheck -Name 'Testes Validar.ps1' -Command $validarTestsPath | Out-Null
            }
            elseif (-not $scriptsChanged) {
                Add-StepTiming -Name 'Testes Validar.ps1' -Status 'IGNORADO' -Seconds 0 -Note 'sem alteracoes em scripts/'
            }
            Invoke-TimedCheck -Name 'Auditoria de dependencias' -Command (Join-Path $scriptsDir 'Auditar-Dependencias.ps1') | Out-Null

            # Start disposable PostgreSQL and MariaDB containers AFTER dependency audit, so they initialize while Phase 1 + dotnet build Release run.
            $testPassword = 'Disposable' + [Guid]::NewGuid().ToString('N')
            $containerRequested = $true
            Invoke-TimedCheck -Name 'Arrancar PostgreSQL descartavel' -Command $DockerCommand -Arguments @(
                'run', '-d', '--name', $ownedContainer, '-p', '127.0.0.1::5432',
                '--tmpfs', '/var/lib/postgresql:rw',
                '-e', "POSTGRES_PASSWORD=$testPassword", 'postgres:18',
                # Integration tests run collections in parallel, each fixture cloning its own database.
                # Ephemeral container: keep data in RAM and disable durability fsyncs for faster test execution.
                '-c', 'max_connections=400',
                '-c', 'fsync=off',
                '-c', 'synchronous_commit=off',
                '-c', 'full_page_writes=off'
            ) -QuietOnSuccess | Out-Null
            Invoke-TimedCheck -Name 'Arrancar MariaDB descartavel' -Command $DockerCommand -Arguments @(
                'run', '-d', '--name', $ownedMariaDb, '-p', '127.0.0.1::3306',
                '--tmpfs', '/var/lib/mysql:rw',
                '-e', "MARIADB_ROOT_PASSWORD=$testPassword", 'mariadb:10.11',
                '--innodb-flush-log-at-trx-commit=0',
                '--innodb-doublewrite=0'
            ) -QuietOnSuccess | Out-Null

    # Parallel Phase 1: frontend install+build (runs prebuild build:admin) vs backend format check (read-only on .cs).
    $phase1Lanes = @(
        @{
            Name        = 'Frontend (dependencias e build)'
            Parameters  = @{
                FrontendDir = $frontendDir
                NpmCmd      = $resolvedNpmCommand
            }
            ScriptBlock = {
                param([string]$FrontendDir, [string]$NpmCmd)
                $steps = New-Object System.Collections.Generic.List[object]
                $skipInfo = Test-NpmCiCanSkip -FrontendDir $FrontendDir
                if ($skipInfo.IsJunction) {
                    $steps.Add([pscustomobject]@{
                        Name      = 'frontend npm ci'
                        Status    = 'FALHOU'
                        Seconds   = 0.0
                        Note      = $skipInfo.Reason
                        Output    = ''
                        ErrorText = $skipInfo.Reason
                    })
                    return $steps
                }
                if ($skipInfo.CanSkip) {
                    $steps.Add([pscustomobject]@{
                        Name      = 'frontend npm ci'
                        Status    = 'IGNORADO'
                        Seconds   = 0.0
                        Note      = $skipInfo.Reason
                        Output    = ''
                        ErrorText = ''
                    })
                }
                else {
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    $res = Invoke-ExternalProcess -Command $NpmCmd -Arguments @('ci', '--no-audit', '--no-fund') -WorkingDirectory $FrontendDir
                    $sw.Stop()
                    $secs = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
                    if ($res.ExitCode -ne 0) {
                        $steps.Add([pscustomobject]@{
                            Name      = 'frontend npm ci'
                            Status    = 'FALHOU'
                            Seconds   = $secs
                            Note      = "codigo $($res.ExitCode)"
                            Output    = $res.Output
                            ErrorText = $res.ErrorText
                        })
                        return $steps
                    }
                    $newFingerprint = Get-NpmCiFingerprint -FrontendDir $FrontendDir
                    if ($null -ne $newFingerprint -and (Test-Path -LiteralPath (Split-Path $skipInfo.MarkerPath -Parent) -PathType Container)) {
                        [IO.File]::WriteAllText($skipInfo.MarkerPath, $newFingerprint)
                    }
                    $steps.Add([pscustomobject]@{
                        Name      = 'frontend npm ci'
                        Status    = 'OK'
                        Seconds   = $secs
                        Note      = $skipInfo.Reason
                        Output    = ''
                        ErrorText = ''
                    })
                }

                $swBuild = [Diagnostics.Stopwatch]::StartNew()
                $buildRes = Invoke-ExternalProcess -Command $NpmCmd -Arguments @('run', 'build') -WorkingDirectory $FrontendDir
                $swBuild.Stop()
                $buildSecs = [Math]::Round($swBuild.Elapsed.TotalSeconds, 2)
                if ($buildRes.ExitCode -ne 0) {
                    $steps.Add([pscustomobject]@{
                        Name      = 'frontend build'
                        Status    = 'FALHOU'
                        Seconds   = $buildSecs
                        Note      = "codigo $($buildRes.ExitCode)"
                        Output    = $buildRes.Output
                        ErrorText = $buildRes.ErrorText
                    })
                    return $steps
                }
                $steps.Add([pscustomobject]@{
                    Name      = 'frontend build'
                    Status    = 'OK'
                    Seconds   = $buildSecs
                    Note      = ''
                    Output    = ''
                    ErrorText = ''
                })
                return $steps
            }
        },
        @{
            Name        = 'Backend (formatacao CSharpier)'
            Parameters  = @{
                BackendDir = $backendDir
                DotnetCmd  = $DotnetCommand
            }
            ScriptBlock = {
                param([string]$BackendDir, [string]$DotnetCmd)
                $steps = New-Object System.Collections.Generic.List[object]
                foreach ($op in @(
                    @{ Name = 'dotnet tool restore'; Args = @('tool', 'restore') },
                    @{ Name = 'dotnet csharpier check'; Args = @('csharpier', 'check', '.') }
                )) {
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    $res = Invoke-ExternalProcess -Command $DotnetCmd -Arguments $op.Args -WorkingDirectory $BackendDir
                    $sw.Stop()
                    $secs = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
                    if ($res.ExitCode -ne 0) {
                        $steps.Add([pscustomobject]@{
                            Name      = $op.Name
                            Status    = 'FALHOU'
                            Seconds   = $secs
                            Note      = "codigo $($res.ExitCode)"
                            Output    = $res.Output
                            ErrorText = $res.ErrorText
                        })
                        return $steps
                    }
                    $steps.Add([pscustomobject]@{
                        Name      = $op.Name
                        Status    = 'OK'
                        Seconds   = $secs
                        Note      = ''
                        Output    = ''
                        ErrorText = ''
                    })
                }
                return $steps
            }
        }
    )
    Invoke-ParallelLanes -Lanes $phase1Lanes

    if ($RequireClean) { Assert-Clean }

    # Run Vitest alone: the .NET build/test lane saturates the CPU and makes Angular specs race or hit their 5s timeout.
    Invoke-TimedCheck -Name 'frontend test' -Command $resolvedNpmCommand -Arguments @('run', 'test') -WorkingDirectory $frontendDir | Out-Null

    # Parallel Phase 2: frontend lint vs backend build -> wait DB readiness -> backend tests (disjoint file trees).
    $artifacts = Join-Path (Join-Path $taskRoot '.local\tests') ([Guid]::NewGuid().ToString('N'))
    $solutionPath = Join-Path $taskRoot 'GabineteFlow.slnx'
    $dotnetProcCount = if ($env:DOTNET_PROCESSOR_COUNT) { $env:DOTNET_PROCESSOR_COUNT } else { [string]([Math]::Max(2, [Math]::Min(4, [Environment]::ProcessorCount))) }

    $phase2Lanes = @(
        @{
            Name        = 'Frontend (formatacao e lint)'
            Parameters  = @{
                FrontendDir = $frontendDir
                NpmCmd      = $resolvedNpmCommand
            }
            ScriptBlock = {
                param([string]$FrontendDir, [string]$NpmCmd)
                $steps = New-Object System.Collections.Generic.List[object]
                foreach ($target in @('format:check', 'lint', 'lint:ui', 'lint:contrast')) {
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    $res = Invoke-ExternalProcess -Command $NpmCmd -Arguments @('run', $target) -WorkingDirectory $FrontendDir
                    $sw.Stop()
                    $secs = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
                    if ($res.ExitCode -ne 0) {
                        $steps.Add([pscustomobject]@{
                            Name      = "frontend $target"
                            Status    = 'FALHOU'
                            Seconds   = $secs
                            Note      = "codigo $($res.ExitCode)"
                            Output    = $res.Output
                            ErrorText = $res.ErrorText
                        })
                        return $steps
                    }
                    $steps.Add([pscustomobject]@{
                        Name      = "frontend $target"
                        Status    = 'OK'
                        Seconds   = $secs
                        Note      = ''
                        Output    = ''
                        ErrorText = ''
                    })
                }
                return $steps
            }
        },
        @{
            Name        = 'Backend (build Release e testes)'
            Parameters  = @{
                TaskRoot        = $taskRoot
                SolutionPath    = $solutionPath
                ArtifactsPath   = $artifacts
                DotnetCmd       = $DotnetCommand
                DockerCmd       = $DockerCommand
                PgContainer     = $ownedContainer
                MariaContainer  = $ownedMariaDb
                TestPassword    = $testPassword
                DotnetProcCount = $dotnetProcCount
            }
            ScriptBlock = {
                param(
                    [string]$TaskRoot,
                    [string]$SolutionPath,
                    [string]$ArtifactsPath,
                    [string]$DotnetCmd,
                    [string]$DockerCmd,
                    [string]$PgContainer,
                    [string]$MariaContainer,
                    [string]$TestPassword,
                    [string]$DotnetProcCount
                )
                $steps = New-Object System.Collections.Generic.List[object]
                $baseEnv = @{
                    DOTNET_PROCESSOR_COUNT  = $DotnetProcCount
                    MSBUILDDISABLENODEREUSE = '1'
                }

                # 1. Build solution in Release (does not need databases).
                $swBuild = [Diagnostics.Stopwatch]::StartNew()
                $buildRes = Invoke-ExternalProcess -Command $DotnetCmd -Arguments @(
                    'build', $SolutionPath, '--configuration', 'Release', '--no-incremental',
                    '--artifacts-path', $ArtifactsPath, '--disable-build-servers', "-m:$DotnetProcCount"
                ) -WorkingDirectory $TaskRoot -EnvironmentOverrides $baseEnv
                $swBuild.Stop()
                $buildSecs = [Math]::Round($swBuild.Elapsed.TotalSeconds, 2)
                if ($buildRes.ExitCode -ne 0) {
                    $steps.Add([pscustomobject]@{
                        Name      = 'dotnet build (Release)'
                        Status    = 'FALHOU'
                        Seconds   = $buildSecs
                        Note      = "codigo $($buildRes.ExitCode)"
                        Output    = $buildRes.Output
                        ErrorText = $buildRes.ErrorText
                    })
                    return $steps
                }
                $steps.Add([pscustomobject]@{
                    Name      = 'dotnet build (Release)'
                    Status    = 'OK'
                    Seconds   = $buildSecs
                    Note      = ''
                    Output    = ''
                    ErrorText = ''
                })

                # 2. Wait for disposable PostgreSQL & MariaDB readiness only right before dotnet test.
                $swWait = [Diagnostics.Stopwatch]::StartNew()
                $pgReady = $false
                for ($attempt = 0; $attempt -lt 60; $attempt++) {
                    $probe = Invoke-ExternalProcess -Command $DockerCmd -Arguments @('exec', $PgContainer, 'pg_isready', '-U', 'postgres') -WorkingDirectory $TaskRoot
                    if ($probe.ExitCode -eq 0) { $pgReady = $true; break }
                    Start-Sleep -Seconds 1
                }
                if (-not $pgReady) {
                    $swWait.Stop()
                    $steps.Add([pscustomobject]@{
                        Name      = 'Aguardar PostgreSQL/MariaDB'
                        Status    = 'FALHOU'
                        Seconds   = [Math]::Round($swWait.Elapsed.TotalSeconds, 2)
                        Note      = 'PostgreSQL nao ficou pronto'
                        Output    = ''
                        ErrorText = 'O PostgreSQL descartavel nao ficou pronto.'
                    })
                    return $steps
                }
                $pgPortRes = Invoke-ExternalProcess -Command $DockerCmd -Arguments @('port', $PgContainer, '5432/tcp') -WorkingDirectory $TaskRoot
                if ($pgPortRes.ExitCode -ne 0 -or $pgPortRes.Output.Trim() -notmatch '^127\.0\.0\.1:(\d+)$') {
                    $swWait.Stop()
                    $steps.Add([pscustomobject]@{
                        Name      = 'Aguardar PostgreSQL/MariaDB'
                        Status    = 'FALHOU'
                        Seconds   = [Math]::Round($swWait.Elapsed.TotalSeconds, 2)
                        Note      = 'porta PostgreSQL invalida'
                        Output    = $pgPortRes.Output
                        ErrorText = 'Nao foi possivel obter a porta do PostgreSQL descartavel.'
                    })
                    return $steps
                }
                $pgConn = "Host=127.0.0.1;Port=$($Matches[1]);Database=postgres;Username=postgres;Password=$TestPassword;Include Error Detail=false"

                $mariaReady = $false
                for ($attempt = 0; $attempt -lt 90; $attempt++) {
                    $probe = Invoke-ExternalProcess -Command $DockerCmd -Arguments @('exec', $MariaContainer, 'healthcheck.sh', '--connect', '--innodb_initialized') -WorkingDirectory $TaskRoot
                    if ($probe.ExitCode -eq 0) { $mariaReady = $true; break }
                    Start-Sleep -Seconds 1
                }
                if (-not $mariaReady) {
                    $swWait.Stop()
                    $steps.Add([pscustomobject]@{
                        Name      = 'Aguardar PostgreSQL/MariaDB'
                        Status    = 'FALHOU'
                        Seconds   = [Math]::Round($swWait.Elapsed.TotalSeconds, 2)
                        Note      = 'MariaDB nao ficou pronto'
                        Output    = ''
                        ErrorText = 'O MariaDB descartavel nao ficou pronto.'
                    })
                    return $steps
                }
                $mariaPortRes = Invoke-ExternalProcess -Command $DockerCmd -Arguments @('port', $MariaContainer, '3306/tcp') -WorkingDirectory $TaskRoot
                if ($mariaPortRes.ExitCode -ne 0 -or $mariaPortRes.Output.Trim() -notmatch '^127\.0\.0\.1:(\d+)$') {
                    $swWait.Stop()
                    $steps.Add([pscustomobject]@{
                        Name      = 'Aguardar PostgreSQL/MariaDB'
                        Status    = 'FALHOU'
                        Seconds   = [Math]::Round($swWait.Elapsed.TotalSeconds, 2)
                        Note      = 'porta MariaDB invalida'
                        Output    = $mariaPortRes.Output
                        ErrorText = 'Nao foi possivel obter a porta do MariaDB descartavel.'
                    })
                    return $steps
                }
                $mariaConn = "Server=127.0.0.1;Port=$($Matches[1]);User ID=root;Password=$TestPassword;SslMode=Preferred"
                $swWait.Stop()
                $steps.Add([pscustomobject]@{
                    Name      = 'Aguardar PostgreSQL/MariaDB'
                    Status    = 'OK'
                    Seconds   = [Math]::Round($swWait.Elapsed.TotalSeconds, 2)
                    Note      = ''
                    Output    = ''
                    ErrorText = ''
                })

                # 3. Run full backend test suite against disposable containers.
                $testEnv = @{
                    DOTNET_PROCESSOR_COUNT      = $DotnetProcCount
                    MSBUILDDISABLENODEREUSE     = '1'
                    GABINETEFLOW_TEST_POSTGRES  = $pgConn
                    GABINETEFLOW_TEST_XD_MARIADB = $mariaConn
                }
                $swTest = [Diagnostics.Stopwatch]::StartNew()
                $testRes = Invoke-ExternalProcess -Command $DotnetCmd -Arguments @(
                    'test', $SolutionPath, '--configuration', 'Release', '--no-build', '--no-restore',
                    '--artifacts-path', $ArtifactsPath, '--disable-build-servers', "-m:$DotnetProcCount"
                ) -WorkingDirectory $TaskRoot -EnvironmentOverrides $testEnv
                $swTest.Stop()
                $testSecs = [Math]::Round($swTest.Elapsed.TotalSeconds, 2)
                if ($testRes.ExitCode -ne 0) {
                    $steps.Add([pscustomobject]@{
                        Name      = 'dotnet test (Release)'
                        Status    = 'FALHOU'
                        Seconds   = $testSecs
                        Note      = "codigo $($testRes.ExitCode)"
                        Output    = $testRes.Output
                        ErrorText = $testRes.ErrorText
                    })
                    return $steps
                }
                $steps.Add([pscustomobject]@{
                    Name      = 'dotnet test (Release)'
                    Status    = 'OK'
                    Seconds   = $testSecs
                    Note      = ''
                    Output    = $testRes.Output
                    ErrorText = ''
                })
                return $steps
            }
        }
    )
    Invoke-ParallelLanes -Lanes $phase2Lanes

    # Phase 3: VPS script regressions (always run in full gate mode).
    $vpsLanes = @()
    # gf-clientes needs python (multi-client scripts); the others run on the PostgreSQL image.
    foreach ($target in @('instalar', 'atualizar', 'publicar', 'backup-agent', 'gf-clientes')) {
        $vpsImage = if ($target -eq 'gf-clientes') { 'python:3.13-slim' } else { 'postgres:18' }
        $vpsLanes += @{
            Name        = "VPS $target-test.sh"
            Parameters  = @{
                TaskRoot  = $taskRoot
                DockerCmd = $DockerCommand
                Target    = $target
                Image     = $vpsImage
            }
            ScriptBlock = {
                param([string]$TaskRoot, [string]$DockerCmd, [string]$Target, [string]$Image)
                $sw = [Diagnostics.Stopwatch]::StartNew()
                $res = Invoke-ExternalProcess -Command $DockerCmd -Arguments @(
                    'run', '--rm', '--network', 'none', '--entrypoint', 'bash',
                    '-e', 'GF_PUBLISH_TEST_CONTAINER=1',
                    '--mount', "type=bind,source=$TaskRoot,target=/source,readonly",
                    $Image, "/source/deploy/vps/tests/$Target-test.sh"
                ) -WorkingDirectory $TaskRoot
                $sw.Stop()
                $secs = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
                $status = if ($res.ExitCode -eq 0) { 'OK' } else { 'FALHOU' }
                $note = if ($res.ExitCode -eq 0) { '' } else { "codigo $($res.ExitCode)" }
                return @([pscustomobject]@{
                    Name      = "VPS $Target-test.sh"
                    Status    = $status
                    Seconds   = $secs
                    Note      = $note
                    Output    = $res.Output
                    ErrorText = $res.ErrorText
                })
            }
        }
    }
    Invoke-ParallelLanes -Lanes $vpsLanes

    if ($RequireClean) {
        Assert-Clean
        $finalHeadRes = Invoke-ExternalProcess -Command $GitCommand -Arguments @('rev-parse', 'HEAD') -WorkingDirectory $taskRoot
        if ($finalHeadRes.ExitCode -ne 0 -or $finalHeadRes.Output.Trim() -ne $initialHead) {
            throw 'A revisao mudou durante os testes; repita a validacao.'
        }
    }

    $escalationsToRecord = if ($null -ne $autoDecision) { $autoDecision.Escalations } else { @() }
    $receiptPath = Write-ValidationReceipt -RepoRoot $taskRoot -Mode 'completo' -Head $initialHead -BaseLabel $changes.BaseLabel -ChangedFiles $changes.Files -Escalations $escalationsToRecord -AutoMode ([bool]$Auto) -RequireCleanMode ([bool]$RequireClean)
    Write-Host "Validacao local concluida: todos os controlos aprovados. Registo: $receiptPath" -ForegroundColor Green
    $exitCode = 0
        }
    }
}
catch {
    Write-Host "Falha na validacao: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    # Only this invocation owns these generated containers; never stop the development database.
    # Ignore cleanup exit code/stderr so a clean validation never exits 1 during teardown.
    if ($containerRequested) {
        try {
            [void](Invoke-ExternalProcess -Command $DockerCommand -Arguments @('rm', '-fv', $ownedContainer, $ownedMariaDb) -WorkingDirectory $taskRoot)
        }
        catch {
            # Best-effort container teardown.
        }
    }
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
    Pop-Location
    Write-TimingSummary
}

exit $exitCode
