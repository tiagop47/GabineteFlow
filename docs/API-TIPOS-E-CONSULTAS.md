# Tipos, JSON e consultas da API

Os pedidos e respostas usam DTOs com tipos CLR: `Guid`, `DateOnly`, `DateTimeOffset`, `decimal`, `int`, `bool` e enums conforme o campo. As entidades EF não são respostas HTTP. As ações que devolvem dados declaram `ActionResult<T>`; ações sem corpo mantêm `IActionResult`. Alguns DTOs recebem datas como texto validado pelo serviço, por exemplo `AddWaitlistEntry` usa `string` para `earliestStart` e `latestEnd`.

A configuração central de `Api/DependencyInjection.cs`, chamada pelo arranque em `Program.cs`, aplica o mesmo contrato a MVC e HTTP JSON:

- O corpo de qualquer pedido está limitado a **256 KiB** (`RequestBodyLimitMiddleware`), verificado antes de autenticação, CSRF e leitura do JSON: acima disso a resposta é **413**. Um endpoint pode baixar o limite com `[RequestSizeLimit]` (o webhook do Resend usa 64 KiB); aumentá-lo exige decisão registada aqui. O PNG público tem um limite próprio de 160 KiB, conforme o [contrato de fotografia](MARCACAO-ONLINE.md#cartões-de-disponibilidade-e-fotografias).
- Campos desconhecidos num pedido devolvem **400**, antes do serviço de negócio. Por exemplo, `organizationId` não pode ser enviado na criação de um paciente: a empresa vem da sessão.
- Enums usam nomes JSON, por exemplo `"Income"` e `"Cash"`. Valores numéricos, incluindo `"0"`, são recusados.
- Campos numéricos aceitam tokens numéricos ou strings numéricas à entrada. Por exemplo, `price: 25.50` e `price: "25.50"` são válidos; o retorno continua a conter um número JSON.
- Identificadores e datas são representados por strings JSON, mantendo os tipos próprios dentro do programa. Não há conversão geral de propriedades para `string`.

Os limites fixos definidos em `Api/DependencyInjection.cs` rejeitam excesso com 429 e sem fila. Agenda Inteligente e Comunicações usam utilizador com fallback para IP. As restantes políticas usam IP.

| Política | Limite |
| --- | --- |
| `smart-scheduling` | 60/min |
| `communications` | 30/min |
| `public-booking` | 60/min |
| `public-booking-request` | 5/10 min |
| `login` | 10/min |
| `patient-portal-link` | 5/min |
| `patient-portal-redeem` | 10/min |

Na agenda, respostas completas e respostas pessoais têm DTOs distintos. A serialização mantém as formas existentes, sem discriminador adicional. O DTO pessoal omite preços e notas administrativas; o detalhe pessoal também omite pagamentos e enriquecimento XD. A autorização continua a ser decidida no backend.

## Leituras da base de dados

**Regra para código novo:** as entidades declaram propriedades de navegação para as tabelas relacionadas, e as leituras usam essas navegações num `Select` com só os campos que a API devolve, em vez de `join` manuais. Exemplo: `SalesRepository` (`x.Patient.Name`, `x.Lines`). O código existente muda quando for tocado, sem migração em massa. Não se aplica às tabelas do XD, que continuam isoladas no adaptador.

Não há lazy loading. Não usar `Include`: leituras projetam navegações com `Select`, só com os campos necessários, `AsNoTracking`, limites/paginação e cancelamento. Um DTO criado depois de carregar entidades não reduz, por si só, o SQL executado.

A autorização projeta empresa, acessos ativos, estado operacional da subscrição e módulos ativos. Usa quatro SELECTs, independentemente de haver um ou dez gabinetes. O histórico pede todos os contextos autorizados em lote. A decisão usa uma ligação de leitura com snapshot consistente e não tem cache entre pedidos: suspensões e revogações são reavaliadas.

## Desempenho das consultas

O teste opt-in `QueryExplainTests` cria uma base descartável com as migrations da API e do Admin. A instalação sintética tem uma empresa, cinco gabinetes, 40 profissionais, dez máquinas, 30 000 pacientes, 402 800 marcações, 278 406 movimentos de caixa e 20 445 mensagens (lembretes e aniversários). Usa a fixture de provisionamento, o construtor de contas de teste e as entidades de domínio para gerar o histórico na base de teste. A agenda cobre 104 semanas anteriores e duas a partir de 23/11/2026. A API usa um relógio fixo nesse dia às 12:00 UTC. As contagens de saúde das comunicações leem o relógio do sistema.

O teste atualiza as estatísticas com `VACUUM (ANALYZE)`, percorre os endpoints reais e regista os comandos do EF e os parâmetros. Faz dois aquecimentos e nove medições de cada percurso HTTP e de cada comando com `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)`. O worker usa o mesmo comando para reservar qualquer mensagem pendente, incluindo lembretes e aniversários. O teste captura esse comando antes de o worker prosseguir e reverte cada execução instrumentada. A resolução do acesso usa a infraestrutura de testes e o XD é simulado. Os tempos HTTP incluem a aplicação e a serialização no `TestServer`.

### Medições locais de 03/12/2026

Comparação consecutiva na mesma base preenchida, antes e depois de aplicar a migration. Para o primeiro bloco, o intercetor repôs o predicado anterior nas duas instruções do quadro de máquinas e confirmou-se que o SQL coincidia com o capturado na revisão anterior. O ensaio correu em Windows ARM64 com PostgreSQL 18.7 em Docker (2 vCPU e 957 MiB disponíveis para a VM). As quatro amostras de CPU do anfitrião durante os blocos de medição variaram entre 17% e 30%. Os buffers dos planos abaixo estavam em cache. Os resultados cobrem uma instalação sintética e pedidos sequenciais. A capacidade da VPS com 20 instalações em simultâneo continua por medir.

Os tempos SQL são a soma das medianas de execução dos comandos de cada percurso, em ms. A coluna HTTP apresenta a mediana do percurso completo. As linhas examinadas referem-se aos nós principais e incluem as linhas rejeitadas pelos filtros.

| Percurso | Comandos | SQL antes → depois (ms) | HTTP antes → depois (ms) | Plano e linhas examinadas |
| --- | ---: | ---: | ---: | --- |
| Agenda diária e quadro de máquinas | 24 | 54,535 → 3,996 | 78,11 → 41,34 | Agenda por bitmap, 152 marcações. Sessões de máquina, 20 140 → 380 marcações e 30 000 → 37 pacientes para devolver 37 sessões. |
| Agenda semanal da equipa | 6 | 9,373 → 9,624 | 12,40 → 12,25 | Bitmap sobre 760 marcações, 744 após filtrar o estado. Leitura de 744 pacientes em lote. |
| Hoje | 20 | 4,055 → 3,911 | 19,30 → 17,29 | Bitmap para 152 marcações do dia, índice de marcações pendentes para 40 pedidos e índice da outbox para 191 mensagens pendentes. |
| Vagas públicas para serviço com máquina | 11 | 1,227 → 0,873 | 16,84 → 14,13 | Bitmap sobre 200 marcações, 144 após filtros. A componente de máquina no bitmap passa de 10 070 para 342 entradas de índice. |
| Pesquisa de pacientes por «Silva» | 5 | 20,295 → 20,443 | 16,16 → 14,69 | Contagem por bitmap com trigramas sobre 3 032 linhas. Na página ordenada, o índice de nome percorre 2 431 linhas e o filtro descarta 2 420 antes do limite de 10. |
| Caixa diária | 6 | 0,301 → 0,296 | 4,98 → 3,78 | Bitmap pelos índices de data de caixa e criação, 35 movimentos. |
| Relatório mensal de atividade | 5 | 22,291 → 21,528 | 8,94 → 8,17 | Cada um dos dois agregados percorre 3 216 marcações por bitmap e agrega 3 192, produzindo 8 grupos por profissional e 3 por serviço. |
| Reserva de mensagem da outbox | 1 | 0,077 → 0,098 | — | Índice por estado e próxima tentativa, seguido da chave primária. Uma mensagem reservada com `FOR UPDATE SKIP LOCKED`. |

A consulta das sessões de máquina passa de **50,036 para 0,344 ms** e de 10 654 para 303 acessos a blocos partilhados. Antes, o índice por gabinete e máquina deixava o fim da ocupação como filtro residual, e o `Hash Join` lia todos os pacientes. Depois, o índice parcial `IX_Appointments_EquipmentBoardOccupancy` usa `ClinicId` e `EquipmentBusyUntilUtc` para restringir o intervalo, e o `Nested Loop` usa a chave primária dos pacientes. A restrição `appointment_equipment_occupancy` garante o fim de ocupação em todas as marcações com máquina. A resposta JSON completa do quadro foi idêntica nos dois ensaios. A migration demorou 241 ms na base preenchida e o índice ocupa 2,84 MiB.

Os planos medidos usaram ordenações em memória, com zero blocos temporários. O quadro de máquinas apresenta um padrão N+1 de seis comandos por máquina elegível para calcular a próxima vaga, além das leituras fixas. A pesquisa pública manteve 11 comandos com oito profissionais ou um só. O filtro residual da pesquisa paginada de pacientes e a repetição de consultas por máquina ficam registados para medição numa evolução futura.

### Repetir localmente

Na raiz do repositório, abrir uma sessão PowerShell para o ensaio e reservar a porta `55494` e o nome `gf-explain-pg`. O teste exige PostgreSQL 18 em loopback e cria e elimina uma base própria. A palavra-passe é gerada para o contentor descartável e passada à sessão de teste. Para reproduzir o plano anterior, correr os mesmos comandos na revisão `8d00192`, que contém o benchmark e antecede a migration do índice.

```powershell
Remove-Item Env:POSTGRES_PASSWORD -ErrorAction SilentlyContinue
$explainPassword = [guid]::NewGuid().ToString('N')
$explainContainer = docker run -d --rm --name gf-explain-pg -p 127.0.0.1:55494:5432 -e POSTGRES_USER=gabineteflow -e "POSTGRES_PASSWORD=$explainPassword" postgres:18
if ($LASTEXITCODE -ne 0) { throw 'Falha ao criar o contentor de benchmark.' }
try {
    $explainReady = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        docker exec $explainContainer pg_isready -h 127.0.0.1 -U gabineteflow | Out-Null
        if ($LASTEXITCODE -eq 0) { $explainReady = $true; break }
        Start-Sleep -Seconds 1
    }
    if (!$explainReady) { throw 'PostgreSQL indisponível.' }
    $env:GABINETEFLOW_TEST_POSTGRES = "Host=127.0.0.1;Port=55494;Database=postgres;Username=gabineteflow;Password=$explainPassword"
    $env:GABINETEFLOW_QUERY_EXPLAIN = Join-Path $PWD ".local/query-explain/$(Get-Date -Format yyyyMMdd-HHmmss)"
    dotnet test backend/Tests/Api.Integration.Tests --artifacts-path .local/build --filter FullyQualifiedName~QueryExplainTests --logger 'console;verbosity=detailed'
    if ($LASTEXITCODE -ne 0) { throw 'Falha no benchmark.' }
} finally {
    docker stop $explainContainer
    Remove-Item Env:GABINETEFLOW_QUERY_EXPLAIN,Env:GABINETEFLOW_TEST_POSTGRES -ErrorAction SilentlyContinue
    Remove-Variable explainPassword
}
```

Os JSON da pasta de saída contêm os comandos, parâmetros sintéticos, amostras de planeamento e execução, buffers e plano da amostra mediana de cada comando.

## Escritas, versões e registos clínicos

As respostas ProblemDetails da API e do Admin incluem `traceId`, com o mesmo valor no cabeçalho `X-Correlation-Id`. A validação MVC automática devolve instruções em português e omite os valores, caminhos e mensagens internas do binding. As mensagens de regras de negócio escritas pela aplicação (`DomainException`, `ConflictException` e exceções de domínio do Admin) chegam ao cliente com o código `DomainRule` ou com um código de conflito específico, quando o percurso do cliente depende dessa distinção. Exceções técnicas, de infraestrutura ou de fornecedores são mascaradas. O frontend apresenta as mensagens de `DomainRule` e traduz os restantes códigos de erro conhecidos, incluindo a referência para diagnóstico. A expiração da sessão bloqueia o ecrã até à reautenticação com a mesma conta e acesso ao mesmo gabinete (com saída explícita para descartar alterações e voltar a `/entrar`). Os formulários permanecem em memória e os pedidos de escrita exigem uma nova ação do utilizador.

Os handlers HTTP registam novos 5xx com a cadeia de tipos, SQLSTATE quando disponível, stack sanitizada, modelo da rota, identificadores técnicos e `traceId`. O serviço de erros aplica uma segunda sanitização. A revisão de outros chamadores, metadados e registos antigos está nas [pendências](ESTADO-PRODUTO.md#segurança-e-privacidade).

No Kestrel, a transferência chunked conta também bytes de enquadramento para o limite. Ver [testes HTTP](TESTES.md).

Mutações exigem sessão/autorização e CSRF; não repetir automaticamente. Usar ETag/If-Match ou a versão no DTO conforme o endpoint. Conflitos preservam os dados atuais e o formulário local. Erros comuns: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 fora do âmbito, 409 conflito e 412 versão obsoleta. Os contratos de [pacientes](PACIENTES-ORGANIZACAO-API.md), [catálogo](SCHEDULING.md#serviços-e-tipos-de-catálogo) e [aprovação online](MARCACAO-ONLINE.md#aprovação-expiração-e-repetição) documentam os casos com 409 ou 428.

Registos clínicos devolvem `version` desde a criação; o PUT exige a versão lida. Versão ausente/inválida/obsoleta devolve 412. Limites: título 150, notas 4000, diagnóstico 250 e prescrição 1000 caracteres. O cliente conserva a nova versão após guardar.

O POST de registos clínicos aceita o cabeçalho opcional `Idempotency-Key` (até 100 caracteres). A chave é específica do gabinete e do utilizador. Após validar novamente o acesso, a repetição com os mesmos dados devolve 201 com o mesmo ID e o estado atual do registo. A mesma chave com dados diferentes, incluindo outro paciente, devolve 409. O registo, a auditoria de criação e a referência idempotente são gravados na mesma transação. A referência é conservada com o registo e guarda apenas os identificadores e as impressões digitais da chave e do pedido.

## Primitivas PostgreSQL

Consultas e alterações de conjuntos usam LINQ, navegações, `ExecuteUpdate`/`ExecuteDelete`, sem SQL manual quando EF tem equivalente. Não remover atomicidade para obter LINQ. `pg_advisory_xact_lock`, read-only transacional, lock timeout, `FOR UPDATE`/`SKIP LOCKED` e reclamações `UPDATE … RETURNING` podem exigir SQL, concentrado em auxiliares que expliquem o propósito. `PostgresLocks` fornece as primitivas e operadores `ForUpdate()`/`ForUpdateSkipLocked()`. O adaptador XD por MySqlConnector é a exceção técnica.
