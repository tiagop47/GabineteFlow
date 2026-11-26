<#
.SYNOPSIS
    Popula uma instalação de demonstração com dados sintéticos, apenas pela API.

.DESCRIPTION
    Para instalações de DEMONSTRAÇÃO (nunca em produção com dados reais):
    cria famílias/artigos, tipos de serviço, serviços, máquinas, um template
    de pack e, salvo -SemClientes, clientes e marcações fictícios.
    Idempotente: salta pelo nome/email os registos que já existem; nunca
    altera nem apaga dados. A palavra-passe é pedida de forma segura e nunca
    vai para argumentos, ficheiros ou logs.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Popular-Demo.ps1 `
        -BaseUrl https://exemplo.nip.io -Utilizador lider@exemplo.pt
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BaseUrl,

    [string]$Utilizador,

    [switch]$Ensaio,

    [switch]$SemClientes,

    [string]$Gabinete
)

$ErrorActionPreference = 'Stop'
$BaseUrl = $BaseUrl.TrimEnd('/')

# ---------------------------------------------------------------- estado ----
$script:Web = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$script:EstId = $null
$script:ApiError = $null
$script:Falhas = New-Object System.Collections.Generic.List[string]
$script:Criados = 0
$script:Existentes = 0
$script:Falhados = 0

function Write-Step([string]$Text) { Write-Host "`n== $Text" -ForegroundColor Cyan }

function Invoke-GfApi {
    param(
        [string]$Method,
        [string]$Path,
        $Body = $null,
        [string]$Key = ''
    )
    $script:ApiError = $null
    try {
        $headers = @{}
        if ($script:EstId) { $headers['X-Establishment-Id'] = $script:EstId }
        if ($Method -ne 'Get') {
            $csrf = Invoke-RestMethod -Uri "$BaseUrl/api/auth/csrf" -WebSession $script:Web -Method Get
            $headers['X-CSRF-TOKEN'] = $csrf.token
            if ($Key) { $headers['Idempotency-Key'] = $Key }
        }
        $p = @{
            Uri = "$BaseUrl$Path"; Method = $Method
            WebSession = $script:Web; Headers = $headers
        }
        if ($null -ne $Body) {
            $p['ContentType'] = 'application/json; charset=utf-8'
            $p['Body'] = ($Body | ConvertTo-Json -Compress -Depth 6)
        }
        return Invoke-RestMethod @p
    }
    catch {
        $status = ''; $code = ''
        $resp = $_.Exception.Response
        if ($null -ne $resp) {
            try { $status = [int]$resp.StatusCode } catch { $status = '' }
            try {
                $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
                $problem = $sr.ReadToEnd() | ConvertFrom-Json
                $code = $problem.code
            } catch { }
        }
        $script:ApiError = "HTTP $status $code $($_.Exception.Message)".Trim()
        Write-Warning "$Method $Path falhou: $($script:ApiError)"
        return $null
    }
}

function Get-List([string]$Path) {
    $r = Invoke-GfApi -Method Get -Path $Path
    if ($script:ApiError) { throw "Não foi possível ler $Path. $($script:ApiError)" }
    return @($r | Where-Object { $null -ne $_ })
}

function Note-Created([string]$Label, [string]$Name) {
    $script:Criados++
    Write-Host "  + $Label '$Name'"
}

function Note-Existing([string]$Label, [string]$Name) {
    $script:Existentes++
    Write-Host "  = $Label '$Name' já existe"
}

function Note-Failed([string]$Label, [string]$Name) {
    $script:Falhados++
    $script:Falhas.Add("$Label '$Name': $($script:ApiError)")
    Write-Warning "  x $Label '$Name' falhou"
}

# Cria se não existir (idempotente por nome); devolve a vista do registo.
function Ensure-Item {
    param(
        [string]$Label,
        [object[]]$Existing,
        [string]$Name,
        [string]$Path,
        [hashtable]$Body,
        [string]$MatchProperty = 'name'
    )
    $found = @($Existing | Where-Object { ([string]$_.$MatchProperty) -ieq $Name })
    if ($found.Count -gt 0) { Note-Existing $Label $Name; return $found[0] }
    if ($Ensaio) { Note-Created $Label $Name; return $null }
    $r = Invoke-GfApi -Method Post -Path $Path -Body $Body
    if ($script:ApiError) { Note-Failed $Label $Name; return $null }
    Note-Created $Label $Name
    return $r
}

# ---------------------------------------------------------------- dados ----
$Familias = @(
    @{ Nome = 'Cosmética'; Sub = @('Hidratação', 'Limpeza') },
    @{ Nome = 'Proteção solar e pós-solar'; Sub = @('Proteção', 'Pós-solar') },
    @{ Nome = 'Acessórios'; Sub = @() }
)

# caminho da família -> nome do artigo, preço, IVA (%)
$Artigos = @(
    @{ Fam = 'Cosmética/Hidratação'; Nome = 'Creme hidratante facial 50 ml'; Preco = 18.90 },
    @{ Fam = 'Cosmética/Hidratação'; Nome = 'Sérum vitamina C 30 ml'; Preco = 32.50 },
    @{ Fam = 'Cosmética/Limpeza'; Nome = 'Gel de limpeza suave 150 ml'; Preco = 14.90 },
    @{ Fam = 'Cosmética/Limpeza'; Nome = 'Máscara facial purificante 75 ml'; Preco = 16.90 },
    @{ Fam = 'Proteção solar e pós-solar/Proteção'; Nome = 'Spray de proteção SPF50 200 ml'; Preco = 19.90 },
    @{ Fam = 'Proteção solar e pós-solar/Proteção'; Nome = 'Leite solar SPF30 200 ml'; Preco = 17.50 },
    @{ Fam = 'Proteção solar e pós-solar/Pós-solar'; Nome = 'Loção pós-solar com aloé 200 ml'; Preco = 15.90 },
    @{ Fam = 'Proteção solar e pós-solar/Pós-solar'; Nome = 'Acelerador de bronzeado 150 ml'; Preco = 21.90 },
    @{ Fam = 'Acessórios'; Nome = 'Óculos de proteção UV'; Preco = 24.90 },
    @{ Fam = 'Acessórios'; Nome = 'Touca descartável (10 un.)'; Preco = 4.50 }
)

$TiposServico = @('Sessão', 'Tratamento')

$Maquinas = @(
    @{ Nome = 'Solário vertical 1'; Desc = 'Solário vertical com ampola de alta pressão.'; Limpeza = 10 },
    @{ Nome = 'Cabine de colagénio'; Desc = 'Cabine de colagénio para tratamentos de rosto e corpo.'; Limpeza = 5 }
)

# nome, duração, preço, tipo, máquina (ou $null), descrição, ocupa profissional
$Servicos = @(
    @{ Nome = 'Sessão de tratamento facial'; Dur = 45; Preco = 40.00; Tipo = 'Sessão'; Maq = $null; Ocupa = $true; Desc = 'Tratamento de rosto com produtos adequados ao tipo de pele.' },
    @{ Nome = 'Limpeza de pele profunda'; Dur = 60; Preco = 45.00; Tipo = 'Tratamento'; Maq = $null; Ocupa = $true; Desc = 'Limpeza profunda com extração e máscara calmante.' },
    @{ Nome = 'Drenagem linfática'; Dur = 50; Preco = 42.00; Tipo = 'Tratamento'; Maq = $null; Ocupa = $true; Desc = 'Massagem suave para reduzir retenção de líquidos.' },
    @{ Nome = 'Sessão de solário 15 minutos'; Dur = 15; Preco = 8.00; Tipo = 'Sessão'; Maq = 'Solário vertical 1'; Ocupa = $false; Desc = 'Sessão de 15 minutos no solário, com proteção obrigatória.' },
    @{ Nome = 'Sessão de colagénio'; Dur = 30; Preco = 30.00; Tipo = 'Tratamento'; Maq = 'Cabine de colagénio'; Ocupa = $false; Desc = 'Tratamento intensivo de colagénio em cabine.' }
)

$PacientesDemo = @(
    @{ Nome = 'Maria (demo)'; Email = 'maria.demo@exemplo.pt'; Telefone = '+351910000001' },
    @{ Nome = 'João (demo)'; Email = 'joao.demo@exemplo.pt'; Telefone = '+351910000002' },
    @{ Nome = 'Ana (demo)'; Email = 'ana.demo@exemplo.pt'; Telefone = '+351910000003' },
    @{ Nome = 'Pedro (demo)'; Email = 'pedro.demo@exemplo.pt'; Telefone = '+351910000004' },
    @{ Nome = 'Inês (demo)'; Email = 'ines.demo@exemplo.pt'; Telefone = '+351910000005' }
)

$HorasSlot = @('09:30', '10:30', '11:30')
$MaxMarcações = 8
$DiasUteis = 3

# ------------------------------------------------------------- ligação ----
function Connect-AndDiscover {
    if ([string]::IsNullOrWhiteSpace($Utilizador)) {
        $Utilizador = Read-Host 'Utilizador (líder)'
    }
    $secure = Read-Host 'Palavra-passe' -AsSecureString
    $plain = [System.Net.NetworkCredential]::new('', $secure).Password
    try {
        $csrf = Invoke-RestMethod -Uri "$BaseUrl/api/auth/csrf" -WebSession $script:Web -Method Get
        try {
            Invoke-RestMethod -Uri "$BaseUrl/api/auth/login" -Method Post -WebSession $script:Web `
                -Headers @{ 'X-CSRF-TOKEN' = $csrf.token } `
                -ContentType 'application/json; charset=utf-8' `
                -Body (@{ username = $Utilizador; password = $plain } | ConvertTo-Json -Compress) | Out-Null
        }
        catch {
            throw "Login falhou para '$Utilizador'. Verifique o utilizador e a palavra-passe."
        }
    }
    finally { $plain = $null }

    # Estabelecimento ativo: -Gabinete por nome, um só automático, vários pedem escolha.
    $est = @(Get-List '/api/auth/establishments' | Where-Object { $_.operational -ne $false })
    if ($est.Count -eq 0) { throw 'A conta não tem estabelecimentos acessíveis.' }
    $alvo = $null
    if ($Gabinete) {
        $alvo = @($est | Where-Object { $_.name -ieq $Gabinete }) | Select-Object -First 1
        if (-not $alvo) { throw "Gabinete '$Gabinete' não encontrado. Disponíveis: $(($est | ForEach-Object { $_.name }) -join ', ')" }
    }
    elseif ($est.Count -eq 1) { $alvo = $est[0] }
    else {
        Write-Host 'Gabinetes disponíveis:'
        for ($i = 0; $i -lt $est.Count; $i++) {
            Write-Host ("  [{0}] {1} ({2})" -f ($i + 1), $est[$i].name, $est[$i].organizationName)
        }
        $escolha = Read-Host "Escolha o gabinete (1-$($est.Count))"
        $idx = 0
        if (-not [int]::TryParse($escolha, [ref]$idx) -or $idx -lt 1 -or $idx -gt $est.Count) {
            throw 'Escolha de gabinete inválida.'
        }
        $alvo = $est[$idx - 1]
    }
    $script:EstId = $alvo.id

    $me = Invoke-GfApi -Method Get -Path '/api/auth/me'
    if ($script:ApiError) { throw "Sessão inválida após login. $($script:ApiError)" }
    if ($me.mustChangePassword) {
        throw 'O utilizador tem de alterar a palavra-passe no primeiro acesso (must_change_password). Faça login na app e mude-a antes de correr este script.'
    }
    if ($me.clinicId -ne $script:EstId) {
        throw "O gabinete escolhido não corresponde à sessão (clinicId $($me.clinicId))."
    }
    Write-Host "Sessão: $($me.name) @ $($me.clinicName) ($($me.timeZone))"
    return $me
}

# ----------------------------------------------------------------- main ----
$me = $null
$descobertaFalhou = $false
try {
    $me = Connect-AndDiscover
}
catch {
    if (-not $Ensaio) { throw }
    $descobertaFalhou = $true
    Write-Warning "Não foi possível ligar/autenticar ($($_.Exception.Message)). Em -Ensaio mostra-se o plano base."
}

$FamiliasApi = @(); $ArtigosApi = @(); $TiposApi = @(); $EquipApi = @()
$ServicosApi = @(); $PacksApi = @(); $PacientesApi = @(); $PraticantesApi = @()

if (-not $descobertaFalhou) {
    try {
        $FamiliasApi = @(Get-List '/api/articles/families')
        $ArtigosApi = @(Get-List '/api/articles')
        $TiposApi = @(Get-List '/api/catalog-types')
        $EquipApi = @(Get-List '/api/equipment')
        $ServicosApi = @(Get-List '/api/services')
        $PacksApi = @(Get-List '/api/session-packs/templates')
        $PraticantesApi = @(Get-List '/api/practitioners' | Where-Object { $_.active -ne $false })
        if (-not $SemClientes) {
            $PacientesApi = @(Get-List '/api/patients?query=demo')
        }
    }
    catch {
        if (-not $Ensaio) { throw }
        $descobertaFalhou = $true
        Write-Warning "Leituras falharam ($($_.Exception.Message)). Em -Ensaio assume-se catálogo vazio."
        $FamiliasApi = @(); $ArtigosApi = @(); $TiposApi = @(); $EquipApi = @()
        $ServicosApi = @(); $PacksApi = @(); $PacientesApi = @(); $PraticantesApi = @()
    }
}

# ------------------------------------------------------- catálogo artigos --
Write-Step 'Famílias e artigos'
$familiaIds = @{}
foreach ($f in $Familias) {
    $pai = Ensure-Item -Label 'Família' -Existing $FamiliasApi -Name $f.Nome `
        -Path '/api/articles/families' -Body @{ name = $f.Nome; parentId = $null; sortOrder = 0 }
    if ($pai) { $familiaIds[$f.Nome] = $pai.id }
    foreach ($sub in $f.Sub) {
        $filho = Ensure-Item -Label 'Subfamília' -Existing $FamiliasApi -Name $sub `
            -Path '/api/articles/families' -Body @{ name = $sub; parentId = $pai.id; sortOrder = 0 }
        if ($filho) { $familiaIds["$($f.Nome)/$sub"] = $filho.id }
    }
}
foreach ($a in $Artigos) {
    $famId = $null
    if ($a.Fam -and $familiaIds.ContainsKey($a.Fam)) { $famId = $familiaIds[$a.Fam] }
    $null = Ensure-Item -Label 'Artigo' -Existing $ArtigosApi -Name $a.Nome -Path '/api/articles' `
        -Body @{ name = $a.Nome; price = $a.Preco; taxRate = 23; kind = 'Product'; familyId = $famId }
}
# Artigo do template de pack (pack de sessões vendido como artigo de serviço).
$packArticle = Ensure-Item -Label 'Artigo' -Existing $ArtigosApi -Name 'Pack 10 sessões' -Path '/api/articles' `
    -Body @{ name = 'Pack 10 sessões'; price = 350.00; taxRate = 23; kind = 'Service'; familyId = $null }

# ------------------------------------------------------ tipos e máquinas --
Write-Step 'Tipos de serviço'
$tipoIds = @{}
foreach ($t in $TiposServico) {
    $v = Ensure-Item -Label 'Tipo de serviço' -Existing $TiposApi -Name $t -Path '/api/catalog-types' `
        -Body @{ kind = 'Service'; name = $t }
    if ($v) { $tipoIds[$t] = $v.id }
}

Write-Step 'Máquinas'
$maqIds = @{}
foreach ($m in $Maquinas) {
    $v = Ensure-Item -Label 'Máquina' -Existing $EquipApi -Name $m.Nome -Path '/api/equipment' `
        -Body @{ name = $m.Nome; published = $false; publicDescription = $m.Desc; inMaintenance = $false; cleanupMinutes = $m.Limpeza }
    if ($v) { $maqIds[$m.Nome] = $v.id }
}

# ------------------------------------------------------------- serviços ----
Write-Step 'Serviços'
foreach ($s in $Servicos) {
    $typeId = $null; if ($s.Tipo -and $tipoIds.ContainsKey($s.Tipo)) { $typeId = $tipoIds[$s.Tipo] }
    $eqId = $null; if ($s.Maq -and $maqIds.ContainsKey($s.Maq)) { $eqId = $maqIds[$s.Maq] }
    $v = Ensure-Item -Label 'Serviço' -Existing $ServicosApi -Name $s.Nome -Path '/api/services' `
        -Body @{
            name = $s.Nome; durationMinutes = $s.Dur; price = $s.Preco
            typeId = $typeId; equipmentId = $eqId; description = $s.Desc
            occupiesPractitioner = $s.Ocupa
        }
    if ($v -and -not @($ServicosApi | Where-Object { $_.id -eq $v.id }).Count) { $ServicosApi += $v }
}

# --------------------------------------------------------- template pack ---
Write-Step 'Template de pack'
$svcFacial = @($ServicosApi | Where-Object { $_.name -eq 'Sessão de tratamento facial' }) | Select-Object -First 1
$svcFacialId = if ($svcFacial) { $svcFacial.id } else { $null }
$packTpl = Ensure-Item -Label 'Template de pack' -Existing $PacksApi -Name 'Pack 10 sessões' `
    -Path '/api/session-packs/templates' -MatchProperty 'articleName' `
    -Body @{ articleId = $packArticle.id; serviceId = $svcFacialId; sessionCount = 10; validityDays = 180 }

# ------------------------------------------------------------- clientes ----
$PacientesFinais = @()
if ($SemClientes) {
    Write-Step 'Clientes e marcações (ignorados por -SemClientes)'
}
elseif ($Ensaio) {
    Write-Step 'Clientes e marcações'
    foreach ($p in $PacientesDemo) {
        $existe = @($PacientesApi | Where-Object { $_.email -ieq $p.Email }).Count -gt 0
        if ($existe) { Note-Existing 'Cliente' $p.Nome } else { Note-Created 'Cliente' $p.Nome }
    }
    Write-Host "  + ~$MaxMarcações marcações nos próximos $DiasUteis dias úteis (ensaio)"
    $script:Criados += $MaxMarcações
}
else {
    Write-Step 'Clientes'
    foreach ($p in $PacientesDemo) {
        $existe = @($PacientesApi | Where-Object { $_.email -ieq $p.Email }) | Select-Object -First 1
        if ($existe) { Note-Existing 'Cliente' $p.Nome; $PacientesFinais += $existe; continue }
        $novo = Invoke-GfApi -Method Post -Path '/api/patients' -Body @{
            name = $p.Nome; email = $p.Email; phone = $p.Telefone
        }
        if ($script:ApiError) { Note-Failed 'Cliente' $p.Nome } else {
            Note-Created 'Cliente' $p.Nome
            $PacientesFinais += $novo
        }
    }

    # ---------------------------------------------------------- marcações --
    Write-Step 'Marcações'
    $servicosOk = @($ServicosApi | Where-Object { $_.active -ne $false })
    if ($PacientesFinais.Count -eq 0 -or $servicosOk.Count -eq 0 -or $PraticantesApi.Count -eq 0) {
        $script:Falhados++
        $script:Falhas.Add('Marcações: faltam clientes, serviços ou profissionais.')
        Write-Warning 'Marcações ignoradas: é preciso pelo menos um cliente, um serviço e um profissional.'
    }
    else {
        # Já marcados no período para não duplicar entre execuções.
        $hoje = [DateTime]::UtcNow.Date
        $de = $hoje.ToString('yyyy-MM-ddTHH:mm:ssZ')
        $ate = $hoje.AddDays(10).ToString('yyyy-MM-ddTHH:mm:ssZ')
        $marcados = @()
        try { $marcados = @(Get-List "/api/appointments?from=$de&to=$ate") }
        catch { Write-Warning "Não foi possível listar marcações existentes; pode haver duplicados. $($_.Exception.Message)" }
        $jaMarcado = @{}
        foreach ($a in $marcados) {
            try {
                $sec = [DateTimeOffset]::Parse($a.startsAt).ToUnixTimeSeconds()
                $jaMarcado["$($a.patientId)|$($a.serviceId)|$sec"] = $true
            } catch { }
        }

        # Fuso do gabinete -> horas locais plausíveis de atendimento.
        $tzNome = switch ($me.timeZone) {
            'Europe/Lisbon' { 'GMT Standard Time' }
            'Atlantic/Madeira' { 'GMT Standard Time' }
            'Atlantic/Azores' { 'Azores Standard Time' }
            default { 'UTC' }
        }
        $tz = [TimeZoneInfo]::FindSystemTimeZoneById($tzNome)

        # Candidatos fixos: 3 horários por cada um dos próximos N dias úteis.
        # A atribuição paciente/serviço/profissional depende do índice do
        # candidato, por isso repetir o script não duplica marcações.
        $candidatos = New-Object System.Collections.Generic.List[object]
        $dias = 0; $d = 0
        while ($dias -lt $DiasUteis -and $d -lt 21) {
            $dia = $hoje.AddDays($d); $d++
            if ($dia.DayOfWeek -eq 'Saturday' -or $dia.DayOfWeek -eq 'Sunday') { continue }
            $dias++
            foreach ($h in $HorasSlot) {
                $partes = $h -split ':'
                $local = [DateTime]::new($dia.Year, $dia.Month, $dia.Day, [int]$partes[0], [int]$partes[1], 0)
                $utc = [TimeZoneInfo]::ConvertTimeToUtc($local, $tz)
                $utcOff = New-Object DateTimeOffset($utc, [TimeSpan]::Zero)
                $candidatos.Add(@{ Local = $local; Utc = $utc; UtcOff = $utcOff })
            }
        }

        $n = 0
        $total = [Math]::Min($candidatos.Count, $MaxMarcações)
        for ($i = 0; $i -lt $total; $i++) {
            $cand = $candidatos[$i]
            $paciente = $PacientesFinais[$i % $PacientesFinais.Count]
            $servico = $servicosOk[$i % $servicosOk.Count]
            $prof = $PraticantesApi[$i % $PraticantesApi.Count]
            $sec = $cand.UtcOff.ToUnixTimeSeconds()
            if ($jaMarcado.ContainsKey("$($paciente.id)|$($servico.id)|$sec")) { continue }
            $inicio = $cand.Utc.ToString("yyyy-MM-ddTHH:mm:ssZ")
            $key = "demo-$($paciente.id)-$($servico.id)-$sec"
            $r = Invoke-GfApi -Method Post -Path '/api/appointments' -Key $key -Body @{
                patientId = $paciente.id; serviceId = $servico.id; practitionerId = $prof.id
                startsAt = $inicio; durationMinutes = $servico.durationMinutes
                expectedPrice = $servico.price; administrativeNotes = 'Marcação de demonstração.'
            }
            if ($script:ApiError) {
                if ($script:ApiError -match '409|Conflict') { Write-Host "  = marcação $inicio ignorada (conflito)"; continue }
                Note-Failed 'Marcação' "$($paciente.name) $inicio"
                $n++
                continue
            }
            Note-Created 'Marcação' "$($paciente.name) $($cand.Local.ToString('dd/MM HH:mm')) $($servico.name)"
            $n++
        }
        if ($n -eq 0 -and -not $descobertaFalhou) {
            Write-Host '  = marcações de demonstração já existiam'
        }
    }
}

# ---------------------------------------------------------------- resumo ---
Write-Step 'Resumo'
if ($Ensaio) { Write-Host '  (ensaio — nada foi escrito)' }
Write-Host "  Criados:    $($script:Criados)"
Write-Host "  Já existiam: $($script:Existentes)"
Write-Host "  Falhados:   $($script:Falhados)"
if ($script:Falhas.Count -gt 0) {
    foreach ($f in $script:Falhas) { Write-Warning "  - $f" }
}
if ($script:Falhados -gt 0) { exit 1 }
exit 0
