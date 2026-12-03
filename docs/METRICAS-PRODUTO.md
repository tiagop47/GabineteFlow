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
| `bucket_date` | `DateOnly` | Data UTC da agregação. |
| `event_name` | `string` | Identificador fechado do catálogo (máx. 64 caracteres ASCII). |
| `coarse_role` | `string` | Apenas `"Anonymous" \| "Patient" \| "Reception" \| "Practitioner" \| "Admin" \| "System"`. |
| `module` | `string` | Código fechado de `ModuleCatalog`: `"Core" \| "OnlineBooking" \| "Communications" \| "SmartScheduling" \| "XdSync" \| "Reports"`. |
| `status_code` | `short` | Código HTTP efetivo (`200`, `201`, `202`, `204`, `400`, `401`, `403`, `404`, `409`, `412`, `428`, `429`, `500`, `503`) ou equivalente técnico em workers (`200`/`500`). |
| `outcome` | `string` | `"Success" \| "Replayed" \| "Conflict" \| "StaleVersion" \| "ValidationFailed" \| "RateLimited" \| "ServerError" \| "Skipped"`. |
| `channel_or_source` | `string?` | Subcategoria técnica fechada (enumeração por evento, máx. 24 caracteres; ex.: `"sms"`, `"pack"`, `"online"`). |
| `server_duration_ms` | `int` | Tempo de execução no servidor (`>= 0`, truncado a `600000`). |
| `task_duration_ms` | `int?` | `[Proposta]` Tempo de interação na UI em ms via cabeçalho opcional `X-Task-Duration-Ms`, aceite apenas nos fluxos da receção/caixa em `0..600000`; valores fora do intervalo ou inválidos são ignorados sem falhar o pedido. |

**Campos proibidos globalmente:** `UserId`, `StaffMemberId`, `PractitionerId`, `PatientId`, `PortalRequestOwnerId`, `AppointmentId`, `SaleId`, `CashMovementId`, `TraceId` persistido, nomes, emails, telemóveis, NIF, `slug` em texto não resolvido, parâmetros `query`/`search`, mensagens de exceção sem sanitização e montantes.

**Reutilização de logs estruturados existentes:** a recolha reaproveita os pontos já instrumentados em `ExcecoesMiddleware` (`Request {StatusCode} type={ErrorType}`), `RequestErrorDiagnostics` (`admin.platform_errors` sanitizado por `PlatformErrorSanitizer`), `AppointmentNotificationInterceptor`, `OutboxProcessor`, `ReminderRecovery` e `XdReadAdapter` (`durationMs`). A ponte para métricas lê apenas o padrão da rota (`RouteEndpoint.RoutePattern.RawText`), código de estado, cadeia de tipo sem mensagem, papel grosso, âmbito e duração — descartando `TraceId`, IDs de entidade e `ConnectionId` antes de enfileirar.

### Eventos do catálogo (26 eventos)

#### A. Funil público e Área de cliente (`OnlineBooking`)

| # | Evento | Ponto de disparo (endpoint/serviço real) | Campos permitidos específicos | Campos proibidos específicos |
| --- | --- | --- | --- | --- |
| 1 | `public.home.viewed` | `GET /api/public/booking/{slug}/home` e `GET /api/public/home` (`PublicBookingController.Home` / `CompanyHome` → `PublicBookingApplicationService.GetHomeAsync` / `GetCompanyHomeAsync`) | `coarse_role="Anonymous"`, `module="OnlineBooking"`, `channel_or_source="clinic" \| "company"` | `slug` em texto, IP, User-Agent, cookies, referrers |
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
| 12 | `reception.online_request.proposed` | `POST /api/online-booking/requests/{id}/propose` (`OnlineBookingController.Propose` → `OnlineBookingService.ProposeAsync`) | `coarse_role="Admin" \| "Reception"`, `module="OnlineBooking"`, `task_duration_ms` | `id`, horário proposto |
| 13 | `reception.appointment.checked_in` | `POST /api/appointments/{id}/arrival` e `POST /api/appointments/{id}/attendance` (`state = "Arrived" \| "InService"`, `AppointmentsController.Arrival` / `Attendance` → `ClinicApplication.RecordAttendanceAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"`, `channel_or_source="arrival" \| "arrived" \| "in-service"`, `task_duration_ms` | `id` da marcação, `StaffMemberId`, `PatientId` |
| 14 | `reception.appointment.rescheduled` | `POST /api/appointments/{id}/reschedule` (`AppointmentsController.Reschedule` → `ClinicApplication.RescheduleAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"` | `id`, datas antiga/nova, `PractitionerId` |
| 15 | `reception.appointment.completed` | `POST /api/appointments/{id}/complete` (`AppointmentsController.Complete` → `ClinicApplication.TransitionAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"` | `id`, duração clínica real, notas |
| 16 | `reception.appointment.cancelled_or_noshow` | `POST /api/appointments/{id}/cancel` e `/no-show` (`AppointmentsController.Cancel` / `NoShow` → `ClinicApplication.TransitionAsync`) | `coarse_role="Admin" \| "Reception" \| "Practitioner"`, `module="Core"`, `channel_or_source="cancel" \| "no-show"` | `id`, motivo livre, `PatientId` |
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
| 24 | `signing.document.completed` | `POST /api/signing/session/sign` (`SigningSessionController.Sign` → `IDocumentSigningService.SignAsync`) | `coarse_role="Patient"`, `module="Core"` (assinatura no tablet integra o módulo `Core`) | Nome do signatário, traços, hash do documento, opções de consentimento individuais |
| 25 | `comms.outbox.dispatched` | `OutboxProcessor` (`GabineteFlow.Communications` — transição para `Accepted`, `Delivered`, `Failed` ou `Unknown`) | `coarse_role="System"`, `module="Communications"`, `channel_or_source="sms-reminder" \| "sms-birthday" \| "sms-other" \| "email"` | Destinatário, conteúdo, nome do paciente, `ExternalMessageId`, erro bruto do fornecedor |
| 26 | `xd.sync.executed` | `POST /api/integrations/xd/sync` (`XdController.Sync`), `POST /api/patients/import-from-xd` (`PatientsController.Import`), `POST /api/articles/import-xd` (`ArticleXdImportController.Import`) e `XdCustomerImportService.RunOnceAsync` (com leitura via `XdReadAdapter`) | `coarse_role="Admin" \| "Reception" \| "System"`, `module="XdSync"`, `channel_or_source="manual-sync" \| "patient-import" \| "articles-import" \| "auto-import"` | `CustomerKey`, `ConnectionId`, nomes/NIFs importados, SQL ou mensagens MySQL |

---

## 3. Agregados e vistas no Admin

`[Proposta]` A vista reside exclusivamente em `/admin/metrics` (`GabineteFlow.Admin.Api/Pages/Metrics/Index.cshtml`), alargando `AdminApplicationService.GetPlatformMetricsAsync`, `AdminRepository` e `OperationalReadModels.cs` (que hoje leem apenas colunas base de `AppointmentActivity`, `PatientActivity`, `CashActivity`, `MessageActivity` e `AuditActivity`, passando a ler também `ProductMetricDaily` e os campos de estado/origem necessários ao semáforo). As janelas selecionáveis são **7 dias** (omissão para acompanhamento do mês experimental), **30 dias** e **90 dias**.

### Funis de conversão

Todas as contagens de funil excluem pedidos repetidos por idempotência (`outcome = "Replayed"`), falhas de validação (`400`) e erros (`>= 409`).

1. **Funil de marcação pública (`OnlineBooking`, contagens anónimas):**
   - Etapas: `public.home.viewed` → `public.booking_page.loaded` → `public.slots.queried` → `public.portal_link.requested` → `public.portal_link.redeemed` → `public.booking_request.submitted` (`201`) → `reception.online_request.approved` (`200`).
   - Taxa de transição por etapa: $\text{Conv}_i = \frac{N_i}{\max(N_{i-1},\ 1)} \times 100\%$; conversão global da página à aprovação: $\frac{N_{\text{approved}}}{\max(N_{\text{booking\_page.loaded}},\ 1)} \times 100\%$.
   - Indicador auxiliar (Fase 2, Lote 4): proporção de contrapropostas aceites (`public.proposal.responded` com `channel_or_source="accept"` sobre `reception.online_request.proposed`).
2. **Funil operacional da receção (`Core`):**
   - Na Fase 1: (`reception.appointment.scheduled` + `reception.online_request.approved`) → `reception.appointment.checked_in` → `cash.appointment.charged`. Na Fase 2 acrescenta-se a etapa intermédia `reception.appointment.completed` antes da cobrança.

### Tempos medianos (`p50`) e `p90`

Calculados por interpolação linear dentro dos *buckets* fixos do histograma persistido em `product_metric_daily` (sem armazenar tempos individuais). Apresentados separadamente para **`task_duration_ms`** (tempo de tarefa na UI, quando enviado) e **`server_duration_ms`** (latência do servidor):

| Tarefa crítica da receção | Eventos agregados (`outcome = "Success"`) |
| --- | --- |
| **Tempo para marcar** | `reception.appointment.scheduled` + `reception.online_request.approved` |
| **Tempo para check-in** | `reception.appointment.checked_in` |
| **Tempo para cobrar** | `cash.appointment.charged` + `pos.sale.completed` |

**Regra de amostra mínima:** exigir $N \ge 5$ eventos válidos no período escolhido; se $N < 5$, apresentar «Amostra insuficiente ($N$ de 5)».

### Taxas de erro (`409`, `412`, `5xx`)

Calculadas por evento e no agregado da organização no período selecionado:

- **Taxa `409` (conflito de agenda/caixa/idempotência):**
  $$\text{Taxa}_{409} = \frac{\sum \text{eventos com } status\_code = 409}{\max(\sum \text{mutações do grupo de eventos},\ 1)} \times 100\%$$
- **Taxa `412` (concorrência otimista / `If-Match` obsoleto):**
  $$\text{Taxa}_{412} = \frac{\sum \text{eventos com } status\_code = 412}{\max(\sum \text{mutações versionadas},\ 1)} \times 100\%$$
- **Taxa `5xx` (falhas de servidor / BD / integrações):**
  $$\text{Taxa}_{5xx} = \frac{\sum \text{eventos com } status\_code \ge 500}{\max(\sum \text{total de eventos registados},\ 1)} \times 100\%$$
  Cruza visualmente por ligação direta com `/admin/errors` (`admin.platform_errors`) para inspeção técnica sanitizada.

### Semáforo de adoção por cliente (últimos 7 dias)

`[Proposta · limiares ajustáveis]` Todos os limiares abaixo são propostos por omissão e configuráveis na secção `[Proposta] Metrics:AdoptionThresholds:*` do Admin, sem alteração de código nem de base de dados.

| Indicador (janela deslizante de 7 dias UTC) | Fórmula exata e fonte real | Verde (`2 pts`) | Amarelo (`1 pt`) | Vermelho (`0 pts`) |
| --- | --- | --- | --- | --- |
| **1. Dias ativos nos últimos 7 ($D_7$)** | Dias UTC distintos com $\ge 1$ evento de equipa (`Admin`, `Reception`, `Practitioner`) em `product_metric_daily` ou registo em `AuditEntries` (`AuditActivity`). | $D_7 \ge 5$ | $3 \le D_7 \le 4$ | $D_7 \le 2$ |
| **2. Quota de marcações criadas na app ($Q_{\text{app}}$)** | $Q_{\text{app}} = \frac{M_{\text{app},7}}{\max(M_{\text{app},7} + V_{\text{avulso},7},\ 1)} \times 100\%$. $M_{\text{app},7}$: consultas com `Origin = "Staff"` (`reception.appointment.scheduled` bem-sucedido). $V_{\text{avulso},7}$: `CashMovements` (`Type = Income`, `AppointmentId = NULL` e `SaleId = NULL`) + `Sales` não anuladas (`VoidedAt = NULL`). | $Q_{\text{app}} \ge 70\%$ **e** $M_{\text{app},7} \ge 10$ | $40\% \le Q_{\text{app}} < 70\%$ **ou** $3 \le M_{\text{app},7} \le 9$ (com $Q_{\text{app}} \ge 40\%$) | $Q_{\text{app}} < 40\%$ **ou** $M_{\text{app},7} \le 2$ |
| **3. Lembretes SMS enviados ($S_{\text{lemb}}$)** | Em `communications.outbox_messages`, `MessageType = "appointment.reminder"` (`AppointmentNotificationPlanner.Reminder`) e `Channel = "sms"`: $S_{\text{env},7}$ com estado `Accepted` (`4`) ou `Delivered` (`2`); $T_{\text{sms}} = \frac{S_{\text{env},7}}{\max(S_{\text{eleg},7},\ 1)} \times 100\%$ (excluindo `Cancelled`). **`N/A`** se módulo `Communications` não estiver licenciado. | $S_{\text{env},7} \ge 5$ (ou $100\%$ se $1 \le S_{\text{eleg},7} \le 4$) **e** $T_{\text{sms}} \ge 90\%$ | $S_{\text{env},7} \ge 1$ com $70\% \le T_{\text{sms}} < 90\%$, **ou** conta uSendit em `Sandbox`/`Off` | $S_{\text{env},7} = 0$ havendo consultas elegíveis em `Live` **ou** $T_{\text{sms}} < 70\%$ |
| **4. Marcações online recebidas ($O_7$)** | $O_7$: pedidos `public.booking_request.submitted` (`201`, `outcome="Success"`) nos últimos 7 dias; $T_{\text{resp}} = \frac{\text{Aprovados} + \text{Propostos/Recusados}}{\max(O_7,\ 1)} \times 100\%$. **`N/A`** se módulo `OnlineBooking` não estiver licenciado. | $O_7 \ge 3$ **e** $T_{\text{resp}} \ge 90\%$ | $1 \le O_7 \le 2$, **ou** $O_7 = 0$ nos primeiros 14 dias com página publicada, **ou** $70\% \le T_{\text{resp}} < 90\%$ | Página despublicada com licença ativa, **ou** $O_7 = 0$ após 14 dias, **ou** $T_{\text{resp}} < 70\%$ |
| **5. Cobranças no POS / Caixa ($C_7$)** | $C_7 = \text{POS}_7 + \text{CaixaConsulta}_7$ (`pos.sale.completed` `201` + `cash.appointment.charged` `201`/`200` `Success`); $T_{\text{cob}} = \frac{\text{Completed com PaymentRecorded=true}}{\max(\text{Total Completed},\ 1)} \times 100\%$. | $C_7 \ge 5$ **e** $T_{\text{cob}} \ge 70\%$ | $1 \le C_7 \le 4$ **ou** $30\% \le T_{\text{cob}} < 70\%$ | $C_7 = 0$ **ou** $T_{\text{cob}} < 30\%$ |

**Fórmula global do semáforo:** sendo $N_{\text{ap}}$ o número de indicadores aplicáveis (3 a 5 consoante licenças ativas) e $P = \frac{\sum \text{pontos}}{2 \times N_{\text{ap}}} \times 100\%$:

- **Vermelho (visita prioritária):** subscrição não operacional, **ou** $D_7 \le 2$, **ou** $\ge 2$ indicadores a Vermelho, **ou** $P < 50\%$.
- **Verde (adoção saudável):** $D_7 \ge 5$, **0** indicadores a Vermelho **e** $P \ge 75\%$.
- **Amarelo (acompanhamento recomendado):** restantes casos.

---

## 4. Privacidade, RGPD e base legal

- **Base legal:** interesse legítimo do responsável e do prestador para melhoria contínua do produto, deteção de erros operacionais e acompanhamento técnico de adoção (artigo 6.º, n.º 1, alínea f) do RGPD). Os registos contêm exclusivamente contagens e histogramas agregados sem dados pessoais, pelo que o tratamento de categorias especiais de dados (artigo 9.º) não se aplica.
- **Páginas públicas sem consentimento de cookies:** a recolha nas rotas públicas decorre exclusivamente no servidor, sem escrita nem leitura no equipamento terminal do visitante (artigo 5.º da Lei n.º 41/2004 e orientação da CNPD).
- **Minimização e pseudonimização:** agregação imediata por dia UTC, gabinete (`clinic_id`), evento e papel grosso (`coarse_role`). A ausência de `UserId` e `StaffMemberId` impede a monitorização individual de trabalhadores (em alinhamento com o artigo 20.º do Código do Trabalho). A ausência de `PatientId` mantém esta tabela independente dos fluxos de exportação (`GET /api/patients/{id}/export`) e anonimização (`POST /api/patients/{id}/anonymize`), porque já nasce anonimizada na origem.
- **Retenção de 90 dias e eliminação:** `[Proposta]` nova chave `Retention:ProductMetricsDays` (valor por omissão `90`; valores `<= 0` usam `90` para impedir retenção infinita). A purga executa em lotes de `5000` (`ExecuteDeleteAsync`) no processo contínuo `DataRetentionService` (host `app`), a cada `Retention:IntervalHours` (6 horas por omissão), garantindo eliminação mesmo quando o contentor Admin efémero está encerrado na plataforma partilhada (`gf-clientes admin-fechar`).
- **Backups:** por residir na base da instalação, `product_metric_daily` integra automaticamente o dump PostgreSQL cifrado com `age` (`backup.sh` e `gf-clientes backup`, chave privada fora da VPS). Após um restauro, o próximo ciclo de `DataRetentionService` purga de imediato entradas com mais de 90 dias.
- **Acesso exclusivo pelo Admin:** os dados só são consultáveis no painel Admin (`/admin/metrics`) atrás de túnel SSH e autenticação administrativa; zero exposição em `/api/*`.
- **Ponderação de AIPD (DPIA, artigo 35.º do RGPD):** não existe avaliação sistemática de pessoas singulares, tratamento em grande escala de dados clínicos para fins analíticos nem vigilância de trabalhadores; nos termos do artigo 35.º e da Deliberação CNPD n.º 1/2018, a AIPD é dispensada para métricas agregadas sem dados pessoais. Recomenda-se parecer jurídico breve antes de ativar em produção, e AIPD obrigatória caso um requisito futuro adicione identificadores de utilizador ou paciente.

### Texto proposto para o Aviso de Privacidade (`OnlineBookingSettings.PrivacyNotice` e aviso interno)

> **Telemetria operacional e melhoria do serviço:** O sistema recolhe exclusivamente contagens e tempos de resposta agregados por dia e estabelecimento (sem nome, contactos, NIF, identificadores de paciente ou utilizador, nem dados clínicos) para detetar falhas técnicas, medir o desempenho das funcionalidades e apoiar a adoção da plataforma. Não são utilizados cookies de analítica nem serviços de terceiros. Estes registos agregados são conservados por um prazo máximo de 90 dias.

### Texto proposto para adenda ao Acordo de Subcontratação (DPA, artigo 28.º do RGPD)

> **Cláusula X — Métricas agregadas de utilização e estabilidade:** O Subcontratante fica autorizado a recolher e processar, em tabelas próprias dentro da base de dados dedicada do Responsável pelo Tratamento, contadores diários e histogramas agregados de utilização de funcionalidades e códigos de erro HTTP. É expressamente vedada a inclusão de dados de identificação de titulares ou colaboradores, contactos, conteúdo clínico, texto livre ou valores financeiros nestes registos. O acesso é restrito à equipa técnica de suporte e administração através de canal cifrado de manutenção, aplicando-se retenção automática máxima de 90 (noventa) dias.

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
  - Drena o canal para um dicionário agregado em memória e persiste a cada **30 segundos** (e no encerramento controlado do processo) num único lote por `INSERT ... ON CONFLICT (...) DO UPDATE` (usando um auxiliar dedicado como em `API-TIPOS-E-CONSULTAS.md#primitivas-postgresql`).
  - Se o PostgreSQL falhar transitoriamente, descarta o lote antigo após exceder o teto de memória (nunca bloqueia pedidos nem retém filas crescentes).
  - `ApplicationDbContext.ProtectHistory()` admite `ExecuteDeleteAsync` exclusivo de retenção sobre `ProductMetricDaily`, mantendo a proibição de hard delete nas entidades de negócio.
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
- Instrumentação dos eventos do **funil público** (`#1` a `#6` + `#11`), **tempos e erros da receção/caixa** (`#10`, `#13`, `#18`, `#19`) e recolha de `409`/`412`/`5xx`.
- Atualização de `/admin/metrics` com funil público, tempos `p50`/`p90`, taxas de erro e **semáforo de adoção** com os 5 indicadores configuráveis.

### Fase 2 (cobertura integral e comparação entre gabinetes)

- Instrumentação dos restantes 15 eventos do catálogo (`#7`, `#8`, `#9`, `#12`, `#14`–`#17`, `#20`–`#26`).
- Filtro por gabinete (`clinic_id`) dentro da mesma organização em `/admin/metrics` e séries comparativas entre semanas em `/admin/analytics`.

### Explicitamente fora de âmbito

- *Click tracking*, gravação de ecrã (*session replay*), mapas de calor, cookies de analítica ou serviços externos.
- Consolidação centralizada fora das bases de dados das instalações ou envio automático para servidor externo (enquanto vigorar a arquitetura por instalação/SSH de `PLATAFORMA-MULTI-INSTANCIA.md`).
- Métricas por utilizador/profissional individual.
- Integração de entrega final SMS (DR Forwarder da uSendit; mantida como pendência própria em [COMUNICACOES.md](COMUNICACOES.md)).

---

## 7. Critérios de aceitação e testes obrigatórios

Antes de declarar a funcionalidade pronta em produção, cumprir os requisitos de [TESTES.md](TESTES.md) com as seguintes provas obrigatórias:

- **Privacidade e sanitização (unitários + inspeção de esquema):**
  - Verificar que `ProductMetricDaily` não possui colunas ou campos com PII, IDs de utilizador/profissional/paciente/consulta ou URLs arbitrárias.
  - Testar valores malformados, negativos ou `> 600000` em `X-Task-Duration-Ms` (ignorados sem falhar o pedido HTTP).
- **Desempenho e tolerância a falhas (unitários + integração):**
  - Provar que quando o canal em memória enche (`DropWrite`) ou o PostgreSQL falha durante o flush do `TaskTelemetryFlushWorker`, os endpoints públicos, de agenda e de caixa continuam a responder normalmente sem atraso nem erro 500.
  - Provar ausência de aumento no número máximo de ligações simultâneas abertas por pedido HTTP.
- **Precisão dos agregados e exclusão de repetições (`Application.Tests` / `Admin.Tests`):**
  - Provar que repetições com `Idempotency-Key` (`outcome = "Replayed"`) não inflam contagens de conversão do funil público nem cobranças no semáforo.
  - Testar cálculo exato de `p50`/`p90`, regra de amostra mínima ($N < 5$) e todos os ramos do semáforo (Verde/Amarelo/Vermelho, módulo ausente → `N/A`, veto por $D_7 \le 2$).
- **Isolamento, autorização e retenção em PostgreSQL (`Api.Integration.Tests` / `Infrastructure.Integration.Tests` / `Admin.Tests`):**
  - Provar que nenhum endpoint sob `/api/*` expõe dados de `product_metric_daily` a utilizadores anónimos, pacientes, receção, profissionais ou líderes da clínica (`404`/`401`/`403`).
  - Provar isolamento por `OrganizationId`/`ClinicId` e execução correta da purga aos 90 dias em lotes pelo `DataRetentionService` sobre PostgreSQL 18.
  - Confirmar em VPS/stack local que `deploy/vps/permissoes-runtime.sh` concede exatamente as permissões necessárias a `gabineteflow_runtime` após a migration.
