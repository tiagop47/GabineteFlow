<#
.SYNOPSIS
Abre por túnel SSH o painel Admin que corre na VPS em Production de qualquer cliente.
.DESCRIPTION
Requer OpenSSH e autenticação por chave (ou ssh-agent). O painel e as chaves
ficam na VPS do respetivo cliente. Não encaminha PostgreSQL nem o socket Docker.
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 gabinete.exemplo.pt
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 root@203.0.113.10 -ConfiarCertificado
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][string]$Servidor,
    [ValidateRange(1, 65535)][int]$PortaSsh = 22,
    [ValidateRange(1, 65535)][int]$PortaLocal = 0,
    [ValidateRange(1, 65535)][int]$PortaRemota = 7241,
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

# Importação automática e opcional do certificado público TLS da VPS do cliente
if ($ConfiarCertificado) {
    if (-not (Get-Command scp -ErrorAction SilentlyContinue)) {
        Write-Warning "Utilitário 'scp' não encontrado. Não foi possível descarregar o certificado TLS automaticamente."
    }
    else {
        $tempCert = [System.IO.Path]::GetTempFileName() + ".crt"
        Write-Host "A descarregar certificado público admin-tls.crt de $Servidor..."
        & scp -P $PortaSsh "${Servidor}:/opt/gabineteflow/deploy/vps/secrets/admin-tls.crt" $tempCert
        if ($LASTEXITCODE -eq 0 -and (Test-Path $tempCert)) {
            Write-Host "A instalar certificado público no repositório de utilizador..."
            & certutil -user -addstore Root $tempCert | Out-Null
            Remove-Item -LiteralPath $tempCert -ErrorAction SilentlyContinue
            Write-Host "Certificado TLS de confiança adicionado com sucesso."
        }
        else {
            Write-Warning "Não foi possível obter o certificado TLS da VPS. O túnel prosseguirá normalmente."
        }
    }
}

$tunnel = $null
$sshError = [System.IO.Path]::GetTempFileName()
try {
    Write-Host "A verificar ligação SSH a $Servidor..."
    & ssh -T -p $PortaSsh $Servidor true
    if ($LASTEXITCODE -ne 0) { throw "Não foi possível autenticar no servidor SSH ($Servidor)." }

    Write-Host "A iniciar túnel seguro para a porta $PortaLocal (remota: $PortaRemota)..."
    $tunnel = Start-Process ssh -PassThru -WindowStyle Hidden -RedirectStandardError $sshError -ArgumentList @(
        '-N', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
        '-o', 'ExitOnForwardFailure=yes', '-o', 'ServerAliveInterval=30', '-o', 'ServerAliveCountMax=3',
        '-p', $PortaSsh, '-L', "127.0.0.1:${PortaLocal}:127.0.0.1:${PortaRemota}", $Servidor)

    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        if ($tunnel.HasExited) { throw "O túnel SSH terminou. Verifique o acesso SSH por chave: $(Get-Content $sshError -Raw)" }
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $connection = $client.ConnectAsync('127.0.0.1', $PortaLocal)
            if ($connection.Wait(250) -and $client.Connected) { break }
        }
        catch { }
        finally { $client.Dispose() }
        if ((Get-Date) -gt $deadline) { throw 'O túnel SSH não abriu em 30 segundos.' }
        Start-Sleep -Milliseconds 250
    }

    $url = "https://localhost:$PortaLocal/admin/backups"
    Write-Host ""
    Write-Host "=== PAINEL ADMIN CONECTADO ($Servidor) ===" -ForegroundColor Green
    Write-Host "URL: $url" -ForegroundColor Cyan
    Write-Host "Prima Ctrl+C nesta janela para fechar o túnel." -ForegroundColor Yellow
    Write-Host "=========================================="
    Start-Process $url | Out-Null
    while (-not $tunnel.HasExited) { Start-Sleep -Seconds 1 }
    throw "O túnel SSH foi interrompido. $(Get-Content $sshError -Raw)"
}
finally {
    if ($tunnel -and -not $tunnel.HasExited) { Stop-Process -Id $tunnel.Id -Force }
    Remove-Item -LiteralPath $sshError -ErrorAction SilentlyContinue
}
