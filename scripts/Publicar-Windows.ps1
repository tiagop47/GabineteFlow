[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }),
    [switch]$SkipFrontend,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$build = Join-Path $root ('.local\windows\packages\' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $build 'GabineteFlow'
$output = Join-Path $package 'app'

if (-not $SkipFrontend) {
    Push-Location (Join-Path $root 'frontend')
    try {
        & npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'Falhou npm ci.' }
        & npm.cmd run publish:api
        if ($LASTEXITCODE -ne 0) { throw 'Falhou a compilacao da interface.' }
    } finally { Pop-Location }
}
if (-not (Test-Path (Join-Path $root 'backend\src\GabineteFlow.Api\wwwroot\index.html'))) {
    throw 'Compile a interface antes de publicar.'
}
Push-Location (Join-Path $root 'backend')
try {
    $restoreArguments = @()
    if ($Offline) {
        $source = Join-Path $build 'offline-source'
        New-Item -ItemType Directory -Path $source -Force | Out-Null
        $restoreArguments = @("-p:RestoreSources=$source", '-p:NuGetAudit=false')
    }
    & dotnet.exe publish 'src\GabineteFlow.Api\GabineteFlow.Api.csproj' -c Release -r $Runtime --self-contained true -p:UseAppHost=true --artifacts-path (Join-Path $build 'artifacts') -o $output --nologo -m:1 -nr:false @restoreArguments
    if ($LASTEXITCODE -ne 0) { throw 'Falhou a publicacao self-contained.' }
} finally { Pop-Location }
foreach ($file in @('coreclr.dll', 'hostfxr.dll', 'GabineteFlow.Api.exe', 'wwwroot\index.html')) {
    if (-not (Test-Path (Join-Path $output $file))) { throw "Pacote incompleto: $file" }
}
$privateFiles = Get-ChildItem -LiteralPath $output -Recurse -File | Where-Object {
    $_.FullName.Substring($output.Length) -match '[\\/](\.local|keys)[\\/]' -or
    $_.Extension -in @('.pfx', '.p12') -or $_.Name -eq 'appsettings.Local.json'
}
if ($privateFiles) { throw 'A publicacao contem ficheiros privados. O pacote nao foi criado.' }
New-Item -ItemType Directory -Path (Join-Path $package 'scripts') -Force | Out-Null
foreach ($script in @('Windows.ps1', 'Certificado-Local.ps1', 'Arrancar.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination (Join-Path $package 'scripts')
}
Copy-Item -LiteralPath (Join-Path $root 'compose.yaml') -Destination $package
Copy-Item -LiteralPath (Join-Path $root 'Instalar.cmd') -Destination $package
$utf8 = [Text.UTF8Encoding]::new($false)
$instructions = @"
GabineteFlow self-contained ($Runtime)

Extraia toda a pasta. Execute Instalar.cmd uma vez. No dia a dia, use o atalho GabineteFlow no Ambiente de Trabalho.
Depois de confirmar o arranque, o instalador cria o atalho GabineteFlow no Ambiente de Trabalho.
Nao e necessario instalar .NET, SDK, Node.js ou Python neste computador.
Requer Docker Desktop com Linux containers para PostgreSQL; o instalador instala-o se faltar.
A primeira execucao pode exigir Internet, configurar WSL 2, reiniciar e aceitar o certificado HTTPS local.
A interface abre no navegador em https://localhost:7240. Mantenha a consola aberta durante a utilizacao.
Este pacote nao inclui o painel Admin nem cria contas: sem uma empresa e um lider configurados no Admin nao e possivel entrar.
Para uma instalacao completa, use a stack local (deploy/local) ou a VPS.
Registos e certificado: .local/windows/.
Os dados ficam no volume Docker e a password da base de dados no .env criado localmente.
Este ZIP nao inclui dados, passwords, certificados ou chaves da instalacao de origem.
Para atualizar uma instalacao, conserve .env, app/.local e app/keys e substitua apenas os ficheiros da aplicacao.
Nao execute Instalar.cmd desta pasta como forma de recompilar; a compilacao e feita no projeto de origem.
"@
[IO.File]::WriteAllText((Join-Path $package 'LEIA-ME.txt'), $instructions, $utf8)
$zip = Join-Path $root ('.local\GabineteFlow-self-contained-' + $Runtime + '.zip')
Compress-Archive -Path $package -DestinationPath $zip -Force
Write-Host "Pacote pronto: $zip" -ForegroundColor Green
