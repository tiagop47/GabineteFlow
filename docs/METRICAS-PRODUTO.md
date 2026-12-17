# Métricas de produto por cliente

Contrato por aprovar e implementar; todos os componentes novos são propostas. Ver [pendências](ESTADO-PRODUTO.md#outras-pendências). Preserva comportamento funcional e contratos HTTP existentes.

## 1. Objetivo e exclusões

### Objetivo

Medir atrito na marcação pública, tempos da receção/caixa e erros `409`/`412`/`5xx`. Semáforo por cliente no [Admin por túnel SSH](PLATAFORMA-MULTI-INSTANCIA.md), `/admin/metrics`, para acompanhamento/visitas no mês experimental.

### Exclusões (não-objetivos)

- Proibidos cliques individuais, cursor, scroll, mapas de calor e gravação de sessões.
- Sem terceiros, scripts/pixels externos, cookies de analítica, `localStorage`, `sessionStorage` ou fingerprinting.
- Sem avaliação individual, associação a `UserId`/`StaffMemberId`/`PractitionerId` ou produtividade na aplicação operacional.
- Sem dados pessoais/clínicos: IDs de paciente/titular/marcação/venda/movimento, nomes, contactos, NIF, nascimento, notas, texto livre, montantes ou URLs com dados.
- `/g/:slug`, `/marcar/:slug`, `/lojas`: apenas contagens agregadas no servidor, sem visitante identificado ou correlação de sessões.

## 2. Catálogo de eventos

### Esquema comum e regras de recolha

Eventos no servidor, preferencialmente na conclusão do negócio; envelope em memória antes da agregação diária:

| Campo | Tipo/regra |
| --- | --- |
| `organization_id` | `Guid` obrigatório de `InstallationCompany` |
| `clinic_id` | `Guid?` resolvido por sessão/`X-Establishment-Id` ou `{slug}`; nulo em `/api/public/home`, `/api/public/stores` e jobs globais |
| `bucket_date` | `DateOnly`, dia UTC (`DateOnly.FromDateTime(utcNow)`) |
| `event_name` | Catálogo fechado, até 64 caracteres ASCII |
| `coarse_role` | `Anonymous`, `Patient`, `Reception`, `Practitioner`, `Admin`, `System` |
| `module` | `Core`, `OnlineBooking`, `Communications`, `SmartScheduling`, `XdSync`, `Reports` |
| `status_code` | `smallint` aberto `100..599`; HTTP efetivo ou `200`/`500` em workers. Não descartar/forçar códigos, incluindo `410`, `413`, `423`, `428` |
| `outcome` | `Success`, `Replayed`, `Conflict`, `StaleVersion`, `ValidationFailed`, `RateLimited`, `ServerError`, `Skipped` |
| `channel_or_source` | Enumeração por evento, até 24 caracteres; opcional |
| `server_duration_ms` | Inteiro ≥ 0, truncado a 600000 |
| `task_duration_ms` | Inteiro opcional de `X-Task-Duration-Ms`, declarado pelo cliente e não confiável; apenas receção/caixa, `0..600000`, `Success`. Erros, repetições ou valor inválido: ignorar sem falhar o pedido. Supressão k=5 na escrita |

`SigningSession.Scheme` fixa `Patient` sem procurar papel: o principal só contém `NameIdentifier`, `signing_clinic` e `signing_session`. No portal, usar `IPatientPortalIdentity.Role` (`Patient`).

Dias UTC seguem `AdminRepository.GetOrganizationActivityAsync`; caixa usa dia local (`Clinic.TimeZone`/`OperationalClinic.TimeZone`, omissão `Europe/Lisbon`). O contrato admite desvio de fronteira de uma hora no verão na leitura direcional de 7 dias; numerador e denominador usam timestamps UTC consistentes (`CashMovement.CreatedAt`, nunca `CashDate`).

Mapeamento determinístico:

| Estado | `outcome` |
| --- | --- |
| `200..299` | `Replayed` se `Idempotency-Replayed=true`; restante `Success` |
| `409` | `Conflict` |
| `412` | `StaleVersion` |
| `429` | `RateLimited` |
| Restantes `400..499` | `ValidationFailed`, conservando código exato (inclui `400`, `401`, `403`, `404`, `410`, `413`, `423`, `428`) |
| `500..599` | `ServerError` (inclui `503` de persistência transitória/XD indisponível ou não configurado) |
| Worker sem trabalho elegível | `200`, `Skipped` |

Emissão só pela interface `ITaskTelemetryCollector` e catálogo tipado `ProductMetricEventCatalog`: 26 descritores imutáveis (`EventName`, `Module`, `AllowedCoarseRoles`, `AllowedChannels`, elegibilidade de duração). HTTP por filtro/atributo `[TrackProductMetric(...)]`; workers por chamadas tipadas em `OutboxProcessor`/`XdCustomerImportService`. Proibidos literais dispersos; testes de contrato obrigatórios.

Além dos dados já excluídos, proibir `TraceId` persistido, `slug` não resolvido, `query`/`search` e exceções não sanitizadas. Reutilizar pontos de `ExceptionMiddleware`, `RequestErrorDiagnostics` (`admin.platform_errors`/`PlatformErrorSanitizer`), `AppointmentNotificationInterceptor`, `OutboxProcessor`, `ReminderRecovery`, `XdReadAdapter`. A ponte só lê padrão de rota (`RoutePattern.RawText`), estado, tipo sem mensagem, papel, âmbito e duração; retira `TraceId`, IDs de entidade e `ConnectionId` antes da fila.

### Eventos do catálogo (26 eventos)

#### A. Funil público e Área de cliente (`OnlineBooking`)

Só campos do envelope e alternativas abaixo. Proibir também IP/User-Agent/cookies/referrers, tokens/HMAC de acesso, `bookingResume`, parâmetros de serviço/profissional/data/retoma, Idempotency-Key/If-Match, horários propostos/antigos/novos, duração clínica, consentimento textual/individual, itens/quantidades/preços vendidos, PackId/Description, motivos/reembolsos, contagens de caixa/diferenças XD, traços/hash de documento, ExternalMessageId/erro bruto, CustomerKey/ConnectionId/SQL/erros MySQL. São exclusões adicionais aos dados pessoais, clínicos e financeiros globais.

Abreviaturas: A=Admin, R=Reception, P=Practitioner; «duração» permite `task_duration_ms`. Caminhos abreviados partilham o prefixo anterior na mesma célula.

| # / Evento | Disparo | Papéis; canal/regra |
| --- | --- | --- |
| 1 `public.home.viewed` | GET `/api/public/booking/{slug}/home`, `/api/public/home` | Anonymous; `clinic` com gabinete para funil, `company` com gabinete nulo para contador separado |
| 2 `public.booking_page.loaded` | GET `/api/public/booking/{slug}` | Anonymous/Patient |
| 3 `public.slots.queried` | GET `/api/public/booking/{slug}/slots` | Anonymous/Patient |
| 4 `public.portal_link.requested` | POST `/api/patient-portal/session/{slug}/link` | Anonymous |
| 5 `public.portal_link.redeemed` | POST `/api/patient-portal/session/{slug}/redeem` | Anonymous/Patient |
| 6 `public.booking_request.submitted` | POST `/api/patient-portal/session/{slug}/requests`, alias `/api/public/booking/{slug}/requests` | Patient; Success 201 ou Replayed |
| 7 `public.proposal.responded` | POST `/api/patient-portal/session/{slug}/requests/{id}/proposal/accept`, `/decline` | Patient; `accept`/`decline` |
| 8 `public.pre_intake.submitted` | PUT `/api/patient-portal/session/{slug}/requests/{appointmentId}/pre-intake` | Patient |

#### B. Receção, agenda e marcações (`Core`, `OnlineBooking`, `SmartScheduling`)

| # / Evento | Disparo | Módulo; papéis; canal/duração |
| --- | --- | --- |
| 9 `reception.availability.queried` | GET `/api/availability/slots` | Core; A/R/P |
| 10 `reception.appointment.scheduled` | POST `/api/appointments` | Core; A/R/P; duração, Replayed quando aplicável |
| 11 `reception.online_request.approved` | POST `/api/online-booking/requests/{id}/approve` | OnlineBooking; A/R; duração; `new-patient`/`existing-patient` |
| 12 `reception.online_request.proposed` | POST `/api/online-booking/requests/{id}/propose` | OnlineBooking; A/R; duração; `initial`/`replacement` (substituição Appointment.ProposalReplaced) |
| 13 `reception.appointment.checked_in` | POST `/api/appointments/{id}/arrival`, `/attendance` (Arrived/InService) | Core; A/R/P; duração; `arrival`/`arrived`/`in-service` |
| 14 `reception.appointment.rescheduled` | POST `/api/appointments/{id}/reschedule` | Core; A/R/P |
| 15 `reception.appointment.completed` | POST `/api/appointments/{id}/complete` | Core; A/R/P |
| 16 `reception.appointment.cancelled_or_noshow` | POST `/api/appointments/{id}/cancel`, `/no-show` | Core; A/R/P; `cancel`/`cancel-online-pending`/`no-show`; segundo canal distingue recusa manual de pedido PendingApproval=true |
| 17 `reception.waitlist.approved` | POST `/api/smart-scheduling/waitlist/{id}/approve` | SmartScheduling; A/R; duração |

#### C. Caixa, cobrança e POS (`Core`, `Reports`)

| # / Evento | Disparo | Módulo; papéis; canal/duração |
| --- | --- | --- |
| 18 `cash.appointment.charged` | POST `/api/cash-register/movements` (Income com AppointmentId), `/api/appointments/{id}/settle-pack`, `/settle-free` | Core; A/R; duração; `cash-movement`/`pack`/`free` |
| 19 `pos.sale.completed` | POST `/api/sales` | Core; A/R; duração, Replayed quando aplicável |
| 20 `pos.sale.voided` | POST `/api/sales/{id}/void` | Core; A |
| 21 `cash.day.opened` | POST `/api/cash-register/opening` | Core; A/R |
| 22 `cash.day.blind_closed` | POST `/api/reports/blind-close` | Reports; A/R |

#### D. Pacientes, tablet de assinatura e integrações (`Core`, `Communications`, `XdSync`)

| # / Evento | Disparo | Módulo; papéis; canal |
| --- | --- | --- |
| 23 `reception.patient.created` | POST `/api/patients` | Core; A/R/P |
| 24 `signing.document.completed` | POST `/api/signing/session/sign` | Core; Patient fixado por SigningSession, sem claim de papel |
| 25 `comms.outbox.dispatched` | OutboxProcessor: transição Accepted/Delivered/Failed/Unknown | Communications; System; `sms-reminder`/`sms-birthday`/`sms-other`/`email` |
| 26 `xd.sync.executed` | POST `/api/integrations/xd/sync`, `/api/patients/import-from-xd`, `/api/articles/import-xd`; `XdCustomerImportService.RunOnceAsync` via XdReadAdapter | XdSync; canais/papéis acoplados: `manual-sync`/`patient-import` A/R; `articles-import` só A; `auto-import` só System |

## 3. Agregados e vistas no Admin

Vista exclusiva `/admin/metrics` (`Pages/Metrics/Index.cshtml`), por `AdminApplicationService.GetPlatformMetricsAsync`, `AdminRepository`, `OperationalReadModels.cs`. Acrescentar `ProductMetricDaily`, `AuditActivity.ActorId` e estados/preço/origem necessários às leituras de `AppointmentActivity`, `PatientActivity`, `CashActivity`, `MessageActivity`, `AuditActivity`. Janelas: 7 dias por omissão, 30 e 90.

### Funis direcionais de volume por etapa (sem coorte de sessão)

Excluir repetições idempotentes, validação `400` e erros `>=409`.

- Público: `public.home.viewed` (só `clinic`) → `public.booking_page.loaded` → `public.slots.queried` → `public.portal_link.requested` → `public.portal_link.redeemed` → `public.booking_request.submitted` (`201`) → `reception.online_request.approved` (`200`). Visitas `company` ficam num contador institucional separado.
- Rácio entre etapas: `Ni / max(Ni-1, 1) × 100%`; página/aprovação: `Napproved / max(Nbooking_page.loaded, 1) × 100%`.
- Aviso metodológico obrigatório: são volumes HTTP, sem coorte/utilizadores únicos; podem exceder 100%. Pesquisar várias datas multiplica vagas; entrada direta salta homepage; sessão válida salta pedido/resgate de link. Só tendências/atrito relativo entre versões.
- Fase 2: contrapropostas aceites (`public.proposal.responded`, `accept`) / primeiras propostas (`reception.online_request.proposed`, `initial`).
- Receção Fase 1: (`reception.appointment.scheduled` + `reception.online_request.approved` + `reception.waitlist.approved`) → `reception.appointment.checked_in` → `cash.appointment.charged` (`cash-movement`/`pack`). Fase 2 acrescenta `reception.appointment.completed` antes da cobrança.

### Tempos medianos (`p50`) e `p90`

Calculados por interpolação linear dentro dos *buckets* fixos do histograma persistido em `product_metric_daily` (sem armazenar tempos individuais). Apresentados separadamente para **`task_duration_ms`** (estimativa declarada pelo cliente via `X-Task-Duration-Ms` e **não confiável**, aceite apenas com `outcome = "Success"`, mitigada contra valores extremos pelo uso de percentis sobre *buckets* limitados e pela supressão $k = 5$ na escrita) e **`server_duration_ms`** (latência do servidor):

| Tarefa crítica da receção | Eventos agregados (`outcome = "Success"`) |
| --- | --- |
| **Tempo para marcar** | `reception.appointment.scheduled` + `reception.online_request.approved` + `reception.waitlist.approved` |
| **Tempo para check-in** | `reception.appointment.checked_in` |
| **Tempo para cobrar** | `cash.appointment.charged` + `pos.sale.completed` |

**Regra de amostra mínima e supressão $k$-anonimato:** além da supressão física na escrita quando uma célula diária por papel tem `< 5` amostras (`task_duration_count = 0`, Secção 5), a vista no Admin exige $N \ge 5$ eventos válidos no período selecionado; se $N < 5$, apresenta «Amostra insuficiente ($N$ de 5)».

### Taxas de erro (`409`, `412`, `5xx`)

Por evento e organização no período; conservar todos os códigos HTTP:

| Taxa | Numerador / denominador (mínimo 1), ×100% |
| --- | --- |
| 409 | Eventos 409 / mutações do grupo de eventos |
| 412 | Eventos 412 / mutações versionadas |
| 5xx | Eventos ≥500 / todos os eventos |

Ligar visualmente a `/admin/errors` (`admin.platform_errors`) para diagnóstico sanitizado.

### Semáforo de adoção por cliente (últimos 7 dias)

Limiares propostos/configuráveis em `GabineteFlow.Admin.Api/appsettings.json`, via `IConfiguration`/`IOptions<AdoptionThresholdOptions>`. Sobreposição `Metrics__AdoptionThresholds__*` no `.env`, encaminhada ao Admin efémero por `compose.cliente.yaml`/`gf-clientes admin-abrir <cliente>`. Janela: últimos 7 dias UTC.

Definições:

1. **D7, dias ativos reais:** dias UTC com ≥1 evento de equipa (`Admin`/`Reception`/`Practitioner`) ou auditoria cujo `ActorId` esteja na allowlist `EstablishmentAccesses ∪ OrganizationLeaders ∪ StaffSeats` com `UserId != null`, sem filtro Active para preservar histórico. Excluir também `online-booking`, `online-booking-expiry`, `xd-auto-import`, `system`, prefixo `patient:` e ownerId do portal. Aplicar filtro igualmente a `ActiveDaysLast30`, `ActionsLast7Days`, `LastActivityAt` em `GetOrganizationActivityAsync` e totais Admin.
2. **Qapp, quota direcional:** `Mapp / max(Mapp + Vavulso, 1) ×100%`. Mapp: marcações confirmadas na app, Staff ou Online sem PendingApproval, Success de #10, #11, #17 e #7 accept. Vavulso: só CashMovements Income manuais com AppointmentId/SaleId nulos e CreatedAt UTC na janela; excluir Sales.
3. **SMS:** só outbox `MessageType="appointment.reminder"`, `Channel="sms"`. Nunca usar CreatedAt (planeamento anterior ao envio). Senv: Delivered=2/Accepted=4 com `COALESCE(AcceptedAt, DeliveredAt, NextAttemptAt)` em `[now-7d, now]`. Seleg: terminais Delivered=2/Failed=3/Accepted=4/Unknown=5 com `COALESCE(AcceptedAt, DeliveredAt, FailedAt, NextAttemptAt)` nessa janela, mais Pending=0/Processing=1 com NextAttemptAt em `[now-7d, now-15m]`. Excluir Cancelled=6, futuras e Pending recentes. `Tsms = Senv / max(Seleg,1) ×100%`.
4. **O7/resposta:** O7 = #6 Success/201. `Tresp = min(Nstaff / max(O7,1) ×100%, 100%)`; mostrar rácio bruto entre parênteses se >100% por pedidos da semana anterior. Nstaff: primeiras ações humanas Success, #11 + #12 initial + #16 cancel-online-pending. Excluir replacement, ações do cliente #7 e expirações.
5. **C7/cobrança:** `C7 = POS7 + CaixaConsultaPaga7`: #19 Success/201 e #18 Success/200 ou 201, canais cash-movement/pack. Excluir settle-free (ExpectedPrice=0), apenas nota informativa. `Tcob = Completed nos 7d com ExpectedPrice>0 e PaymentRecorded=true / max(total Completed nos 7d com ExpectedPrice>0,1) ×100%`.

| Indicador | Verde (2 pontos) | Amarelo (1) | Vermelho (0) |
| --- | --- | --- | --- |
| D7 | ≥5 | 3–4 | ≤2 |
| Qapp | ≥70% e Mapp≥10 | 40%≤Qapp<70% ou 3≤Mapp≤9 com Qapp≥40% | Qapp<40% ou Mapp≤2 |
| SMS | Senv≥5 (ou 100% se 1≤Seleg≤4), e Tsms≥90% | Senv≥1 com 70%≤Tsms<90%, ou Sandbox/Off | Senv=0 com consultas elegíveis em Live, ou Tsms<70% |
| O7/Tresp | O7≥3 e Tresp≥90% | 1≤O7≤2, ou O7=0 nos primeiros 14d com página publicada, ou 70%≤Tresp<90% | Página despublicada com licença, ou O7=0 após 14d, ou Tresp<70% |
| C7/Tcob | C7≥5 e Tcob≥70% | 1≤C7≤4 ou 30%≤Tcob<70% | C7=0 ou Tcob<30% |

N/A:

- D7 e Qapp sempre aplicáveis (Core); Mapp=Vavulso=0 → Qapp vermelho.
- SMS N/A sem Communications ou Seleg=0 em Live. Licenciado em Sandbox/Off: aplicável/amarelo.
- Online N/A só sem OnlineBooking; página despublicada com licença: vermelho.
- Cobrança Core aplicável, incluindo clínicas sem retalho via caixa/pack; N/A só se não houver Completed com ExpectedPrice>0 nem POS na janela (ex.: atos apenas gratuitos).

Pontuação `P = soma(pontos) / (2 × indicadores aplicáveis) ×100%`; 2–5 indicadores conforme licença/elegibilidade.

- Vermelho/visita prioritária: subscrição não operacional, D7≤2, ≥2 indicadores vermelhos ou P<50%.
- Verde/adoção saudável: D7≥5, zero vermelhos e P≥75%.
- Amarelo/acompanhamento: restantes.

### Reconciliação com `HealthStatus` e `AdoptionTier` em `/admin/metrics` (`AdminApplicationService.cs`)

Atualmente `GetPlatformMetricsAsync`/`Pages/Metrics/Index.cshtml` calculam `HealthStatus` (Active/Attention/AtRisk/Suspended, coluna Estado) e `AdoptionTier` (PowerUser/Regular/LowUsage/Dormant, coluna Nível) por AuditEntries, com ruído de atores não humanos.

Recomendação por confirmar: semáforo como veredito único (Verde/Amarelo/Vermelho, ou Suspensa quando `sub?.IsOperational(now) != true`), substituindo HealthStatus e fundindo AdoptionTier sem segundo rótulo concorrente. Conservar «Dias ativos (30)»/«Ações (7 dias)» apenas como contadores numéricos filtrados pela allowlist de equipa do indicador 1, incluindo totais de topo.

## 4. Privacidade, RGPD e base legal

- **Base legal proposta:** interesse legítimo do responsável/prestador (RGPD 6.º/1/f), para melhoria técnica, erros e acompanhamento de adoção. Só agregados sem dados pessoais; não aplicar artigo 9.º. Antes de produção, LIA escrita com três testes cumulativos: finalidade legítima (ergonomia, estabilidade, apoio no mês experimental); necessidade/proporcionalidade (logs insuficientes para tempos, sem identificadores e k≥5); equilíbrio/salvaguardas (aviso à equipa, proibição de uso disciplinar/laboral, máximo 90 dias).
- Público: só servidor, sem leitura/escrita no terminal; sem consentimento de cookies de analítica (Lei 41/2004, artigo 5.º/CNPD).
- Agregar por dia UTC, gabinete, evento e papel. Sem IDs individuais (artigo 20.º CT), mas papel/horário podem quase identificar numa clínica pequena: supressão física k=5 conforme Secção 5, descarte sub-k ao fechar dia. Tabela nasce anonimizada, independente de exportação/anonimização de pacientes.
- `Retention:ProductMetricsDays`: omissão 90; ≤0 usa 90, nunca infinito. `DataRetentionService` no host app purga por ExecuteDeleteAsync em lotes 5000 a cada `Retention:IntervalHours` (omissão 6h), mesmo com Admin efémero fechado.
- `Retention:Enabled=false` termina serviço ao arrancar e suspende purga indefinidamente: manter true em produção, encaminhar `Retention__*` também a app em `compose.cliente.yaml`. Alertar no Admin se false ou houver bucket anterior a hoje UTC−91 dias.
- Backups: dump da base cifrado age (`backup.sh`/`gf-clientes backup`), chave privada fora da VPS; após restauro, próximo ciclo purga entradas >90d.
- Acesso só Admin autenticado por túnel SSH, nunca `/api/*`.
- Dispensa de AIPD proposta (RGPD artigo 35.º/Deliberação CNPD 1/2018): depende cumulativamente de não avaliar pessoas/vigiar trabalhadores/tratar clínica em grande escala, ausência de IDs individuais e supressão física k=5. LIA aprovada e parecer jurídico breve antes de ativar; AIPD obrigatória se requisitos futuros acrescentarem IDs individuais ou retirarem k.

### Texto proposto para o Aviso de Privacidade público (`OnlineBookingSettings.PrivacyNotice`)

> **Telemetria operacional e melhoria do serviço:** O sistema recolhe exclusivamente contagens e tempos de resposta agregados por dia e estabelecimento (sem nome, contactos, NIF, identificadores de paciente ou utilizador, nem dados clínicos) para detetar falhas técnicas, medir o desempenho das funcionalidades e apoiar a adoção da plataforma. Não são utilizados cookies de analítica nem serviços de terceiros. Estes registos agregados são conservados por um prazo máximo de 90 dias.

### Texto proposto para o Aviso de Transparência Interno aos Colaboradores (artigos 20.º e 106.º do Código do Trabalho e artigo 13.º do RGPD)

A disponibilizar na aplicação operacional da clínica (em `Definições` / informação interna da equipa) e no modelo de comunicação interna da entidade empregadora antes da entrada em vigor:

> **Informação interna sobre telemetria de usabilidade e desempenho:** Para melhorar a rapidez e fiabilidade da aplicação, o sistema regista contadores diários agregados de utilização e tempos agregados de conclusão de ecrã (`X-Task-Duration-Ms`) nos fluxos de marcação, receção e caixa. Estas medições nunca são associadas à sua conta de utilizador (`UserId`), ficha de colaborador (`StaffMemberId`) ou profissional (`PractitionerId`), nunca são visíveis na aplicação da clínica e são suprimidas automaticamente na gravação sempre que existam menos de 5 medições diárias no mesmo perfil funcional ($k = 5$). Os dados agregados destinam-se exclusivamente à melhoria técnica do software e ao acompanhamento global da adoção durante o período experimental, sendo eliminados ao fim de 90 dias e estritamente vedada a sua utilização para controlo individual, avaliação de desempenho ou fins disciplinares.

### Texto proposto para adenda ao Acordo de Subcontratação (DPA, artigo 28.º do RGPD)

> **Cláusula X — Métricas agregadas de utilização e estabilidade:** O Subcontratante fica autorizado a recolher e processar, em tabelas próprias dentro da base de dados dedicada do Responsável pelo Tratamento, contadores diários e histogramas agregados de utilização de funcionalidades e códigos de erro HTTP. É expressamente vedada a inclusão de dados de identificação de titulares ou colaboradores, contactos, conteúdo clínico, texto livre ou valores financeiros nestes registos, aplicando-se supressão de pequenas contagens ($k = 5$) aos histogramas de duração de tarefa por perfil. O acesso é restrito à equipa técnica de suporte e administração através de canal cifrado de manutenção, aplicando-se retenção automática máxima de 90 (noventa) dias.

---

## 5. Armazenamento e desempenho

### Custo no caminho crítico (*hot path*)

- `[Proposta]` O pedido HTTP nunca executa `INSERT` nem `UPDATE` na base de dados para gravar métricas.
- Um serviço em memória (`TaskTelemetryCollector`, `Singleton`) mantém um `Channel<TaskMetricSample>` limitado (`BoundedChannelOptions(4096)` com `FullMode = BoundedChannelFullMode.DropWrite`).
- Em pico de carga ou saturação do canal, amostras em excesso são descartadas de imediato sem bloquear o pedido (*lossy-tolerant*) e um contador interno regista descartes apenas em log de diagnóstico a nível `Warning` (com limite de frequência).
- A medição preserva integralmente o orçamento de ligações PostgreSQL (~36 ligações por cliente em `compose.cliente.yaml`, `deploy/vps/README.md`).

### Tabela por instalação e job de agregação

`[Proposta]` Uma tabela por instalação, no esquema `public` (owned por `ApplicationDbContext` e mapeada sem migrations em `OperationalReadModels.cs` para leitura pelo `AdminDbContext`):

- **Tabela `product_metric_daily`:**
  - `id` (`uuid`, PK)
  - `organization_id` (`uuid`, `NOT NULL`)
  - `clinic_id` (`uuid`, `NULL`)
  - `bucket_date` (`date`, `NOT NULL`)
  - `event_name` (`varchar(64)`, `NOT NULL`)
  - `coarse_role` (`varchar(16)`, `NOT NULL`)
  - `module` (`varchar(32)`, `NOT NULL`)
  - `status_code` (`smallint`, `NOT NULL`)
  - `outcome` (`varchar(24)`, `NOT NULL`)
  - `channel_or_source` (`varchar(24)`, `NOT NULL`, default `''`)
  - `event_count` (`bigint`, `NOT NULL`)
  - `server_duration_sum_ms` (`bigint`, `NOT NULL`)
  - `server_duration_max_ms` (`int`, `NOT NULL`)
  - `server_buckets` (`int[10]`, `NOT NULL` — intervalos fixos em ms: `0..50`, `51..150`, `151..300`, `301..600`, `601..1200`, `1201..3000`, `3001..10000`, `10001..30000`, `30001..60000`, `>60000`)
  - `task_duration_count` (`bigint`, `NOT NULL`)
  - `task_duration_sum_ms` (`bigint`, `NOT NULL`)
  - `task_buckets` (`int[10]`, `NOT NULL` — intervalos fixos em ms orientados a interação humana: `0..2000`, `2001..5000`, `5001..10000`, `10001..20000`, `20001..30000`, `30001..45000`, `45001..60000`, `60001..120000`, `120001..300000`, `>300000`)
  - `updated_at_utc` (`timestamptz`, `NOT NULL`)

- **Job de agregação (`TaskTelemetryFlushWorker`, `BackgroundService` em `app`):**
  - Drena o canal para um dicionário agregado do dia UTC corrente em memória e persiste a cada **30 segundos** (e no encerramento controlado do processo) num único lote por `INSERT ... ON CONFLICT (...) DO UPDATE` (usando um auxiliar dedicado como em `API-TIPOS-E-CONSULTAS.md#primitivas-postgresql`).
  - **Supressão $k = 5$ na escrita/flush:** enquanto uma célula `(organization_id, clinic_id, bucket_date, event_name, coarse_role, status_code, outcome, channel_or_source)` acumular `< 5` amostras válidas (`outcome = "Success"`) de `task_duration_ms` no dia UTC, o worker persiste `event_count` e `server_*` normalmente, mas escreve `task_duration_count = 0`, `task_duration_sum_ms = 0` e `task_buckets = '{0,0,0,0,0,0,0,0,0,0}'`. Ao atingir `>= 5` amostras no mesmo dia UTC, passa a escrever o total e os *buckets* acumulados do dia. Na viragem de dia UTC (ou em `StopAsync`), descarta definitivamente da memória os histogramas de tarefa das células abaixo de $k = 5$.
  - Se o PostgreSQL falhar transitoriamente, descarta o lote antigo após exceder o teto de memória (nunca bloqueia pedidos nem retém filas crescentes).
  - `ProductMetricDaily` não herda `ClinicEntity`. `ProtectHistory()` só inspeciona ChangeTracker em SaveChanges; purga por `ExecuteDeleteAsync` contorna-o, como em links do portal, idempotência, submissões públicas e auditoria.
  - Após a migration que cria `product_metric_daily`, executar `deploy/vps/permissoes-runtime.sh` para atribuir `SELECT, INSERT, UPDATE, DELETE` a `gabineteflow_runtime` no esquema `public`.

### Índices obrigatórios

| Índice | Colunas | Finalidade |
| --- | --- | --- |
| `UX_product_metric_daily_key` | `(organization_id, COALESCE(clinic_id, '00000000-0000-0000-0000-000000000000'), bucket_date, event_name, coarse_role, status_code, outcome, channel_or_source)` | Chave natural do `UPSERT` idempotente do worker de agregação. |
| `IX_product_metric_daily_retention` | `(bucket_date)` | Purga rápida em lotes de 5000 pelo `DataRetentionService`. |
| `IX_product_metric_daily_org_date` | `(organization_id, bucket_date, event_name)` | Leitura direta no Admin para funis, percentis e semáforo. |

---

## 6. Faseamento e exclusões de âmbito

### Fase 1 (acompanhamento do mês experimental)

- Coletor assíncrono em memória (`TaskTelemetryCollector` + `TaskTelemetryFlushWorker`), tabela `product_metric_daily` e purga automática de 90 dias em `DataRetentionService`.
- Cabeçalho opcional `X-Task-Duration-Ms` no frontend para fluxos de marcação, check-in e cobrança.
- Instrumentação dos eventos do **funil público e resposta a pedidos** (`#1` a `#7`, `#11`, `#12`, `#16`), **tempos, marcações e erros da receção/caixa** (`#10`, `#13`, `#17`, `#18`, `#19`) e recolha de `409`/`412`/`5xx`.
- Atualização de `/admin/metrics` com funil público, tempos `p50`/`p90`, taxas de erro e **semáforo de adoção** com os 5 indicadores configuráveis.

### Fase 2 (cobertura integral e comparação entre gabinetes)

- Instrumentação dos restantes 11 eventos do catálogo (`#8`, `#9`, `#14`, `#15`, `#20`–`#26`).
- Filtro por gabinete (`clinic_id`) dentro da mesma organização em `/admin/metrics` e séries comparativas entre semanas em `/admin/analytics`.

### Explicitamente fora de âmbito

- *Click tracking*, gravação de ecrã (*session replay*), mapas de calor, cookies de analítica ou serviços externos.
- Consolidação centralizada fora das bases de dados das instalações ou envio automático para servidor externo (enquanto vigorar a arquitetura por instalação/SSH de `PLATAFORMA-MULTI-INSTANCIA.md`).
- Métricas por utilizador/profissional individual.
- Integração de entrega final SMS (DR Forwarder da uSendit; mantida como pendência própria em [COMUNICACOES.md](COMUNICACOES.md)).

---

## 7. Critérios de aceitação e testes obrigatórios

Cumprir [TESTES.md](TESTES.md), com dados sintéticos e provas:

- **Privacidade** (unitários, esquema, integração): sem PII, IDs de equipa/paciente/marcação ou URLs arbitrárias em ProductMetricDaily. Cabeçalho malformado/negativo/>600000 ignorado sem falhar HTTP; erros e Replayed não incrementam task_duration_count. PostgreSQL: 1–4 amostras válidas persistem count/sum/buckets zero; 5.ª no mesmo dia permite histograma; dia novo/StopAsync descarta sub-k.
- **Catálogo** (Application/Api.Integration): 26 eventos ligados a endpoints/workers reais, papéis por canal, importação de artigos só Admin, SigningSession→Patient sem claim; códigos abertos incluindo 410/413/423.
- **Desempenho/falhas:** DropWrite ou PostgreSQL indisponível no flush não atrasam endpoints públicos/agenda/caixa nem causam 500; sem aumentar máximo de ligações simultâneas por pedido.
- **Agregados** (Application/Admin): Replayed não infla funil/cobranças; company não contamina funil de gabinete. D7/ActiveDaysLast30 só equipa real, excluindo atores públicos/sistema/paciente/ownerId. Qapp inclui Online aprovado/lista de espera, exclui Sales do denominador. C7/Tcob excluem settle-free; Tresp exclui paciente/replacement; SMS usa despacho/vencimento, nunca CreatedAt. Percentis exatos, N<5 e todos os ramos Verde/Amarelo/Vermelho/N/A, veto D7≤2 e fusão HealthStatus/AdoptionTier.
- **Isolamento/autorização/retenção** (Api/Infrastructure.Integration/Admin): nenhum `/api/*` expõe métricas a anónimo/cliente/receção/profissional/líder (404/401/403); OrganizationId/ClinicId isolados; purga 90d em lotes no PostgreSQL 18, incluindo observar Enabled=false. VPS/stack local: permissões runtime exatas após migration.

## 8. Decisões em aberto

1. **Substituição vs. fusão visual em `/admin/metrics`:** confirmar se o Semáforo de adoção substitui ambas as colunas `Nível` (`AdoptionTier`) e `Estado` (`HealthStatus`) em `GabineteFlow.Admin.Api/Pages/Metrics/Index.cshtml`, ou se adota a fusão recomendada neste contrato (semáforo como veredito único no lugar de `HealthStatus` e `AdoptionTier`, mantendo `ActiveDaysLast30` filtrado apenas como contador numérico de dias ativos em 30 dias).
2. **Aprovação formal da LIA e dos avisos de transparência:** validação e assinatura da Ponderação de Interesse Legítimo escrita (LIA, artigo 6.º, n.º 1, alínea f) do RGPD) e aprovação do aviso interno aos colaboradores (artigos 20.º e 106.º do Código do Trabalho), da atualização de `OnlineBookingSettings.PrivacyNotice` e da cláusula de adenda ao DPA antes de ativar `X-Task-Duration-Ms` em produção.
3. **Destino das amostras `task_duration_*` suprimidas ($N < k = 5$) no fecho do dia UTC:** confirmar se os histogramas de células com menos de 5 amostras no dia UTC são descartados a zeros por omissão (recomendado para máxima minimização) ou agregados numa linha transversal `coarse_role = "Team"` do gabinete quando o total diário da equipa atinge $\ge 5$.
4. **Calibração empírica de `Metrics:AdoptionThresholds:*`:** rever os limiares por omissão (`GabineteFlow.Admin.Api/appsettings.json` / `.env` do Admin) após as primeiras 2 semanas do período experimental de 1 mês.
