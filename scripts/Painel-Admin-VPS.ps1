<#
.SYNOPSIS
Abre por túnel SSH o painel Admin que corre na VPS em Production de qualquer cliente.
.DESCRIPTION
Requer OpenSSH e autenticação por chave (ou ssh-agent). O painel e as chaves
ficam na VPS do respetivo cliente. Não encaminha PostgreSQL nem o socket Docker.

Pode colocar a chave SSH na pasta 'scripts/keys/' com o nome do host (ex.: scripts/keys/cliente.exemplo.pt.key)
ou uma chave genérica para todas as VPS (ex.: scripts/keys/vps.key ou scripts/vps.key). O script deteta-a
automaticamente.
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 gabinete.exemplo.pt
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 root@203.0.113.10 -Cliente clinica -ConfiarCertificado
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 cliente.pt -ChaveSsh scripts/keys/minha.key
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][string]$Servidor,
    [ValidatePattern('^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$')][string]$Cliente,
    [ValidateRange(1, 65535)][int]$PortaSsh = 22,
    [ValidateRange(1, 65535)][int]$PortaLocal = 0,
    [ValidateRange(1, 65535)][int]$PortaRemota = 7241,
    [string]$ChaveSsh = "",
    [switch]$ConfiarCertificado
)

$ErrorActionPreference = 'Stop'

# Aceita "cliente.exemplo.pt" ou "root@cliente.exemplo.pt"
if ($Servidor -notmatch '@') {
    $Servidor = "root@$Servidor"
}

if ($Servidor -notmatch '^[A-Za-z0-9._-]+@[A-Za-z0-9.:\[\]-]+$') {
    throw 'Indique o servidor como [utilizador@]host (ex.: clinica.exemplo.pt ou root@203.0.113.10).'
}
if (-not (Get-Command ssh -ErrorAction SilentlyContinue)) {
    throw 'OpenSSH (ssh) não está instalado neste computador.'
}
if ($Cliente -and $PSBoundParameters.ContainsKey('PortaRemota')) {
    throw 'A porta remota é atribuída pela plataforma quando se indica -Cliente.'
}
if ($Cliente) { $Cliente = $Cliente.ToLowerInvariant() }

# Extrai o hostname puro do servidor
$hostName = ($Servidor -split '@')[-1]

# Deteção automática da chave SSH caso não tenha sido explicitada
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $ChaveSsh) {
    $candidatos = @(
        # 1. Chave específica para este host/cliente
        (Join-Path $scriptDir "keys\$hostName.key"),
        (Join-Path $scriptDir "keys\$hostName.pem"),
        (Join-Path $scriptDir "keys\$hostName"),
        (Join-Path $scriptDir "$hostName.key"),
        (Join-Path $scriptDir "$hostName.pem"),
        (Join-Path $scriptDir "$hostName"),
        # 2. Chave genérica de gestão de VPS
        (Join-Path $scriptDir "keys\vps.key"),
        (Join-Path $scriptDir "keys\vps.pem"),
        (Join-Path $scriptDir "keys\id_ed25519"),
        (Join-Path $scriptDir "keys\id_rsa"),
        (Join-Path $scriptDir "vps.key"),
        (Join-Path $scriptDir "vps.pem"),
        (Join-Path $scriptDir "id_ed25519"),
        (Join-Path $scriptDir "id_rsa")
    )

    foreach ($c in $candidatos) {
        if (Test-Path -LiteralPath $c -PathType Leaf) {
            $ChaveSsh = $c
            break
        }
    }
}

$sshKeyArgs = @()
if ($ChaveSsh) {
    if (-not (Test-Path -LiteralPath $ChaveSsh -PathType Leaf)) {
        throw "A chave SSH indicada não foi encontrada: $ChaveSsh"
    }
    $sshKeyArgs = @('-i', $ChaveSsh)
    Write-Host "A utilizar chave SSH: $ChaveSsh" -ForegroundColor DarkCyan
}
$sshOptions = @(
    '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
    '-o', 'PreferredAuthentications=publickey', '-o', 'ConnectTimeout=10',
    '-o', 'ServerAliveInterval=15', '-o', 'ServerAliveCountMax=3'
) + $sshKeyArgs
$remoteManager = 'sudo -n /opt/gabineteflow/deploy/vps/gf-clientes'

# Escolha da porta local: se não foi indicada ou estiver ocupada, procura a próxima livre (7241, 7242, ...)
if ($PortaLocal -eq 0) {
    $PortaLocal = 7241
}

$portaSelecionada = $false
while (-not $portaSelecionada) {
    try {
        $probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $PortaLocal)
        $probe.Start()
        $probe.Stop()
        $portaSelecionada = $true
    }
    catch {
        $PortaLocal++
        if ($PortaLocal -gt 7260) {
            throw "Não foi encontrada uma porta local livre no intervalo 7241-7260."
        }
    }
}

Write-Host "A verificar ligação SSH a $Servidor..."
if ($Cliente) {
    $port = & ssh -T -p $PortaSsh @sshOptions $Servidor "$remoteManager estado $Cliente --porta-admin"
    if ($LASTEXITCODE -ne 0 -or [string]$port -cnotmatch '^72[4-9][0-9]$') {
        throw "Não foi possível determinar a porta Admin de '$Cliente'."
    }
    $PortaRemota = [int]$port
} else {
    & ssh -T -p $PortaSsh @sshOptions $Servidor true
    if ($LASTEXITCODE -ne 0) { throw "Não foi possível autenticar no servidor SSH ($Servidor)." }
}

if ($ConfiarCertificado) {
    $tempCert = [System.IO.Path]::GetTempFileName()
    try {
        if ($Cliente) {
            $certificate = & ssh -T -p $PortaSsh @sshOptions $Servidor "$remoteManager estado $Cliente --certificado-admin"
            if ($LASTEXITCODE -ne 0) { throw 'Não foi possível obter o certificado Admin.' }
            $certificate | Set-Content -LiteralPath $tempCert -Encoding Ascii
        } else {
            & scp -P $PortaSsh @sshOptions "${Servidor}:/opt/gabineteflow/deploy/vps/secrets/admin-tls.crt" $tempCert
            if ($LASTEXITCODE -ne 0) { throw 'Não foi possível obter o certificado Admin.' }
        }
        & certutil -user -addstore Root $tempCert | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Não foi possível confiar no certificado Admin.' }
    } finally {
        Remove-Item -LiteralPath $tempCert -ErrorAction SilentlyContinue
    }
}

$tunnel = $null
try {
    Write-Host "A iniciar túnel seguro para a porta $PortaLocal (remota: $PortaRemota)..."
    $tunnelArgs = @(
        '-T', '-o', 'ExitOnForwardFailure=yes', '-p', $PortaSsh
    ) + $sshOptions + @(
        '-L', "127.0.0.1:${PortaLocal}:127.0.0.1:${PortaRemota}",
        $Servidor
    )
    if ($Cliente) {
        $tunnelArgs += "$remoteManager admin-abrir $Cliente"
    } else {
        $tunnelArgs = @('-N') + $tunnelArgs
    }
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = (Get-Command ssh -CommandType Application).Source
    $startInfo.Arguments = ($tunnelArgs | ForEach-Object {
        if ($_ -match '\s') { '"' + $_ + '"' } else { $_ }
    }) -join ' '
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $tunnel = [System.Diagnostics.Process]::Start($startInfo)
    if ($Cliente) {
        # The remote Admin stays up while this pipe is open, including when the window is killed.
        $ready = $tunnel.StandardOutput.ReadLineAsync()
        if (-not $ready.Wait(150000) -or $ready.Result -cne 'Admin pronto') {
            throw "O Admin de '$Cliente' não ficou pronto."
        }
    }

    $deadline = (Get-Date).AddSeconds(10)
    while ($true) {
        if ($tunnel.HasExited) { throw 'O túnel SSH terminou. Verifique o acesso por chave.' }
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $connection = $client.ConnectAsync('127.0.0.1', $PortaLocal)
            if ($connection.Wait(250) -and $client.Connected) { break }
        }
        catch { }
        finally { $client.Dispose() }
        if ((Get-Date) -gt $deadline) { throw 'O túnel SSH não abriu em 10 segundos.' }
        Start-Sleep -Milliseconds 250
    }

    $url = if ($Cliente) { "https://localhost:$PortaLocal/admin/metrics" } else { "https://localhost:$PortaLocal/admin/backups" }
    Write-Host ""
    Write-Host "=== PAINEL ADMIN CONECTADO ($Servidor) ===" -ForegroundColor Green
    Write-Host "URL: $url" -ForegroundColor Cyan
    Write-Host "Prima Ctrl+C nesta janela para fechar o túnel." -ForegroundColor Yellow
    Write-Host "=========================================="
    Start-Process $url | Out-Null
    while (-not $tunnel.HasExited) { Start-Sleep -Seconds 1 }
    throw 'O túnel SSH foi interrompido.'
}
finally {
    if ($tunnel) {
        $tunnel.StandardInput.Close()
        if (-not $tunnel.HasExited -and (-not $Cliente -or -not $tunnel.WaitForExit(15000))) {
            $tunnel.Kill()
        }
        $tunnel.Dispose()
    }
}
