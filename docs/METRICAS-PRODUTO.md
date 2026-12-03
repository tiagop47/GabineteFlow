# Métricas de produto por cliente

Contrato por implementar e aprovar (ver [estado do produto](ESTADO-PRODUTO.md#outras-pendências)). Todos os componentes técnicos novos neste documento são propostas (`[Proposta]`) desenhadas para reutilizar a infraestrutura existente sem alterar o comportamento funcional nem os contratos HTTP atuais.

## 1. Objetivo e exclusões

### Objetivo

- Dar ao proprietário da plataforma evidência objetiva sobre onde melhorar o produto: atrito no funil de marcação online, tempos reais de tarefa da receção/caixa e taxas de erro HTTP (`409`, `412`, `5xx`).
- Fornecer no painel Admin (`https://127.0.0.1:7241/admin/metrics`, acessível apenas por túnel SSH em loopback conforme a [plataforma multi-instância](PLATAFORMA-MULTI-INSTANCIA.md)) um **semáforo de adoção por cliente** (verde, amarelo, vermelho) para decidir a quem dar acompanhamento ou visitar presencialmente durante o período experimental de 1 mês.

### Exclusões (não-objetivos)

- **Sem monitorização de cliques nem gravação de sessões:** proibido registar cliques individuais (*click tracking*), posição de cursor, *scroll*, mapas de calor ou *session replay*.
- **Sem ferramentas externas nem cookies:** proibido enviar telemetria para serviços terceiros, incluir scripts/pixels externos ou criar cookies de analítica, `localStorage`, `sessionStorage` ou *fingerprinting*.
- **Sem avaliação individual de colaboradores:** nunca associar métricas a `UserId`, `StaffMemberId` ou `PractitionerId`, nem expor métricas de produtividade na aplicação operacional da clínica.
- **Sem dados pessoais ou clínicos:** proibido persistir `PatientId`, `PortalRequestOwnerId`, `AppointmentId`, `SaleId`, `CashMovementId`, nomes, contactos, NIF, datas de nascimento, notas, texto livre, montantes financeiros ou URLs com dados.
- **Páginas públicas anónimas:** `/g/:slug`, `/marcar/:slug` e `/lojas` registam apenas contagens agregadas de funil no servidor, sem identificadores de visitante nem correlação entre sessões.

---

## 2. Catálogo de eventos

### Esquema comum e regras de recolha

Os eventos de tarefa são registados no servidor em pontos de conclusão de operações de negócio (preferidos face ao frontend). Todos partilham o mesmo envelope em memória antes da agregação diária:

| Campo | Tipo | Regra |
| --- | --- | --- |
| `organization_id` | `Guid` | Obrigatório; empresa da instalação (`InstallationCompany`). |
| `clinic_id` | `Guid?` | Gabinete resolvido pela sessão (`X-Establishment-Id`) ou pelo `{slug}`; `null` em leituras transversais (`/api/public/home`, `/api/public/stores`) ou jobs globais da empresa. |
| `bucket_date` | `DateOnly` | Data UTC da agregação (`DateOnly.FromDateTime(utcNow)`). Ver nota abaixo sobre fuso horário local dos gabinetes. |
| `event_name` | `string` | Identificador fechado do catálogo (máx. 64 caracteres ASCII). |
| `coarse_role` | `string` | Apenas `"Anonymous" \| "Patient" \| "Reception" \| "Practitioner" \| "Admin" \| "System"`. No modo de assinatura em tablet (`SigningSession.Scheme = "SigningSession"`), o coletor fixa diretamente `"Patient"` sem procurar claim de papel, pois `SigningSession.Principal` (`SigningSession.cs:38-48`) transporta apenas `ClaimTypes.NameIdentifier`, `"signing_clinic"` e `"signing_session"`. Na Área de cliente (`PatientPortalSession.Scheme`), corresponde a `IPatientPortalIdentity.Role` (`"Patient"`). |
| `module` | `string` | Código fechado de `ModuleCatalog`: `"Core" \| "OnlineBooking" \| "Communications" \| "SmartScheduling" \| "XdSync" \| "Reports"`. |
| `status_code` | `smallint` | Código HTTP **aberto** (`100..599`) efetivo ou equivalente técnico em workers (`200`/`500`). Proibido descartar ou forçar códigos fora de uma lista fechada; inclui explicitamente `410` (`SigningRequestExpired`), `413` (limite de corpo) e `423` (`SigningModeActive`), além de `200..204`, `400`, `401`, `403`, `404`, `409`, `412`, `428`, `429`, `500`, `503`. |
| `outcome` | `string` | `"Success" \| "Replayed" \| "Conflict" \| "StaleVersion" \| "ValidationFailed" \| "RateLimited" \| "ServerError" \| "Skipped"`, derivado de forma determinística pelo mapeamento abaixo. |
| `channel_or_source` | `string?` | Subcategoria técnica fechada (enumeração por evento, máx. 24 caracteres; ex.: `"sms-reminder"`, `"pack"`, `"clinic"`, `"initial"`). |
| `server_duration_ms` | `int` | Tempo de execução no servidor (`>= 0`, truncado a `600000`). |
| `task_duration_ms` | `int?` | `[Proposta]` Estimativa de interação na UI em ms enviada pelo cliente via cabeçalho opcional `X-Task-Duration-Ms` (**declarada pelo cliente e não confiável** / *untrusted*), aceite apenas nos fluxos da receção/caixa no intervalo `0..600000` **e exclusivamente quando `outcome = "Success"`**. Em qualquer resposta de erro (`status_code >= 400`), repetição (`outcome = "Replayed"`), valor inválido ou fora do intervalo, é descartada sem falhar o pedido. Na persistência, está sujeita à supressão $k$-anonimato ($k = 5$, Secção 5). |

**Nota sobre dias UTC vs. dias locais do gabinete:** `bucket_date` utiliza sempre o dia UTC (alinhado com `AdminRepository.GetOrganizationActivityAsync`, `AdminRepository.cs:718-750`), ao passo que a gestão de caixa (`CashOpening`, `CashMovement.CashDate` em `CashMovement.cs:23`, `BlindClose`) usa a data local do gabinete (`Clinic.TimeZone` em `Clinic.cs:16` / `OperationalClinic.TimeZone` em `AdminDbContext.cs:11`, por omissão `Europe/Lisbon`). Operações realizadas entre as `23:00` e as `23:59` locais durante o horário de verão (`WEST`, UTC+1) transitam para o `bucket_date` UTC seguinte; em janelas deslizantes de 7 dias, o desvio máximo de fronteira é de 1 hora e aceitável para leitura direcional, desde que cada indicador compare sempre timestamps UTC consistentes no numerador e no denominador (ex.: `CashMovement.CreatedAt` em vez de `CashDate`).

**Mapeamento determinístico de `status_code` aberto para `outcome`:**

- `200..299` (`200`, `201`, `202`, `204`): `"Replayed"` quando o cabeçalho de resposta `Idempotency-Replayed` for `"true"` (`AppointmentsController.cs:56`, `SalesController.cs:22`, `CashRegisterController.cs:24`); caso contrário `"Success"`.
- `409` (`ConflictException`, `AdminConflictException`, `SubscriptionLimitExceededException`, `PersistenceFailure.Concurrency | Constraint` em `ExcecoesMiddleware.cs:42-43`): `"Conflict"`.
- `412` (`StaleVersionException` em `ExcecoesMiddleware.cs:44`): `"StaleVersion"`.
- `429` (limitadores `public-booking`, `public-booking-request`, `patient-portal-link`, `patient-portal-redeem`, `patient-portal-pre-intake`, `smart-scheduling` em `DependencyInjection.cs:250-258`): `"RateLimited"`.
- Restantes `400..499`: `"ValidationFailed"` mantendo o `status_code` exato em `product_metric_daily` — cobre explicitamente `400` (`DomainException`, `BadHttpRequestException`, `AntiforgeryValidationException`), `401` (`SigningSession.cs:28`, `DocumentSigningService.cs:1012` `SigningSessionInvalid`), `403` (`UnauthorizedAccessException`, `SmartSchedulingAccessException`), `404` (`NotFoundException`, `AdminNotFoundException`), `410` (`DocumentSigningService.cs:1014` `SigningRequestExpired` via `SigningSessionException`), `413` (`RequestBodyLimitMiddleware.cs:21` e corte chunked em `ExcecoesMiddleware.cs:36`), `423` (`SigningModeLockMiddleware.cs:38-40` `SigningModeActive`) e `428` (`OnlineBookingController.cs:93,112`).
- `500..599` (`500` em `ExcecoesMiddleware.cs:51`; `503` para `PersistenceFailure.Transient`, `XdUnavailableException`, `XdNotConfiguredException` em `ExcecoesMiddleware.cs:41,50`): `"ServerError"`.
- Workers sem trabalho elegível: `status_code = 200`, `outcome = "Skipped"`.

**API única de emissão contra deriva de instrumentação:** `[Proposta]` é proibido emitir eventos por literais ad-hoc dispersos nos controllers ou serviços. Toda a emissão passa por uma interface única (`ITaskTelemetryCollector`) vinculada ao catálogo fechado e fortemente tipado `ProductMetricEventCatalog` (contendo os 26 descritores imutáveis: `EventName`, `Module`, `AllowedCoarseRoles`, `AllowedChannels` e flag de elegibilidade para `X-Task-Duration-Ms`), acionado por filtro/atributo declarativo nos endpoints HTTP (`[TrackProductMetric(...)]`) e por chamadas tipadas em `OutboxProcessor` e `XdCustomerImportService`, verificados por testes de contrato automatizados (Secção 7).

**Campos proibidos globalmente:** `UserId`, `StaffMemberId`, `PractitionerId`, `PatientId`, `PortalRequestOwnerId`, `AppointmentId`, `SaleId`, `CashMovementId`, `TraceId` persistido, nomes, emails, telemóveis, NIF, `slug` em texto não resolvido, parâmetros `query`/`search`, mensagens de exceção sem sanitização e montantes.

**Reutilização de logs estruturados existentes:** a recolha reaproveita os pontos já instrumentados em `ExcecoesMiddleware` (`Request {StatusCode} type={ErrorType}`), `RequestErrorDiagnostics` (`admin.platform_errors` sanitizado por `PlatformErrorSanitizer`), `AppointmentNotificationInterceptor`, `OutboxProcessor`, `ReminderRecovery` e `XdReadAdapter` (`durationMs`). A ponte para métricas lê apenas o padrão da rota (`RouteEndpoint.RoutePattern.RawText`), código de estado, cadeia de tipo sem mensagem, papel grosso, âmbito e duração — descartando `TraceId`, IDs de entidade e `ConnectionId` antes de enfileirar.

### Eventos do catálogo (26 eventos)

#### A. Funil público e Área de cliente (`OnlineBooking`)

| # | Evento | Ponto de disparo (endpoint/serviço real) | Campos permitidos específicos | Campos proibidos específicos |
| --- | --- | --- | --- | --- |
| 1 | `public.home.viewed` | `GET /api/public/booking/{slug}/home` e `GET /api/public/home` (`PublicBookingController.Home` `PublicBookingController.cs:30-35` / `CompanyHome` `PublicBookingController.cs:37-42` → `PublicBookingApplicationService.GetHomeAsync` / `GetCompanyHomeAsync`) | `coarse_role="Anonymous"`, `module="OnlineBooking"`, `channel_or_source="clinic" \| "company"` (`"clinic"` com `clinic_id` preenchido entra no funil de marcação; `"company"` com `clinic_id=null` vai para contador institucional separado) | `slug` em texto, IP, User-Agent, cookies, referrers |
| 2 | `public.booking_page.loaded` | `GET /api/public/booking/{slug}` (`PublicBookingController.Page` → `PublicBookingApplicationService.GetPageAsync`) | `coarse_role="Anonymous" \| "Patient"`, `module="OnlineBooking"` | `slug`, parâmetros `?servico=`/`?profissional=`/`?retomar=` |
| 3 | `public.slots.queried` | `GET /api/public/booking/{slug}/slots` (`PublicBookingController.Slots` → `PublicBookingApplicationService.GetSlotsAsync`) | `coarse_role="Anonymous" \| "Patient"`, `module="OnlineBooking"` | `serviceId`, `practitionerId`, `date` |
| 4 | `public.portal_link.requested` | `POST /api/patient-portal/session/{slug}/link` (`PatientPortalSessionController.RequestLink` → `IPatientPortalIdentity.IssueLinkAsync` / `IPatientPortalLinkDelivery.SendAsync`) | `coarse_role="Anonymous"`, `module="OnlineBooking"` | `email`, `bookingResume`, token de acesso, hash HMAC |
| 5 | `public.portal_link.redeemed` | `POST /api/patient-portal/session/{slug}/redeem` (`PatientPortalSessionController.Redeem` → `IPatientPortalIdentity.RedeemLinkAsync`) | `coarse_role="Anonymous" \| "Patient"`, `module="OnlineBooking"` | `token`, `UserId`, `email` |
| 6 | `public.booking_request.submitted` | `POST /api/patient-portal/session/{slug}/requests` e alias `POST /api/public/booking/{slug}/requests` (`PatientPortalSessionController.SubmitRequest` → `PublicBookingApplicationService.RequestAsync`) | `coarse_role="Patient"`, `module="OnlineBooking"`, `outcome` distingue `"Success"` (`201`) de `"Replayed"` (`Idempotency-Key` repetida) | `PortalRequestOwnerId`, nome/telemóvel, `Idempotency-Key`, `AppointmentId` |
| 7 | `public.proposal.responded` | `POST /api/patient-portal/session/{slug}/requests/{id}/proposal/accept` e `/decline` (`PatientPortalSessionController.AcceptProposal` / `DeclineProposal` → `PublicBookingApplicationService.AcceptProposalAsync` / `DeclineProposalAsync`) | `coarse_role="Patient"`, `module="OnlineBooking"`, `channel_or_source="accept" \| "decline"` | `id` da marcação, `PortalRequestOwnerId`, horário proposto |
| 8 | `public.pre_intake.submitted` | `PUT /api/patient-portal/session/{slug}/requests/{appointmentId}/pre-intake` (`PatientPortalSessionController.SavePreIntake` → `PublicBookingApplicationService.SavePortalPreIntakeAsync`) | `coarse_role="Patient"`, `module="OnlineBooking"` | Conteúdo clínico da pré-ficha, `appointmentId`, consentimento textual |

#### B. Receção, agenda e marcações (`Core`, `OnlineBooking`, `SmartScheduling`)

| # | Evento | Ponto de disparo (endpoint/serviço real) | Campos permitidos específicos | Campos proibidos específicos |
| --- | --- | --- | --- | --- |
| 9 | `reception.availability.queried` | `GET /api/availability/slots` (`SlotsController.Search` → `ISlotApplicationService.SearchAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"` | `practitionerId`, `serviceId`, datas consultadas |
| 10 | `reception.appointment.scheduled` | `POST /api/appointments` (`AppointmentsController.Schedule` → `ClinicApplication.ScheduleAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"`, `task_duration_ms`, `outcome` (`"Replayed"` quando `Idempotency-Replayed=true`) | `PatientId`, `PractitionerId`, `StaffMemberId`, notas, preço, `Idempotency-Key` |
| 11 | `reception.online_request.approved` | `POST /api/online-booking/requests/{id}/approve` (`OnlineBookingController.Approve` → `OnlineBookingService.ApproveAsync`) | `coarse_role="Admin" \| "Reception"`, `module="OnlineBooking"`, `task_duration_ms`, `channel_or_source="new-patient" \| "existing-patient"` | `id` do pedido, `ExistingPatientId`, `If-Match` |
| 12 | `reception.online_request.proposed` | `POST /api/online-booking/requests/{id}/propose` (`OnlineBookingController.Propose` → `OnlineBookingService.ProposeAsync`) | `coarse_role="Admin" \| "Reception"`, `module="OnlineBooking"`, `channel_or_source="initial" \| "replacement"` (distingue a primeira contraproposta da substituição `Appointment.ProposalReplaced` em `OnlineBookingRepository.cs:1121-1127`), `task_duration_ms` | `id`, horário proposto |
| 13 | `reception.appointment.checked_in` | `POST /api/appointments/{id}/arrival` e `POST /api/appointments/{id}/attendance` (`state = "Arrived" \| "InService"`, `AppointmentsController.Arrival` / `Attendance` → `ClinicApplication.RecordAttendanceAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"`, `channel_or_source="arrival" \| "arrived" \| "in-service"`, `task_duration_ms` | `id` da marcação, `StaffMemberId`, `PatientId` |
| 14 | `reception.appointment.rescheduled` | `POST /api/appointments/{id}/reschedule` (`AppointmentsController.Reschedule` → `ClinicApplication.RescheduleAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"` | `id`, datas antiga/nova, `PractitionerId` |
| 15 | `reception.appointment.completed` | `POST /api/appointments/{id}/complete` (`AppointmentsController.Complete` → `ClinicApplication.TransitionAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"` | `id`, duração clínica real, notas |
| 16 | `reception.appointment.cancelled_or_noshow` | `POST /api/appointments/{id}/cancel` e `/no-show` (`AppointmentsController.Cancel` / `NoShow` → `ClinicApplication.TransitionAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"`, `channel_or_source="cancel" \| "cancel-online-pending" \| "no-show"` (`"cancel-online-pending"` distingue a recusa manual pela receção de pedido online ainda `PendingApproval=true`, conforme `OnlineBookingController.cs:13` e `Appointment.cs:289-307`) | `id`, motivo livre, `PatientId` |
| 17 | `reception.waitlist.approved` | `POST /api/smart-scheduling/waitlist/{id}/approve` (`SmartSchedulingController.Approve` → `ISmartSchedulingService.ApproveAsync`) | `coarse_role="Admin" \| "Reception"`, `module="SmartScheduling"`, `task_duration_ms` | `id` da lista de espera, `PatientId` |

#### C. Caixa, cobrança e POS (`Core`, `Reports`)

| # | Evento | Ponto de disparo (endpoint/serviço real) | Campos permitidos específicos | Campos proibidos específicos |
| --- | --- | --- | --- | --- |
| 18 | `cash.appointment.charged` | `POST /api/cash-register/movements` (`Income` com `AppointmentId`, `CashRegisterController.AddMovement` → `CashRegisterApplicationService.AddCashMovementAsync`), `POST /api/appointments/{id}/settle-pack` (`AppointmentsController.SettlePack` → `SessionPacksApplicationService.SettleAppointmentWithPackAsync`) e `POST /api/appointments/{id}/settle-free` (`AppointmentsController.SettleFree` → `ClinicApplication.SettleFreeAppointmentAsync`) | `coarse_role="Admin" \| "Reception"`, `module="Core"`, `channel_or_source="cash-movement" \| "pack" \| "free"`, `task_duration_ms` | Montante, método discriminado com valor, `AppointmentId`, `PatientId`, `PackId`, `Description` |
| 19 | `pos.sale.completed` | `POST /api/sales` (`SalesController.Create` → `SalesService.SellAsync`) | `coarse_role="Admin" \| "Reception"`, `module="Core"`, `task_duration_ms`, `outcome` (`"Replayed"` se repetido) | Artigos vendidos, quantidades, preços, total, `PatientId` |
| 20 | `pos.sale.voided` | `POST /api/sales/{id}/void` (`SalesController.Void` → `SalesService.VoidAsync`) | `coarse_role="Admin"`, `module="Core"` | `id` da venda, motivo de anulação, valor reembolsado |
| 21 | `cash.day.opened` | `POST /api/cash-register/opening` (`CashOpeningController.Open` → `CashOpeningService.OpenAsync`) | `coarse_role="Admin" \| "Reception"`, `module="Core"` | Valor de fundo de maneio, diferença face ao último fecho |
| 22 | `cash.day.blind_closed` | `POST /api/reports/blind-close` (`ReportsController.BlindClose` → `ClinicApplication.PerformBlindCashCloseAsync`) | `coarse_role="Admin" \| "Reception"`, `module="Reports"` | Valores contados, totais esperados, diferenças XD |

#### D. Pacientes, tablet de assinatura e integrações (`Core`, `Communications`, `XdSync`)

| # | Evento | Ponto de disparo (endpoint/serviço real) | Campos permitidos específicos | Campos proibidos específicos |
| --- | --- | --- | --- | --- |
| 23 | `reception.patient.created` | `POST /api/patients` (`PatientsController.Create` → `ClinicApplication.CreatePatientAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"` | Nome, telefone, email, NIF, data de nascimento, `PatientId` |
| 24 | `signing.document.completed` | `POST /api/signing/session/sign` (`SigningSessionController.Sign` → `IDocumentSigningService.SignAsync`) | `coarse_role="Patient"` (fixado pelo coletor a partir do esquema `SigningSession.Scheme`, pois `SigningSession.Principal` não possui claim de papel — `SigningSession.cs:12,38-48`), `module="Core"` (assinatura no tablet integra o módulo `Core`) | Nome do signatário, traços, hash do documento, opções de consentimento individuais |
| 25 | `comms.outbox.dispatched` | `OutboxProcessor` (`GabineteFlow.Communications` — transição para `Accepted`, `Delivered`, `Failed` ou `Unknown`) | `coarse_role="System"`, `module="Communications"`, `channel_or_source="sms-reminder" \| "sms-birthday" \| "sms-other" \| "email"` | Destinatário, conteúdo, nome do paciente, `ExternalMessageId`, erro bruto do fornecedor |
| 26 | `xd.sync.executed` | `POST /api/integrations/xd/sync` (`XdController.Sync`, `XdController.cs:30-32`), `POST /api/patients/import-from-xd` (`PatientsController.Import`, `PatientsController.cs:75-80`), `POST /api/articles/import-xd` (`ArticleXdImportController.Import`, `ArticleXdImportController.cs:11-13`) e `XdCustomerImportService.RunOnceAsync` (`XdCustomerImportService.cs:29`, com leitura via `XdReadAdapter`) | `module="XdSync"`, `channel_or_source` e `coarse_role` acoplados: `"manual-sync"` e `"patient-import"` admitem `"Admin" \| "Reception"`; `"articles-import"` admite apenas `"Admin"` (`[Authorize(Policy="Admin")]`); `"auto-import"` admite apenas `"System"` | `CustomerKey`, `ConnectionId`, nomes/NIFs importados, SQL ou mensagens MySQL |

---

## 3. Agregados e vistas no Admin

`[Proposta]` A vista reside exclusivamente em `/admin/metrics` (`GabineteFlow.Admin.Api/Pages/Metrics/Index.cshtml`), alargando `AdminApplicationService.GetPlatformMetricsAsync`, `AdminRepository` e `OperationalReadModels.cs` (que hoje leem apenas colunas base de `AppointmentActivity`, `PatientActivity`, `CashActivity`, `MessageActivity` e `AuditActivity`, passando a ler também `ProductMetricDaily`, `AuditActivity.ActorId` e os campos de estado, preço e origem necessários ao semáforo). As janelas selecionáveis são **7 dias** (omissão para acompanhamento do mês experimental), **30 dias** e **90 dias**.

### Funis direcionais de volume por etapa (sem coorte de sessão)

Todas as contagens de funil excluem pedidos repetidos por idempotência (`outcome = "Replayed"`), falhas de validação (`400`) e erros (`>= 409`).

1. **Funil de marcação pública (`OnlineBooking`, contagens anónimas sem coorte):**
   - Etapas: `public.home.viewed` (`channel_or_source="clinic"` apenas) → `public.booking_page.loaded` → `public.slots.queried` → `public.portal_link.requested` → `public.portal_link.redeemed` → `public.booking_request.submitted` (`201`) → `reception.online_request.approved` (`200`).
   - As visualizações de `public.home.viewed` com `channel_or_source="company"` (`GET /api/public/home`, `clinic_id = null`, `PublicBookingController.cs:37-42`) são apresentadas num contador institucional separado, para não misturar visitas transversais à empresa com a etapa por gabinete antes de `public.booking_page.loaded`.
   - **Rácio direcional de volume entre etapas** (não é taxa de conversão de coorte): $R_i = \frac{N_i}{\max(N_{i-1},\ 1)} \times 100\%$; rácio página-para-aprovação: $\frac{N_{\text{approved}}}{\max(N_{\text{booking\_page.loaded}},\ 1)} \times 100\%$.
   - **Aviso metodológico obrigatório ($R_i$ pode exceder $100\%$):** por ausência deliberada de cookies/identificadores de visitante ou sessão, cada etapa contabiliza operações HTTP válidas e não utilizadores únicos. Um visitante dispara `public.slots.queried` (`PublicBookingController.cs:96-106`) múltiplas vezes ao explorar datas/serviços; quem entra diretamente em `/marcar/:slug` salta `public.home.viewed`; e clientes recorrentes com cookie `PatientPortalSession` válido (`PatientPortalSessionController.cs:143-178`) submetem `public.booking_request.submitted` sem passar por `portal_link.requested` nem `portal_link.redeemed`. Ler exclusivamente como indicador direcional de tendência e atrito relativo entre versões.
   - Indicador auxiliar (Fase 2, Lote 4): rácio direcional de contrapropostas aceites (`public.proposal.responded` com `channel_or_source="accept"` sobre `reception.online_request.proposed` com `channel_or_source="initial"`).
2. **Funil operacional da receção (`Core`, contagens direcionais de volume):**
   - Na Fase 1: (`reception.appointment.scheduled` + `reception.online_request.approved` + `reception.waitlist.approved`) → `reception.appointment.checked_in` → `cash.appointment.charged` (`channel_or_source="cash-movement" | "pack"`). Na Fase 2 acrescenta-se a etapa intermédia `reception.appointment.completed` antes da cobrança.

### Tempos medianos (`p50`) e `p90`

Calculados por interpolação linear dentro dos *buckets* fixos do histograma persistido em `product_metric_daily` (sem armazenar tempos individuais). Apresentados separadamente para **`task_duration_ms`** (estimativa declarada pelo cliente via `X-Task-Duration-Ms` e **não confiável**, aceite apenas com `outcome = "Success"`, mitigada contra valores extremos pelo uso de percentis sobre *buckets* limitados e pela supressão $k = 5$ na escrita) e **`server_duration_ms`** (latência do servidor):

| Tarefa crítica da receção | Eventos agregados (`outcome = "Success"`) |
| --- | --- |
| **Tempo para marcar** | `reception.appointment.scheduled` + `reception.online_request.approved` + `reception.waitlist.approved` |
| **Tempo para check-in** | `reception.appointment.checked_in` |
| **Tempo para cobrar** | `cash.appointment.charged` + `pos.sale.completed` |

**Regra de amostra mínima e supressão $k$-anonimato:** além da supressão física na escrita quando uma célula diária por papel tem `< 5` amostras (`task_duration_count = 0`, Secção 5), a vista no Admin exige $N \ge 5$ eventos válidos no período selecionado; se $N < 5$, apresenta «Amostra insuficiente ($N$ de 5)».

### Taxas de erro (`409`, `412`, `5xx`)

Calculadas por evento e no agregado da organização no período selecionado (mantendo todos os códigos HTTP emitidos no `smallint` aberto de `status_code`, incluindo `410`, `413` e `423`):

- **Taxa `409` (conflito de agenda/caixa/idempotência):**
  $$\text{Taxa}_{409} = \frac{\sum \text{eventos com } status\_code = 409}{\max(\sum \text{mutações do grupo de eventos},\ 1)} \times 100\%$$
- **Taxa `412` (concorrência otimista / `If-Match` obsoleto):**
  $$\text{Taxa}_{412} = \frac{\sum \text{eventos com } status\_code = 412}{\max(\sum \text{mutações versionadas},\ 1)} \times 100\%$$
- **Taxa `5xx` (falhas de servidor / BD / integrações):**
  $$\text{Taxa}_{5xx} = \frac{\sum \text{eventos com } status\_code \ge 500}{\max(\sum \text{total de eventos registados},\ 1)} \times 100\%$$
  Cruza visualmente por ligação direta com `/admin/errors` (`admin.platform_errors`) para inspeção técnica sanitizada.

### Semáforo de adoção por cliente (últimos 7 dias)

`[Proposta · limiares ajustáveis]` Todos os limiares abaixo são propostos por omissão em `GabineteFlow.Admin.Api/appsettings.json`, lidos via `IConfiguration` (`IOptions<AdoptionThresholdOptions>` no host `GabineteFlow.Admin.Api`) e sobreponíveis sem alteração de código nem de base de dados por variáveis de ambiente `Metrics__AdoptionThresholds__*` no `.env` da instalação (encaminhadas no arranque do contentor Admin efémero via `compose.cliente.yaml` / `gf-clientes admin-abrir <cliente>`).

| Indicador (janela deslizante de 7 dias UTC) | Fórmula exata e fonte real | Verde (`2 pts`) | Amarelo (`1 pt`) | Vermelho (`0 pts`) |
| --- | --- | --- | --- | --- |
| **1. Dias ativos reais da equipa nos últimos 7 ($D_7$)** | Dias UTC distintos nos últimos 7 dias com $\ge 1$ evento em `product_metric_daily` de papel de equipa (`coarse_role IN ("Admin", "Reception", "Practitioner")`) **ou** $\ge 1$ registo em `AuditEntries` (`AuditActivity` alargado com `ActorId` em `OperationalReadModels.cs:75-81`) cujo `ActorId` **pertença à *allowlist* de utilizadores da equipa da organização** (`EstablishmentAccesses` $\cup$ `OrganizationLeaders` $\cup$ `StaffSeats` com `UserId != null`, projeção de `OrganizationSeats.cs:8-19` sem filtro `Active` para preservar histórico da semana) **e**, como defesa em profundidade, não corresponda aos atores não humanos/pacientes (`"online-booking"` de `OnlineBookingService.Actor` em `OnlineBookingRepository.cs:684-692`, `"online-booking-expiry"` em `OnlineBookingRepository.cs:165-173`, `"xd-auto-import"` de `XdCustomerImportService.Actor` em `XdCustomerImportService.cs:26`/`ClinicRepository.cs:669`, `"system"` em `DocumentSigningService.cs:34`, prefixo `"patient:"` em `DocumentSigningService.cs:774-775` e `ownerId` da Área de cliente em `OnlineBookingRepository.cs:1311,1466,1900,1981`). O mesmo filtro aplica-se a `ActiveDaysLast30`, `ActionsLast7Days` e `LastActivityAt` em `AdminRepository.GetOrganizationActivityAsync` (`AdminRepository.cs:740-750`). | $D_7 \ge 5$ | $3 \le D_7 \le 4$ | $D_7 \le 2$ |
| **2. Quota de marcações geridas na app ($Q_{\text{app}}$, rácio direcional)** | $Q_{\text{app}} = \frac{M_{\text{app},7}}{\max(M_{\text{app},7} + V_{\text{avulso},7},\ 1)} \times 100\%$ (**rácio direcional** entre consultas confirmadas na app e recebimentos manuais avulsos sem marcação). $M_{\text{app},7}$: todas as marcações confirmadas na plataforma nos 7 dias UTC independentemente da origem (`Origin = "Staff"` ou `"Online"` com `PendingApproval = false`, `Appointment.cs:82-83,98,105-114`): eventos `outcome = "Success"` de `reception.appointment.scheduled` (`#10`), `reception.online_request.approved` (`#11`), `reception.waitlist.approved` (`#17`, `SmartSchedulingController.cs:51-56`) e `public.proposal.responded` com `channel_or_source="accept"` (`#7`, `OnlineBookingRepository.cs:1302`). $V_{\text{avulso},7}$: **exclusivamente** `CashMovements` manuais sem marcação nem venda POS (`Type = CashMovementType.Income`, `AppointmentId = NULL`, `SaleId = NULL`, `CashMovement.cs:15-18`, filtrados por `CreatedAt` UTC); exclui `Sales` (`SalesController.cs:14-24`). | $Q_{\text{app}} \ge 70\%$ **e** $M_{\text{app},7} \ge 10$ | $40\% \le Q_{\text{app}} < 70\%$ **ou** $3 \le M_{\text{app},7} \le 9$ (com $Q_{\text{app}} \ge 40\%$) | $Q_{\text{app}} < 40\%$ **ou** $M_{\text{app},7} \le 2$ |
| **3. Lembretes SMS enviados ($S_{\text{lemb}}$)** | Em `communications.outbox_messages`, `MessageType = "appointment.reminder"` (`AppointmentNotificationPlanner.Reminder`, `AppointmentNotifications.cs:128-135`) e `Channel = "sms"`: **não usar `CreatedAt`** (planeamento ocorre na criação da marcação, semanas antes do envio). Janela `[now - 7d, now]` UTC pelos estados exatos de `OutboxMessageStatus` (`OutboxMessage.cs:7-27`): $S_{\text{env},7}$ com `Status IN (Delivered=2, Accepted=4)` e `COALESCE(AcceptedAt, DeliveredAt, NextAttemptAt)` na janela; $S_{\text{eleg},7}$ com estados terminais `Status IN (Delivered=2, Failed=3, Accepted=4, Unknown=5)` com `COALESCE(AcceptedAt, DeliveredAt, FailedAt, NextAttemptAt)` na janela **mais** mensagens vencidas e retidas `Status IN (Pending=0, Processing=1)` com `NextAttemptAt IN [now - 7d, now - 15m]`. Exclui `Cancelled` (`6`) e mensagens futuras/`Pending` recentes (`NextAttemptAt > now - 15m`). $T_{\text{sms}} = \frac{S_{\text{env},7}}{\max(S_{\text{eleg},7},\ 1)} \times 100\%$. | $S_{\text{env},7} \ge 5$ (ou $100\%$ se $1 \le S_{\text{eleg},7} \le 4$) **e** $T_{\text{sms}} \ge 90\%$ | $S_{\text{env},7} \ge 1$ com $70\% \le T_{\text{sms}} < 90\%$, **ou** conta uSendit em `Sandbox`/`Off` | $S_{\text{env},7} = 0$ havendo consultas elegíveis em `Live` **ou** $T_{\text{sms}} < 70\%$ |
| **4. Marcações online recebidas ($O_7$) e resposta da receção ($T_{\text{resp}}$)** | $O_7$: pedidos `public.booking_request.submitted` (`201`, `outcome="Success"`) nos últimos 7 dias UTC. $T_{\text{resp}} = \min\!\left(\frac{N_{\text{staff\_resp},7}}{\max(O_7,\ 1)} \times 100\%,\ 100\%\right)$ (**índice direcional de resposta da receção**, limitado a $100\%$ no semáforo e com rácio bruto entre parênteses no Admin se exceder $100\%$ por resolução de pedidos da semana anterior). $N_{\text{staff\_resp},7}$ conta apenas primeiras ações humanas da equipa (`outcome="Success"`): `reception.online_request.approved` (`#11`) + `reception.online_request.proposed` com `channel_or_source="initial"` (`#12`, excluindo `"replacement"` de `OnlineBookingController.Propose`, `OnlineBookingController.cs:83-100` / `OnlineBookingRepository.cs:1121-1127`) + `reception.appointment.cancelled_or_noshow` com `channel_or_source="cancel-online-pending"` (`#16`, recusa manual pela receção em `OnlineBookingController.cs:13` / `Appointment.cs:289-307`). Exclui ações do paciente (`#7`) e expirações (`"online-booking-expiry"`). | $O_7 \ge 3$ **e** $T_{\text{resp}} \ge 90\%$ | $1 \le O_7 \le 2$, **ou** $O_7 = 0$ nos primeiros 14 dias com página publicada, **ou** $70\% \le T_{\text{resp}} < 90\%$ | Página despublicada com licença ativa, **ou** $O_7 = 0$ após 14 dias, **ou** $T_{\text{resp}} < 70\%$ |
| **5. Cobranças pagas no POS / Caixa ($C_7$)** | Exclui liquidações gratuitas (`POST /api/appointments/{id}/settle-free`, `channel_or_source="free"`, que exige `ExpectedPrice == 0m` em `Appointment.cs:62-76`, apresentadas apenas em nota informativa separada): $C_7 = \text{POS}_7 + \text{CaixaConsultaPaga}_7$ (`pos.sale.completed` `201` `Success` + `cash.appointment.charged` `200`/`201` `Success` com `channel_or_source IN ("cash-movement", "pack")`); $T_{\text{cob}} = \frac{\text{Completed nos 7 dias com } ExpectedPrice > 0 \text{ e } PaymentRecorded = \text{true}}{\max(\text{Total Completed nos 7 dias com } ExpectedPrice > 0,\ 1)} \times 100\%$. | $C_7 \ge 5$ **e** $T_{\text{cob}} \ge 70\%$ | $1 \le C_7 \le 4$ **ou** $30\% \le T_{\text{cob}} < 70\%$ | $C_7 = 0$ **ou** $T_{\text{cob}} < 30\%$ |

**Semântica exata de `N/A` por indicador:**

- **Indicador 1 ($D_7$):** **sempre aplicável** (módulo `Core`).
- **Indicador 2 ($Q_{\text{app}}$):** **sempre aplicável** (módulo `Core`); se $M_{\text{app},7} = 0$ e $V_{\text{avulso},7} = 0$, pontua **Vermelho** ($0\text{ pts}$).
- **Indicador 3 ($S_{\text{lemb}}$):** **`N/A`** se o módulo `Communications` não estiver licenciado (`AdminApplicationService.cs:410`), **ou** se $S_{\text{eleg},7} = 0$ com conta uSendit em modo `Live` (sem consultas na janela de lembrete); se a licença estiver ativa e a conta estiver em `Sandbox`/`Off`, é **aplicável** e pontua **Amarelo**.
- **Indicador 4 ($O_7$):** **`N/A`** exclusivamente quando o módulo `OnlineBooking` não estiver licenciado. Com licença ativa e página despublicada, é **aplicável** e pontua **Vermelho**.
- **Indicador 5 ($C_7$):** **sempre aplicável** por omissão (caixa e POS pertencem ao módulo `Core`; clínicas sem retalho satisfazem $C_7$ e $T_{\text{cob}}$ através da cobrança de consultas por caixa ou pack). Só assume **`N/A`** quando existirem simultaneamente $0$ consultas `Completed` com `ExpectedPrice > 0` **e** $\text{POS}_7 = 0$ na janela de 7 dias (ex.: semana composta apenas por atos gratuitos `ExpectedPrice == 0`).

**Fórmula global do semáforo:** sendo $N_{\text{ap}}$ o número de indicadores aplicáveis ($2$ a $5$ consoante licenças ativas e elegibilidade de SMS/cobranças nos 7 dias) e $P = \frac{\sum \text{pontos}}{2 \times N_{\text{ap}}} \times 100\%$:

- **Vermelho (visita prioritária):** subscrição não operacional, **ou** $D_7 \le 2$, **ou** $\ge 2$ indicadores a Vermelho, **ou** $P < 50\%$.
- **Verde (adoção saudável):** $D_7 \ge 5$, **0** indicadores a Vermelho **e** $P \ge 75\%$.
- **Amarelo (acompanhamento recomendado):** restantes casos.

### Reconciliação com `HealthStatus` e `AdoptionTier` em `/admin/metrics` (`AdminApplicationService.cs`)

Hoje `AdminApplicationService.GetPlatformMetricsAsync` (`AdminApplicationService.cs:419-462`) e `GabineteFlow.Admin.Api/Pages/Metrics/Index.cshtml:19-33,151-169` calculam dois rótulos por organização com base no histórico de `AuditEntries` (que sofre do mesmo ruído de atores não humanos identificado no Indicador 1): `HealthStatus` (`"Active" | "Attention" | "AtRisk" | "Suspended"`) na coluna `Estado`, e `AdoptionTier` (`"PowerUser" | "Regular" | "LowUsage" | "Dormant"`) sobre `ActiveDaysLast30` na coluna `Nível`.

Para evitar apresentar dois vereditos contraditórios na mesma linha da tabela (ex.: `"PowerUser"` / `"Active"` ao lado de um semáforo **Vermelho**):

- **Recomendação do contrato («substituir ou fundir»):** o Semáforo de adoção (**Verde**, **Amarelo**, **Vermelho**, ou **Suspensa** quando `sub?.IsOperational(now) != true`) **substitui** `HealthStatus` (coluna `Estado`) como veredito operacional único de acompanhamento, e **funde-se** com `AdoptionTier` eliminando o segundo rótulo qualitativo concorrente na coluna `Nível`.
- **Métrica descritiva preservada:** `Dias ativos (30)` (`ActiveDaysLast30`) e `Ações (7 dias)` (`ActionsLast7Days`) mantêm-se na tabela exclusivamente como contadores numéricos descritivos, passando a aplicar o mesmo filtro estrito de atores reais da equipa (`OrganizationSeats`) descrito no Indicador 1 ($D_7$), tal como os totais agregados de topo de `/admin/metrics`.

---

## 4. Privacidade, RGPD e base legal

- **Base legal e LIA escrita obrigatória:** interesse legítimo do responsável e do prestador para melhoria contínua do produto, deteção de erros operacionais e acompanhamento técnico de adoção (artigo 6.º, n.º 1, alínea f) do RGPD). Os registos contêm exclusivamente contagens e histogramas agregados sem dados pessoais, pelo que o tratamento de categorias especiais de dados (artigo 9.º) não se aplica. Antes de ativar em produção, é obrigatória uma **Ponderação formal e escrita de Interesse Legítimo (LIA — *Legitimate Interest Assessment*)** estruturada em três testes cumulativos: (i) **finalidade legítima** (ergonomia de software, estabilidade técnica e apoio à adoção no mês experimental), (ii) **necessidade e proporcionalidade** (insuficiência dos logs de erro para medir tempos de tarefa, mitigada pela ausência de identificadores individuais e supressão $k \ge 5$ na escrita) e (iii) **equilíbrio e salvaguardas** (aviso prévio aos colaboradores, proibição contratual de uso disciplinar/laboral e retenção máxima de 90 dias).
- **Páginas públicas sem consentimento de cookies:** a recolha nas rotas públicas decorre exclusivamente no servidor, sem escrita nem leitura no equipamento terminal do visitante (artigo 5.º da Lei n.º 41/2004 e orientação da CNPD).
- **Minimização, pseudonimização e mitigação de quase-identificação ($k = 5$):** agregação imediata por dia UTC, gabinete (`clinic_id`), evento e papel grosso (`coarse_role`). A ausência de `UserId`, `StaffMemberId` e `PractitionerId` impede a monitorização individual de trabalhadores (em alinhamento com o artigo 20.º do Código do Trabalho). Contudo, em clínicas muito pequenas (ex.: gabinete com um único rececionista ou um único profissional), uma célula diária por `coarse_role` com tempos de tarefa poderia refletir o ritmo diário dessa pessoa se cruzada com o horário público. Para eliminar esse risco de quase-identificação, aplica-se **supressão obrigatória de pequenas contagens na escrita/flush ($k = 5$)**: o `TaskTelemetryFlushWorker` grava `task_duration_count = 0`, `task_duration_sum_ms = 0` e `task_buckets = '{0,0,0,0,0,0,0,0,0,0}'` enquanto a célula diária tiver `< 5` amostras válidas, e descarta da memória as amostras sub-$k$ no fecho do dia UTC — nenhuma célula com $1 \le \text{task\_duration\_count} < 5$ chega a ser persistida em PostgreSQL. A ausência de `PatientId` mantém esta tabela independente dos fluxos de exportação (`GET /api/patients/{id}/export`) e anonimização (`POST /api/patients/{id}/anonymize`), porque já nasce anonimizada na origem.
- **Retenção de 90 dias, eliminação e *kill-switch* `Retention:Enabled`:** `[Proposta]` nova chave `Retention:ProductMetricsDays` (valor por omissão `90`; valores `<= 0` usam `90` para impedir retenção infinita). A purga executa em lotes de `5000` (`ExecuteDeleteAsync`) no processo contínuo `DataRetentionService` (host `app`), a cada `Retention:IntervalHours` (6 horas por omissão), garantindo eliminação mesmo quando o contentor Admin efémero está encerrado na plataforma partilhada (`gf-clientes admin-fechar`). **Atenção operacional:** `DataRetentionService.ExecuteAsync` (`DataRetentionService.cs:35-36`) termina imediatamente no arranque se `Retention:Enabled = false` — desligar esse *kill-switch* suspende também a purga de `product_metric_daily`, retendo métricas indefinidamente. Por isso, `Retention:Enabled` deve permanecer `true` em produção, `deploy/vps/compose.cliente.yaml` (`compose.cliente.yaml:68-70`) deve encaminhar `Retention__*` igualmente para o serviço `app` (não apenas para `admin`), e `/admin/metrics` deve exibir um alerta caso `Retention:Enabled = false` ou existam registos com `bucket_date < hoje_utc - 91 dias`.
- **Backups:** por residir na base da instalação, `product_metric_daily` integra automaticamente o dump PostgreSQL cifrado com `age` (`backup.sh` e `gf-clientes backup`, chave privada fora da VPS). Após um restauro, o próximo ciclo de `DataRetentionService` purga de imediato entradas com mais de 90 dias.
- **Acesso exclusivo pelo Admin:** os dados só são consultáveis no painel Admin (`/admin/metrics`) atrás de túnel SSH e autenticação administrativa; zero exposição em `/api/*`.
- **Ponderação de AIPD (DPIA, artigo 35.º do RGPD):** não existe avaliação sistemática de pessoas singulares, tratamento em grande escala de dados clínicos para fins analíticos nem vigilância de trabalhadores; nos termos do artigo 35.º e da Deliberação CNPD n.º 1/2018, a dispensa de AIPD assenta cumulativamente na ausência de identificadores (`UserId`, `StaffMemberId`, `PractitionerId`, `PatientId`) **e** na supressão física $k = 5$ na escrita para histogramas de `task_duration_ms`. Exige-se aprovação da **LIA escrita** e parecer jurídico breve antes de ativar em produção, passando a AIPD a ser obrigatória caso um requisito futuro adicione identificadores individuais ou remova o limiar $k$.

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
  - `ApplicationDbContext.ProtectHistory()` (`ApplicationDbContext.cs:105-148`) apenas inspeciona entidades rastreadas em `ChangeTracker.Entries()` durante `SaveChanges`/`SaveChangesAsync` (protegendo `ClinicEntity` e entidades históricas imutáveis). A purga em `DataRetentionService` usa `ExecuteDeleteAsync` em lotes de `5000` (`DataRetentionService.cs:84-107,151-159`), que executa `DELETE` SQL direto contornando o `ChangeTracker` (tal como já sucede para `PatientPortalLinks`, `IdempotencyRecords`, `PublicBookingSubmissions` e `AuditEntries`), além de `ProductMetricDaily` não herdar de `ClinicEntity`.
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

Antes de declarar a funcionalidade pronta em produção, cumprir os requisitos de [TESTES.md](TESTES.md) com as seguintes provas obrigatórias:

- **Privacidade, supressão $k = 5$ e sanitização (unitários + inspeção de esquema + integração):**
  - Verificar que `ProductMetricDaily` não possui colunas ou campos com PII, IDs de utilizador/profissional/paciente/consulta ou URLs arbitrárias.
  - Testar valores malformados, negativos ou `> 600000` em `X-Task-Duration-Ms` (ignorados sem falhar o pedido HTTP) e provar que respostas com `status_code >= 400` ou `outcome = "Replayed"` nunca incrementam `task_duration_count`.
  - Provar em PostgreSQL que células diárias com $1..4$ amostras válidas de `X-Task-Duration-Ms` gravam `task_duration_count = 0`, `task_duration_sum_ms = 0` e `task_buckets` a zeros no flush, só persistindo o histograma após a 5.ª amostra válida no mesmo dia UTC, e descartando amostras sub-$k$ na viragem de dia / `StopAsync`.
- **Contrato do catálogo e `status_code` aberto (`Application.Tests` / `Api.Integration.Tests`):**
  - Teste de contrato automatizado sobre `ProductMetricEventCatalog` provando que todos os 26 eventos estão ligados ao respetivo endpoint/worker real, respeitam os `coarse_role` por `channel_or_source` (incluindo `ArticleXdImportController` restrito a `"Admin"` e `SigningSession.Scheme` mapeado para `"Patient"` sem claim de papel) e preservam códigos fora de listas fechadas (`410`, `413`, `423`).
- **Desempenho e tolerância a falhas (unitários + integração):**
  - Provar que quando o canal em memória enche (`DropWrite`) ou o PostgreSQL falha durante o flush do `TaskTelemetryFlushWorker`, os endpoints públicos, de agenda e de caixa continuam a responder normalmente sem atraso nem erro 500.
  - Provar ausência de aumento no número máximo de ligações simultâneas abertas por pedido HTTP.
- **Precisão dos agregados, exclusão de repetições e fórmulas do semáforo (`Application.Tests` / `Admin.Tests`):**
  - Provar que repetições com `Idempotency-Key` (`outcome = "Replayed"`) não inflam os rácios direcionais do funil público nem cobranças no semáforo, e que `public.home.viewed` com `channel_or_source = "company"` não contamina o funil por gabinete.
  - Provar que $D_7$ e `ActiveDaysLast30` ignoram `AuditEntries` com `ActorId` igual a `"online-booking"`, `"online-booking-expiry"`, `"xd-auto-import"`, `"system"`, `"patient:{id}"` e `ownerId` da Área de cliente, contando apenas utilizadores reais da equipa (`OrganizationSeats`).
  - Provar que $Q_{\text{app}}$ inclui marcações online aprovadas (`Origin = "Online"`) e da lista de espera (`reception.waitlist.approved`) e não é diluído por `Sales`.
  - Provar que $C_7$ e $T_{\text{cob}}$ excluem `settle-free` (`ExpectedPrice == 0`), que $T_{\text{resp}}$ exclui ações do paciente e contrapropostas `"replacement"`, e que $S_{\text{eleg},7}$ / $S_{\text{env},7}$ filtram pela janela de despacho/vencimento e não por `CreatedAt`.
  - Testar cálculo exato de `p50`/`p90`, regra de amostra mínima ($N < 5$) e todos os ramos do semáforo (Verde/Amarelo/Vermelho, semântica `N/A` por indicador, veto por $D_7 \le 2$ e substituição/fusão de `HealthStatus` e `AdoptionTier`).
- **Isolamento, autorização e retenção em PostgreSQL (`Api.Integration.Tests` / `Infrastructure.Integration.Tests` / `Admin.Tests`):**
  - Provar que nenhum endpoint sob `/api/*` expõe dados de `product_metric_daily` a utilizadores anónimos, pacientes, receção, profissionais ou líderes da clínica (`404`/`401`/`403`).
  - Provar isolamento por `OrganizationId`/`ClinicId` e execução correta da purga aos 90 dias em lotes pelo `DataRetentionService` sobre PostgreSQL 18 (e comportamento observado quando `Retention:Enabled = false`).
  - Confirmar em VPS/stack local que `deploy/vps/permissoes-runtime.sh` concede exatamente as permissões necessárias a `gabineteflow_runtime` após a migration.

---

## 8. Decisões em aberto

1. **Substituição vs. fusão visual em `/admin/metrics`:** confirmar se o Semáforo de adoção substitui ambas as colunas `Nível` (`AdoptionTier`) e `Estado` (`HealthStatus`) em `GabineteFlow.Admin.Api/Pages/Metrics/Index.cshtml`, ou se adota a fusão recomendada neste contrato (semáforo como veredito único no lugar de `HealthStatus` e `AdoptionTier`, mantendo `ActiveDaysLast30` filtrado apenas como contador numérico de dias ativos em 30 dias).
2. **Aprovação formal da LIA e dos avisos de transparência:** validação e assinatura da Ponderação de Interesse Legítimo escrita (LIA, artigo 6.º, n.º 1, alínea f) do RGPD) e aprovação do aviso interno aos colaboradores (artigos 20.º e 106.º do Código do Trabalho), da atualização de `OnlineBookingSettings.PrivacyNotice` e da cláusula de adenda ao DPA antes de ativar `X-Task-Duration-Ms` em produção.
3. **Destino das amostras `task_duration_*` suprimidas ($N < k = 5$) no fecho do dia UTC:** confirmar se os histogramas de células com menos de 5 amostras no dia UTC são descartados a zeros por omissão (recomendado para máxima minimização) ou agregados numa linha transversal `coarse_role = "Team"` do gabinete quando o total diário da equipa atinge $\ge 5$.
4. **Calibração empírica de `Metrics:AdoptionThresholds:*`:** rever os limiares por omissão (`GabineteFlow.Admin.Api/appsettings.json` / `.env` do Admin) após as primeiras 2 semanas do período experimental de 1 mês.
