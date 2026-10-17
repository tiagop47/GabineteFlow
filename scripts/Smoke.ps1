param(
    [string]$BaseUrl = 'https://localhost:7240',
    [Parameter(Mandatory=$true)][string]$Username,
    [Parameter(Mandatory=$true)][Security.SecureString]$Password
)
$ErrorActionPreference = 'Stop'
$session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
function Write-Api([string]$Path, $Body, [string]$Key = '') {
    $csrf = Invoke-RestMethod -Uri "$BaseUrl/api/auth/csrf" -WebSession $session
    $headers = @{ 'X-CSRF-TOKEN' = $csrf.token }
    if ($Key) { $headers['Idempotency-Key'] = $Key }
    $parameters = @{ Uri = "$BaseUrl$Path"; Method = 'Post'; WebSession = $session; Headers = $headers }
    if ($null -ne $Body) { $parameters.ContentType = 'application/json'; $parameters.Body = ConvertTo-Json $Body -Compress }
    Invoke-RestMethod @parameters
}
$plainPassword = [System.Net.NetworkCredential]::new('', $Password).Password
try { Write-Api '/api/auth/login' @{ username = $Username; password = $plainPassword } | Out-Null }
finally { $plainPassword = $null }
try {
    $patient = Write-Api '/api/patients' @{ name = 'Paciente de demonstração'; email = 'paciente@example.invalid' }
    $service = Write-Api '/api/services' @{ name = 'Sessão de demonstração'; durationMinutes = 45; price = 35 }
    $practitioner = Write-Api '/api/practitioners' @{ name = 'Profissional de demonstração' }
    $key = [guid]::NewGuid().ToString()
    $body = @{ patientId = $patient.id; serviceId = $service.id; practitionerId = $practitioner.id; startsAt = [DateTimeOffset]::UtcNow.AddDays(1).ToString('o') }
    $appointment = Write-Api '/api/appointments' $body $key
    $replay = Write-Api '/api/appointments' $body $key
    if ($appointment.id -ne $replay.id) { throw 'A repetição criou outra marcação.' }
    $result = Invoke-RestMethod -Uri "$BaseUrl/api/appointments/$($appointment.id)?enrichXd=true" -WebSession $session
    $result | ConvertTo-Json -Depth 5
    Write-Host "Persistido: $($appointment.id). Guarde este ID para consultar após reiniciar a API."
}
finally { Write-Api '/api/auth/logout' $null | Out-Null }
