[CmdletBinding()]
param(
    [switch]$Todos,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
$savedEnvironment = @{}
foreach ($name in @('DOTNET_PROCESSOR_COUNT', 'MSBUILDDISABLENODEREUSE', 'GABINETEFLOW_TEST_POSTGRES')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

try {
    if (-not $env:DOTNET_PROCESSOR_COUNT) { $env:DOTNET_PROCESSOR_COUNT = '2' }
    $env:MSBUILDDISABLENODEREUSE = '1'
    # Database configuration is shared by the test projects themselves, so direct
    # dotnet test / IDE runs use the same explicit server or local compose .env.
    # Separate API/test binaries from the running applications; never stop their processes.
    $artifacts = Join-Path (Join-Path $taskRoot '.local\tests') ([Guid]::NewGuid().ToString('N'))
    $solution = Join-Path $taskRoot 'GabineteFlow.slnx'
    & dotnet build $solution --configuration $Configuration --no-incremental --artifacts-path $artifacts --disable-build-servers -m:1
    if ($LASTEXITCODE -ne 0) { throw "A compilacao dos testes falhou (exit code $LASTEXITCODE)." }
    # Windows PowerShell treats native stderr as an ErrorRecord. xUnit writes failures
    # there before its useful stack/summary, so let the runner finish and inspect its exit code.
    $previousErrorPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & dotnet test $solution --configuration $Configuration --no-build --no-restore --artifacts-path $artifacts --disable-build-servers -m:1
        $testExitCode = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousErrorPreference }
    if ($testExitCode -ne 0) { throw "Os testes falharam (exit code $testExitCode)." }
    if ($Todos) {
        Push-Location (Join-Path $taskRoot 'frontend')
        try {
            & npm run test
            if ($LASTEXITCODE -ne 0) { throw "Os testes da interface falharam (exit code $LASTEXITCODE)." }
        }
        finally { Pop-Location }
        & python (Join-Path $taskRoot 'scripts\testes_e2e.py')
        if ($LASTEXITCODE -ne 0) { throw "Os testes de ponta a ponta falharam (exit code $LASTEXITCODE)." }
    }
}
finally {
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
}
