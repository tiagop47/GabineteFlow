<#
.SYNOPSIS
Abre por t?nel SSH o painel Admin que corre na VPS em Production.
.DESCRIPTION
Requer OpenSSH e autentica??o por chave (ou ssh-agent). O painel e as chaves
ficam na VPS. N?o encaminha PostgreSQL nem o socket Docker.
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 -Servidor root@gabinete.exemplo.pt
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Servidor,
    [ValidateRange(1, 65535)][int]$PortaSsh = 22,
    [ValidateRange(1, 65535)][int]$PortaLocal = 7241,
    [ValidateRange(1, 65535)][int]$PortaRemota = 7241
)

$ErrorActionPreference = 'Stop'
if ($Servidor -notmatch '^[A-Za-z0-9._-]+@[A-Za-z0-9.:\[\]-]+$') { throw 'Indique o servidor como utilizador@host (ex.: root@203.0.113.10).' }
if (-not (Get-Command ssh -ErrorAction SilentlyContinue)) { throw 'OpenSSH (ssh) n?o est? instalado neste computador.' }

$probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $PortaLocal)
try { $probe.Start() }
catch { throw "A porta local $PortaLocal est? ocupada. Escolha outra com -PortaLocal." }
finally { $probe.Stop() }

$tunnel = $null
$sshError = [System.IO.Path]::GetTempFileName()
try {
    # Establish the server identity interactively before starting the hidden, key-only tunnel.
    & ssh -T -p $PortaSsh $Servidor true
    if ($LASTEXITCODE -ne 0) { throw 'N?o foi poss?vel autenticar no servidor SSH.' }
    $tunnel = Start-Process ssh -PassThru -WindowStyle Hidden -RedirectStandardError $sshError -ArgumentList @(
        '-N', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
        '-o', 'ExitOnForwardFailure=yes', '-o', 'ServerAliveInterval=30', '-o', 'ServerAliveCountMax=3',
        '-p', $PortaSsh, '-L', "127.0.0.1:${PortaLocal}:127.0.0.1:${PortaRemota}", $Servidor)
    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        if ($tunnel.HasExited) { throw "O t?nel SSH terminou. Configure uma chave SSH ou ssh-agent. $(Get-Content $sshError -Raw)" }
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $connection = $client.ConnectAsync('127.0.0.1', $PortaLocal)
            if ($connection.Wait(250) -and $client.Connected) { break }
        }
        catch { }
        finally { $client.Dispose() }
        if ((Get-Date) -gt $deadline) { throw 'O t?nel SSH n?o abriu em 30 segundos.' }
        Start-Sleep -Milliseconds 250
    }
    $url = "https://localhost:$PortaLocal/admin/backups"
    Write-Host "Painel em $url (Ctrl+C para terminar o t?nel)."
    Write-Host 'Na primeira utiliza??o, confie no certificado p?blico admin-tls.crt conforme deploy/vps/README.md.'
    Start-Process $url | Out-Null
    while (-not $tunnel.HasExited) { Start-Sleep -Seconds 1 }
    throw "O t?nel SSH foi interrompido. $(Get-Content $sshError -Raw)"
}
finally {
    if ($tunnel -and -not $tunnel.HasExited) { Stop-Process -Id $tunnel.Id -Force }
    Remove-Item -LiteralPath $sshError -ErrorAction SilentlyContinue
}
