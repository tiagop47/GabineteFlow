<#
.SYNOPSIS
Abre o painel Admin neste computador, ligado a base de dados da VPS por tunel SSH.

.DESCRIPTION
A base de dados da VPS so escuta em 127.0.0.1 no servidor; o tunel SSH leva-a a uma porta local.
O painel corre aqui (https://localhost:7241) e nao e publicado na Internet. Ao fechar, o tunel termina.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 -Servidor root@gabinete.exemplo.pt
Primeira vez: acrescente -Migrar (cria as tabelas do painel na VPS) e -CriarAdministrador.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Servidor,
    [int]$PortaSsh = 22,
    [int]$PortaLocal = 55440,
    [int]$PortaRemota = 55432,
    [switch]$Migrar,
    [switch]$CriarAdministrador
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'backend\src\GabineteFlow.Admin.Api'
if ($Servidor -notmatch '^[A-Za-z0-9._-]+@[A-Za-z0-9.:\[\]-]+$') { throw 'Indique o servidor como utilizador@host (ex.: root@203.0.113.10).' }
if (-not (Get-Command ssh -ErrorAction SilentlyContinue)) { throw 'OpenSSH (ssh) nao esta instalado neste computador.' }

Write-Host 'Password da base de dados da VPS (POSTGRES_PASSWORD em deploy/vps/.env na VPS):'
$secure = Read-Host -AsSecureString
$password = [System.Net.NetworkCredential]::new('', $secure).Password
if ([string]::IsNullOrWhiteSpace($password)) { throw 'Password vazia.' }

$saved = @{}
foreach ($name in 'ConnectionStrings__Admin', 'ASPNETCORE_ENVIRONMENT', 'Setup__InitializeOnStart', 'PlatformOwner__Username', 'PlatformOwner__PasswordHash') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$tunnel = $null
try {
    # -N: only forwarding; ExitOnForwardFailure: fail instead of silently using another service on the port.
    # Reencaminha a porta do Postgres e o socket do Docker da VPS para telemetria em tempo real
    $tunnel = Start-Process ssh -PassThru -NoNewWindow -ArgumentList @(
        '-N', '-o', 'ExitOnForwardFailure=yes', '-o', 'ServerAliveInterval=30', '-p', $PortaSsh,
        '-L', "127.0.0.1:${PortaLocal}:127.0.0.1:${PortaRemota}",
        '-L', "127.0.0.1:23750:/var/run/docker.sock",
        $Servidor)
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-NetConnection 127.0.0.1 -Port $PortaLocal -InformationLevel Quiet -WarningAction SilentlyContinue)) {
        if ($tunnel.HasExited) { throw "O tunel SSH terminou (codigo $($tunnel.ExitCode)). Verifique o acesso SSH e se a porta $PortaLocal esta livre." }
        if ((Get-Date) -gt $deadline) { throw 'O tunel SSH nao abriu em 60 segundos.' }
        Start-Sleep -Milliseconds 500
    }

    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    $builder['Host'] = '127.0.0.1'; $builder['Port'] = $PortaLocal; $builder['Database'] = 'gabineteflow'
    $builder['Username'] = 'gabineteflow'; $builder['Password'] = $password
    $env:ConnectionStrings__Admin = $builder.ConnectionString
    $env:Docker__Host = 'http://127.0.0.1:23750'
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    # Never migrate the VPS implicitly on start; -Migrar does it explicitly.
    $env:Setup__InitializeOnStart = 'false'

    if ($Migrar) {
        Write-Host 'A aplicar as migrations do painel Admin na base da VPS...'
        & dotnet run --project $project -- --migrate
        if ($LASTEXITCODE -ne 0) { throw "Migrations do painel falharam (exit code $LASTEXITCODE)." }
    }
    if ($CriarAdministrador) {
        $env:PlatformOwner__Username = Read-Host 'Utilizador do painel (ex.: email)'
        Write-Host 'Escolha a password do painel (minimo 5 caracteres, uma maiuscula e 3 numeros):'
        $hash = & dotnet run --project $project -- --hash-admin-password
        if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel gerar o hash da password.' }
        $env:PlatformOwner__PasswordHash = ($hash | Select-Object -Last 1).Trim()
        & dotnet run --project $project -- --provision-admin
        if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel criar o administrador.' }
        Remove-Item Env:PlatformOwner__PasswordHash
    }

    Write-Host 'Painel em https://localhost:7241/admin/backups (Ctrl+C para terminar).'
    Start-Process 'https://localhost:7241/admin/backups' | Out-Null
    & dotnet run --project $project
}
finally {
    $password = $null
    if ($tunnel -and -not $tunnel.HasExited) { Stop-Process -Id $tunnel.Id -Force }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
