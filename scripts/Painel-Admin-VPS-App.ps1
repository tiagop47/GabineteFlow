<#
.SYNOPSIS
Janela para ligar/desligar o túnel SSH do painel Admin da VPS e abri-lo no Edge.
.DESCRIPTION
O painel continua só em loopback na VPS; esta janela apenas encaminha 127.0.0.1:<porta> deste PC.
Com chave SSH o túnel corre escondido. Sem chave abre-se uma consola para a password, que pode ser minimizada.
O servidor escolhido fica em %APPDATA%\GabineteFlow\painel-vps.json (sem passwords).
.EXAMPLE
scripts\Painel-Admin-VPS.cmd
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS-App.ps1 -CriarAtalho
#>
[CmdletBinding()]
param([switch]$CriarAtalho)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

if ($CriarAtalho) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $desktop 'Painel GabineteFlow.lnk'))
    $link.TargetPath = 'powershell.exe'
    $link.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$($MyInvocation.MyCommand.Path)`""
    $link.WorkingDirectory = $scriptDir
    $link.IconLocation = "$env:SystemRoot\System32\imageres.dll,73"
    $link.Description = 'Ligar o painel Admin da VPS por túnel SSH'
    $link.Save()
    Write-Host "Atalho criado: $(Join-Path $desktop 'Painel GabineteFlow.lnk')"
    return
}

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$configDir = Join-Path $env:APPDATA 'GabineteFlow'
$configFile = Join-Path $configDir 'painel-vps.json'
$config = [pscustomobject]@{ Servidor = ''; PortaSsh = 22; Cliente = '' }
try {
    if (Test-Path -LiteralPath $configFile) { $config = Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json }
}
catch { }

$state = @{ Tunnel = $null; Port = 0; Url = ''; Client = ''; ReadyTask = $null; Opened = $false; Since = $null }
$remoteManager = 'sudo -n /opt/gabineteflow/deploy/vps/gf-clientes'

function Show-Error([string]$text) {
    [void][System.Windows.Forms.MessageBox]::Show($text, 'Painel GabineteFlow', 'OK', 'Warning')
}

function Get-Target {
    $server = $serverBox.Text.Trim()
    if ($server -and $server -notmatch '@') { $server = "root@$server" }
    if ($server -notmatch '^[A-Za-z0-9._-]+@[A-Za-z0-9.:\[\]-]+$') {
        Show-Error 'Indique o servidor como utilizador@endereço (ex.: tiago@203.0.113.10).'
        return $null
    }
    $sshPort = 0
    if (-not [int]::TryParse($portBox.Text.Trim(), [ref]$sshPort) -or $sshPort -lt 1 -or $sshPort -gt 65535) {
        Show-Error 'A porta SSH tem de ser um número entre 1 e 65535.'
        return $null
    }
    $client = $clientBox.Text.Trim().ToLowerInvariant()
    if ($client -and $client -cnotmatch '^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$') {
        Show-Error 'O identificador do cliente só pode conter letras minúsculas, dígitos e hífenes.'
        return $null
    }
    try {
        New-Item -ItemType Directory -Force -Path $configDir | Out-Null
        [pscustomobject]@{ Servidor = $server; PortaSsh = $sshPort; Cliente = $client } | ConvertTo-Json | Set-Content -LiteralPath $configFile -Encoding UTF8
    }
    catch { }
    return @{ Server = $server; SshPort = $sshPort; Host = ($server -split '@')[-1]; Client = $client }
}

# Same lookup order as Painel-Admin-VPS.ps1, plus the user's default key.
function Find-Key([string]$hostName) {
    $candidates = @(
        "keys\$hostName.key", "keys\$hostName.pem", "keys\$hostName", "keys\vps.key", "keys\vps.pem",
        "keys\id_ed25519", "keys\id_rsa"
    ) | ForEach-Object { Join-Path $scriptDir $_ }
    $candidates += Join-Path $env:USERPROFILE '.ssh\id_ed25519'
    $candidates += Join-Path $env:USERPROFILE '.ssh\id_rsa'
    foreach ($candidate in $candidates) { if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate } }
    return $null
}

function Find-FreePort {
    foreach ($port in 7241..7260) {
        try {
            $probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $port)
            $probe.Start(); $probe.Stop()
            return $port
        }
        catch { }
    }
    return 0
}

function Test-LocalPort([int]$port) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try { return $client.ConnectAsync('127.0.0.1', $port).Wait(200) -and $client.Connected }
    catch { return $false }
    finally { $client.Dispose() }
}

function Open-Edge {
    if (-not $state.Url) { return }
    try { Start-Process 'msedge.exe' $state.Url | Out-Null }
    catch { Start-Process $state.Url | Out-Null }
}

function Start-Tunnel {
    if ($state.Tunnel -and -not $state.Tunnel.HasExited) { return }
    if (-not (Get-Command ssh -ErrorAction SilentlyContinue)) { Show-Error 'O OpenSSH (ssh) não está instalado neste PC.'; return }
    $target = Get-Target
    if (-not $target) { return }
    $port = Find-FreePort
    if ($port -eq 0) { Show-Error 'Não há nenhuma porta livre entre 7241 e 7260 neste PC.'; return }

    $key = Find-Key $target.Host
    if ($target.Client) {
        $sshOptions = @(
            '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
            '-o', 'PreferredAuthentications=publickey', '-o', 'ConnectTimeout=10',
            '-o', 'ServerAliveInterval=15', '-o', 'ServerAliveCountMax=3'
        )
        if ($key) { $sshOptions += @('-i', $key) }

        $ErrorActionPreference = 'Continue'
        $remotePort = & ssh -T -p $target.SshPort @sshOptions $target.Server "$remoteManager estado $($target.Client) --porta-admin" 2>$null
        $portExit = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        if ($portExit -ne 0 -or [string]$remotePort -cnotmatch '^72[4-9][0-9]$') {
            Show-Error "Não foi possível determinar a porta Admin de '$($target.Client)'. Confirme a chave SSH e o acesso sudo."
            return
        }

        $tunnelArgs = @(
            '-T', '-o', 'ExitOnForwardFailure=yes', '-p', $target.SshPort
        ) + $sshOptions + @(
            '-L', "127.0.0.1:${port}:127.0.0.1:${remotePort}",
            $target.Server,
            "$remoteManager admin-abrir $($target.Client)"
        )
        $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
        $startInfo.FileName = (Get-Command ssh -CommandType Application).Source
        $startInfo.Arguments = ($tunnelArgs | ForEach-Object {
            if ($_ -match '\s') { '"' + $_ + '"' } else { $_ }
        }) -join ' '
        $startInfo.UseShellExecute = $false
        $startInfo.CreateNoWindow = $true
        $startInfo.RedirectStandardInput = $true
        $startInfo.RedirectStandardOutput = $true
        $state.Tunnel = [System.Diagnostics.Process]::Start($startInfo)
        $state.Client = $target.Client
        $state.ReadyTask = $state.Tunnel.StandardOutput.ReadLineAsync()
        $state.Url = "https://localhost:$port/admin/metrics"
        $statusLabel.Text = "A iniciar Admin de '$($target.Client)'..."
    }
    else {
        $sshArgs = @(
            '-N', '-o', 'ExitOnForwardFailure=yes', '-o', 'ServerAliveInterval=30', '-o', 'ServerAliveCountMax=3',
            '-p', $target.SshPort, '-L', "127.0.0.1:${port}:127.0.0.1:7241"
        )
        $hidden = $false
        if ($key) {
            # Hidden only when the key already logs in without prompts; host key must already be known.
            # Windows PowerShell turns redirected native stderr into errors; keep them non-terminating here.
            $ErrorActionPreference = 'Continue'
            & ssh -T -o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=10 -p $target.SshPort -i $key $target.Server true 2>$null
            $hidden = $LASTEXITCODE -eq 0
            $ErrorActionPreference = 'Stop'
        }
        if ($hidden) {
            $sshArgs = @('-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes', '-i', $key) + $sshArgs
            $state.Tunnel = Start-Process ssh -PassThru -WindowStyle Hidden -ArgumentList ($sshArgs + $target.Server)
            $statusLabel.Text = 'A ligar...'
        }
        else {
            $state.Tunnel = Start-Process ssh -PassThru -ArgumentList ($sshArgs + $target.Server)
            $statusLabel.Text = 'Escreva a password na consola que abriu (pode minimizá-la depois).'
        }
        $state.Client = ''
        $state.ReadyTask = $null
        $state.Url = "https://localhost:$port/"
    }
    $state.Port = $port
    $state.Opened = $false
    $state.Since = Get-Date
    Update-View
}

function Stop-Tunnel {
    if ($state.Tunnel) {
        if ($state.Client) {
            try { $state.Tunnel.StandardInput.Close() } catch { }
            if (-not $state.Tunnel.HasExited) {
                if (-not $state.Tunnel.WaitForExit(5000)) {
                    try { $state.Tunnel.Kill() } catch { }
                }
            }
        }
        elseif (-not $state.Tunnel.HasExited) {
            try { Stop-Process -Id $state.Tunnel.Id -Force } catch { }
        }
        try { $state.Tunnel.Dispose() } catch { }
    }
    $state.Tunnel = $null
    $state.ReadyTask = $null
    $state.Client = ''
    $state.Url = ''
    $statusLabel.Text = 'Desligado.'
    Update-View
}

function Install-Key {
    $target = Get-Target
    if (-not $target) { return }
    $private = Join-Path $env:USERPROFILE '.ssh\id_ed25519'
    if (-not (Test-Path -LiteralPath $private)) {
        New-Item -ItemType Directory -Force -Path (Split-Path $private) | Out-Null
        & ssh-keygen -q -t ed25519 -N '""' -f $private
        if ($LASTEXITCODE -ne 0) { Show-Error 'Não foi possível criar a chave SSH.'; return }
    }
    $public = Get-Content -LiteralPath "$private.pub" -Raw
    if ($public -notmatch '^ssh-ed25519 [A-Za-z0-9+/=]+( [^''"`$\\]*)?\s*$') { Show-Error 'Chave pública inesperada.'; return }
    $remote = "umask 077; mkdir -p ~/.ssh; grep -qxF '$($public.Trim())' ~/.ssh/authorized_keys 2>/dev/null || echo '$($public.Trim())' >> ~/.ssh/authorized_keys"
    $statusLabel.Text = 'Confirme a impressão digital do servidor e escreva a password na consola.'
    $process = Start-Process ssh -PassThru -Wait -ArgumentList @('-p', $target.SshPort, $target.Server, "`"$remote`"")
    if ($process.ExitCode -eq 0) {
        $statusLabel.Text = 'Chave instalada. Já pode ligar sem password.'
    }
    else {
        $statusLabel.Text = 'A chave não foi instalada.'
    }
}

function Update-View {
    $running = $state.Tunnel -and -not $state.Tunnel.HasExited
    $connectButton.Enabled = -not $running
    $disconnectButton.Enabled = $running
    $edgeButton.Enabled = $running -and $state.Opened
    $keyButton.Enabled = -not $running
    $serverBox.Enabled = -not $running
    $portBox.Enabled = -not $running
    $clientBox.Enabled = -not $running
}

$form = New-Object System.Windows.Forms.Form
$form.Text = 'Painel GabineteFlow'
$form.ClientSize = New-Object System.Drawing.Size(420, 268)
$form.FormBorderStyle = 'FixedSingle'
$form.MaximizeBox = $false
$form.StartPosition = 'CenterScreen'
$form.Font = New-Object System.Drawing.Font('Segoe UI', 9)

function Add-Control($control, [int]$x, [int]$y, [int]$width, [int]$height) {
    $control.Location = New-Object System.Drawing.Point($x, $y)
    $control.Size = New-Object System.Drawing.Size($width, $height)
    $form.Controls.Add($control)
    return $control
}

$serverLabel = Add-Control (New-Object System.Windows.Forms.Label) 16 14 300 18
$serverLabel.Text = 'Servidor (utilizador@endereço)'
$serverBox = Add-Control (New-Object System.Windows.Forms.TextBox) 16 34 300 24
$serverBox.Text = [string]$config.Servidor
$portLabel = Add-Control (New-Object System.Windows.Forms.Label) 328 14 76 18
$portLabel.Text = 'Porta SSH'
$portBox = Add-Control (New-Object System.Windows.Forms.TextBox) 328 34 76 24
$portBox.Text = [string]$(if ($config.PortaSsh) { $config.PortaSsh } else { 22 })
$clientLabel = Add-Control (New-Object System.Windows.Forms.Label) 16 66 388 18
$clientLabel.Text = 'Cliente (plataforma partilhada; vazio na instalação única)'
$clientBox = Add-Control (New-Object System.Windows.Forms.TextBox) 16 86 388 24
$clientBox.Text = [string]$(if ($config.PSObject.Properties['Cliente']) { $config.Cliente } else { '' })

$connectButton = Add-Control (New-Object System.Windows.Forms.Button) 16 122 124 32
$connectButton.Text = 'Ligar'
$disconnectButton = Add-Control (New-Object System.Windows.Forms.Button) 148 122 124 32
$disconnectButton.Text = 'Desligar'
$edgeButton = Add-Control (New-Object System.Windows.Forms.Button) 280 122 124 32
$edgeButton.Text = 'Abrir no Edge'
$keyButton = Add-Control (New-Object System.Windows.Forms.Button) 16 162 388 28
$keyButton.Text = 'Configurar chave SSH (para não pedir password)'

$statusLabel = Add-Control (New-Object System.Windows.Forms.Label) 16 202 388 54
$statusLabel.Text = 'Desligado.'

$connectButton.Add_Click({ try { Start-Tunnel } catch { Show-Error $_.Exception.Message } })
$disconnectButton.Add_Click({ Stop-Tunnel })
$edgeButton.Add_Click({ Open-Edge })
$keyButton.Add_Click({ try { Install-Key } catch { Show-Error $_.Exception.Message } })
$form.AcceptButton = $connectButton

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 1000
$timer.Add_Tick({
        if (-not $state.Tunnel) { return }
        if ($state.Tunnel.HasExited) {
            Stop-Tunnel
            $statusLabel.Text = 'O túnel fechou. Verifique o servidor, a password ou a chave e volte a ligar.'
            return
        }
        if (-not $state.Opened) {
            if ($state.Client) {
                if (-not $state.ReadyTask -or -not $state.ReadyTask.IsCompleted) {
                    if ($state.Since -and ((Get-Date) - $state.Since).TotalSeconds -gt 150) {
                        $failedClient = $state.Client
                        Stop-Tunnel
                        $statusLabel.Text = "O Admin de '$failedClient' não ficou pronto."
                    }
                    return
                }
                if ($state.ReadyTask.IsFaulted -or $state.ReadyTask.Result -cne 'Admin pronto') {
                    $failedClient = $state.Client
                    Stop-Tunnel
                    $statusLabel.Text = "O Admin de '$failedClient' não ficou pronto."
                    return
                }
            }
            if (Test-LocalPort $state.Port) {
                $state.Opened = $true
                $statusLabel.Text = "Ligado: $($state.Url)`nO certificado do painel é próprio; aceite o aviso do browser ou use -ConfiarCertificado."
                Update-View
                Open-Edge
            }
        }
    })
$timer.Start()

$form.Add_FormClosing({ $timer.Stop(); Stop-Tunnel })
Update-View
[void]$form.ShowDialog()
