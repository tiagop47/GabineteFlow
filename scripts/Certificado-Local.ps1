# Runtime HTTPS setup using Windows certificate APIs; no dotnet SDK required.
function Get-LocalHttpsCertificate([string]$Directory) {
    $settingsFile = Join-Path $Directory 'https.json'
    $pfxFile = Join-Path $Directory 'localhost.pfx'
    $cerFile = Join-Path $Directory 'localhost.cer'
    $settings = $null
    if ((Test-Path $settingsFile) -and (Test-Path $pfxFile) -and (Test-Path $cerFile)) {
        $settings = Get-Content $settingsFile -Raw | ConvertFrom-Json
        $certificate = Get-Item ("Cert:\CurrentUser\My\" + $settings.thumbprint) -ErrorAction SilentlyContinue
        if (-not $certificate -or $certificate.NotAfter -lt (Get-Date).AddDays(7)) { $settings = $null }
    }
    if (-not $settings) {
        Write-Host 'A preparar o certificado HTTPS deste computador...'
        $certificate = New-SelfSignedCertificate -DnsName 'localhost' -Type SSLServerAuthentication -CertStoreLocation 'Cert:\CurrentUser\My' -FriendlyName 'GabineteFlow localhost' -NotAfter (Get-Date).AddYears(2) -KeyExportPolicy Exportable -KeyAlgorithm RSA -KeyLength 2048
        $password = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
        $securePassword = ConvertTo-SecureString $password -AsPlainText -Force
        Export-PfxCertificate -Cert $certificate -FilePath $pfxFile -Password $securePassword -Force | Out-Null
        Export-Certificate -Cert $certificate -FilePath $cerFile -Force | Out-Null
        $settings = [pscustomobject]@{ thumbprint = $certificate.Thumbprint; password = $password }
        [IO.File]::WriteAllText($settingsFile, ($settings | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    }
    if (-not (Test-Path ("Cert:\CurrentUser\Root\" + $settings.thumbprint))) {
        Write-Host 'Confirme a confianca no certificado local do GabineteFlow se o Windows solicitar.'
        Import-Certificate -FilePath $cerFile -CertStoreLocation 'Cert:\CurrentUser\Root' | Out-Null
    }
    return @{ Path = $pfxFile; Password = $settings.password }
}
