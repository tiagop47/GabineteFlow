# Módulo de comunicações

`backend/src/Modules/Communications/GabineteFlow.Communications`: contratos públicos/implementação interna, esquema communications na base da app para SMS/email. [Produto](SMS-REGRAS-PRODUTO.md), [ativação](SMS-ATIVACAO.md).

## Responsabilidades

| Percurso | Implementação |
| --- | --- |
| Modelos, definições, preferências e histórico | `Application/`, tabelas de modelos/definições, `recipient_preferences`, `outbox_messages` |
| Planeamento com a consulta | `Delivery/AppointmentNotificationInterceptor`, na mesma transação do negócio |
| Recuperação e aniversários | `ReminderRecovery`, `BirthdayDispatcher` |
| Envio e reconciliação | `OutboxProcessor`, gateways uSendit/Resend |
| Saldo e retenção | `SmsBalanceRefresh`, `SmsBalanceMonitor`, `OutboxRetention` |
| Limites e proteção contra repetição | `SendSafeguards`, `RecipientGuard`, quotas/reservas persistentes |
| Carteira interna legada | `SmsCreditService`, `sms_wallets`, `sms_ledger`; não substitui o saldo da conta uSendit configurada no Admin |

Host: AddCommunications, modelo EF/interceptor, ICommunicationsDatabase e licença. Âmbito explícito empresa/gabinete em todas as operações; só módulo escreve carteira/reservas.

## Planeamento e estados

1. Criar/alterar/cancelar consulta planeia/retira avisos na mesma gravação; fornecedor fora da transação. Falha de leitura SMS não impede gravar consulta, retirar pendentes antigos ou planear email. Alterar o profissional num reagendamento retira avisos pendentes anteriores e planeia o evento com o novo profissional. As respostas de `POST /api/appointments/{id}/cancel` e `POST /api/appointments/{id}/reschedule` devolvem em `notice` (`{ channel, status: "scheduled" | "none", reason? }`) apenas o que o planeador decidiu, sem alterar regras de envio nem expor contactos.
2. Outbox PostgreSQL persiste NextAttemptAt/ID estável/unicidade empresa-canal-evento; reclamação atómica entre processos, sem dois envios simultâneos.
3. Antes do HTTP revalidar licença/configuração, destinatário/contacto atual, data/estado, preferências, allowlist, fornecedor bloqueado, quotas/créditos/cooldown.
4. Uma chamada/tentativa, timeout uSendit/Resend 30s; ID outbox para correlacionar/reconciliar. Reclamação abandonada após 15min; esperar ≥5min para reconciliação. Reinício após possível envio conserva proteção.

A autorização do pedido fica fixada quando o worker confirma a reclamação de `Processing` em transação. Sob os locks da consulta e do paciente, volta a verificar o estado e a hora da consulta, o contacto e as preferências. Para enviar um aniversário confirmado na ficha, o worker exige que a data permaneça igual e que a ficha continue sem ligação XD. Para um aniversário confirmado no XD, exige que a referência usada na leitura continue a ser a aplicável ao paciente e ao gabinete. A leitura ao XD é feita antes de adquirir os locks. Uma mudança de contacto obriga a reservar novamente para o novo destino. Os locks são libertados antes do pedido HTTP.

| Estado | Significado |
| --- | --- |
| Pending / Processing | Aguarda ou está reclamada pelo processador |
| Accepted | Fornecedor aceitou; não é confirmação de entrega |
| Delivered | Entrega confirmada por relatório válido suportado |
| Failed / Cancelled | Falha terminal ou retirada antes do envio |
| Unknown | Pode ter sido aceite; apenas reconciliar, nunca reenviar automaticamente |

`NotAttempted` só permite nova tentativa quando há prova de que o pedido não chegou ao fornecedor ou foi recusado antes de ser agendado, como em HTTP 401, 403 ou 429. Os lembretes SMS e aniversários voltam à fila com intervalos de 1, 4, 16 e até 64 minutos, limitados às 08:00–21:00 no fuso do gabinete. Se a próxima tentativa já não couber antes do início atual da consulta ou da expiração do aniversário, a mensagem fica falhada e a receção pode contactar o paciente. Cada nova tentativa por `NotAttempted` incrementa o contador e o limite persistentes em conjunto, preservando as tentativas disponíveis para erros internos, eventos já reservados e conflitos cuja causa não foi confirmada. As novas tentativas pendentes aparecem em Comunicações e em Hoje, mesmo antes de vencer o próximo horário.

Ausência em GetPartnerEvents não prova não envio. Conservar proteção nas mensagens por reconciliar; falha individual não bloqueia restantes.

Ao reclamar a mensagem, o worker grava `Processing` com `SubmissionStarted = false`. A última transação antes do HTTP grava `true`. Após 15 minutos, só as reclamações interrompidas com `false` regressam a `Pending`, libertando a quota e a reserva do destinatário na mesma transação. A carteira legada conserva o débito da mensagem para a próxima tentativa segura. Com `true` ou `NULL` (registos legados), o estado passa a `Unknown`. Falha de saúde do fornecedor preserva resultado conhecido. Workers registam tipo de erro e retomam intervalo normal. Retention:IntervalHours inválido usa 6h com aviso; permitido 1–1193h (limite de timers).

Após restauro, os SMS pendentes, em processamento e os aniversários falhados que poderiam ser reagendados passam a `Unknown`. A reconciliação consulta a referência persistente. Uma pesquisa sem resultados deixa a mensagem em quarentena. Linhas criadas depois da cópia podem desaparecer no restauro: a pausa de todos os envios só pode ser levantada após confirmação explícita da reconciliação de todo o período perdido e da revisão de recusas e apagamentos, conforme [SMS-ATIVACAO.md](SMS-ATIVACAO.md#retoma-de-sms-após-restauro).

Falha ao ler conta SMS interrompe planeamento desse evento, preservando alteração/retirada de avisos na transação. Recuperação periódica procura lembrete do horário atual enquanto cumprir 24h.

## Conta e configuração

A API operacional lê a conta SMS pelo [contrato uSendit](USENDIT-SUBUTILIZADORES.md). No Admin, credenciais, remetente e parâmetros pertencem à empresa da instalação. O modo SMS da conta é independente do email.

Durante o restauro, `GF_DELIVERY_OVERRIDE=Off` suspende o despacho de SMS e email mesmo quando a conta guardada está em Live. A outbox conserva as mensagens para reconciliação.

Email usa o SDK oficial `Resend` sobre um `HttpClient` nomeado (`IHttpClientFactory`), criado por envio com as opções efetivas da conta. A conta Resend pode ser da organização (Admin → Integrações → Resend, cifrada como a uSendit) ou, na falta dela, a conta da plataforma: `Resend__ApiKey`, `Resend__FromEmail`, `Resend__FromName`, `Resend__ReplyTo`, `Resend__BaseUrl` e `Resend__WebhookSigningSecret` (segredo Svix `whsec_...`). O modo global `Communications__Delivery__Mode` controla o percurso global/email; SMS usa a conta configurada no Admin. Sem configuração completa, o canal falha fechado. Redirects HTTP estão sempre desligados no cliente Resend. Cada envio leva a tag `gf-message` com o ID da outbox e uma chave de idempotência igual a esse ID.

O email de acesso usa o mesmo transporte, destinatários autorizados e bloqueio por falhas. Para estes links, a utilização total após o envio tem de caber em metade de cada quota diária de email (empresa e plataforma, arredondada para baixo). As mensagens operacionais podem usar a capacidade restante até ao limite integral. O Resend não injeta monitorização de cliques e aberturas por omissão; confirmar essa configuração e definir `PatientPortal__EmailTrackingDisabled=true` para autorizar o envio destes links (a antiga `PatientPortal__MailgunTrackingDisabled` já não tem efeito). O envio é imediato. O link de acesso não entra na outbox nem no histórico de comunicações. Em caso de resultado ambíguo, não há repetição automática.

| Salvaguarda | Configuração / comportamento |
| --- | --- |
| Lista de testes | `Communications:RestrictRecipients=true` e `AllowedRecipients:0..n`; lista vazia não permite ninguém |
| Chave persistente | `Communications:RecipientHashKey`, pelo menos 32 caracteres, estável e conservada nos backups |
| Quotas UTC | No email, `Communications:Limits:EmailsPerOrganizationPerDay` e `EmailsPlatformPerDay`. No SMS, os limites em créditos vêm da conta guardada. Valores ausentes ou inválidos bloqueiam o envio; a configuração exige limites explícitos (desvio do Admin em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md#outras-pendências)). O teto global das quotas persistidas abrange a instalação. |
| Fornecedor em falha | `ProviderFailuresBeforeBlocking` (5) e `ProviderBlockMinutes` (15), sob `Communications:Limits`; bloqueio temporário persistente |
| Saldo baixo | `Communications:LowSmsCredits`; saldo, data e falhas visíveis no painel, sem enviar SMS de alerta |

Reserva persiste dia UTC/unidades; só prova de não chegada ao fornecedor devolve unidades, atomicamente com estado. Nova tentativa revalida capacidade; Unknown conserva débito.

Se a libertação de quota falhar, uma nova tentativa só reutiliza a reserva se o dia UTC e as unidades coincidirem. Uma alteração do dia ou do custo substitui a reserva e acerta os dois contadores na mesma transação, se houver quota disponível.

Reservas pré-SmsQuotaAndRequestIdempotency: Units=NULL; custo/segmentos/saldo atuais não reconstituem débito. Conservar a reserva e impedir nova tentativa com esse débito por confirmar. Uma falha terminal pré-envio regista IDs mensagem/empresa para reconciliação com communications.send_quota_usage/dia original. O uso fica nesse dia e a quota seguinte fica disponível para as restantes mensagens. A retenção segue a política existente.

`RecipientGuard` reserva contacto e cliente por empresa/canal, com intervalo mínimo de 60 segundos medido pelo PostgreSQL. Contacto, cliente e evento são resolvidos pelo servidor e persistidos como HMAC. A reserva do evento impede a repetição mesmo que mudem o contacto e o cliente. Quando o bloqueio de um lembrete SMS ou aniversário resulta apenas de intervalos confirmados, o envio é adiado até ao fim do último intervalo e ajustado à janela e ao prazo útil, sem consumir uma tentativa. Uma falha ambígua conserva a reserva.

Carteira legada: ledger imutável, único mensagem/tipo, reservas/acertos/devoluções transacionais. Conta uSendit guardada usa saldo do fornecedor, sem atribuição interna adicional.

O monitor horário, a atualização pedida no painel e a leitura agendada pela outbox usam `SmsBalanceRefresh`. Antes de chamar `AuthenticateUser` (timeout de cinco segundos), uma operação atómica grava o início da tentativa, o identificador e a validade da reserva (15 segundos). O resultado só pode ser gravado por essa tentativa enquanto a reserva estiver válida. A leitura é associada ao ID e à versão da configuração guardada. Uma falha conserva o último valor da mesma revisão e regista um código interno. A troca de conta invalida a leitura anterior e permite a primeira tentativa após terminar qualquer leitura em curso. O monitor agrupa os pedidos dos lotes em memória e o ciclo horário retoma as leituras após reinício.

`GET /api/communications/summary` e `GET /api/communications/sms-balance` leem o estado gravado. `POST /api/communications/sms-balance/refresh` inclui `refreshDeferred` quando a atualização foi adiada. `refreshInProgress` indica uma leitura em curso e `nextRefreshAt` o fim do intervalo de espera. Durante a leitura, o painel volta a consultar o estado gravado. Os campos `smsBalanceReadAt` e `smsBalanceCheckedAt` indicam a última leitura bem-sucedida e o início da última tentativa. `smsBalanceStatus` é `ok`, `falhou` ou `desconhecido`, acompanhado de uma mensagem PT-PT quando aplicável.

Ajuste Admin: ID de pedido, saldo e movimento na mesma transação; repetir na empresa devolve saldo pós-movimento original. Mesmo ID com operador/valor/motivo diferente: 409.

Criar modelo: Idempotency-Key UUID conservado pela UI ao repetir. Mesmo gabinete/dados devolve modelo original e uma auditoria; dados diferentes com mesma chave: 409. Clientes antigos sem cabeçalho continuam suportados.

## Segurança e preferências

- Envio desligado/incompleto não produz sucesso nem identificadores simulados. `ExternalHttpSafety` só permite HTTPS para o fornecedor de um canal explicitamente pronto, nos clientes criados por `IHttpClientFactory`. O cliente `USenditCredentials` permite testar credenciais nos hosts uSendit permitidos sem exigir um canal pronto. Não acrescentar transportes alternativos com `new HttpClient`, SMTP ou sockets para contornar a barreira.
- `GET /api/communications/{summary,health,logs,settings,templates}` permite Admin e Receção com sessão, módulo e gabinete autorizado. Alterar definições/modelos exige Admin e CSRF. Novos endpoints de funcionário são bloqueados por omissão. A API não expõe envio manual de campanhas.
- O pedido de atualização do saldo exige a mesma autorização do resumo e CSRF.
- Preferências têm versão, autor e auditoria. As regras de consentimento e recusa estão em [SMS-REGRAS-PRODUTO.md](SMS-REGRAS-PRODUTO.md).
- Após conflito de versão, o formulário de preferências parte da versão atual e reaplica as escolhas locais por campo. Quando há uma escolha local e uma alteração concorrente no mesmo campo, o operador confirma o valor a aplicar antes de guardar.
- Mudar o modelo de um evento automático para outro canal exige confirmação do impacto na entrega. Durante a atualização de modelos ou definições após conflito, a edição e a gravação desse formulário ficam bloqueadas até terminar a leitura.
- O planeamento e a anonimização usam o mesmo lock transacional por paciente. Antes do HTTP o dispatcher verifica a anonimização e persiste o destinatário efetivo. Ver o [alcance da anonimização](PACIENTES-ORGANIZACAO-API.md#alcance-da-anonimização).
- Números são normalizados para E.164; um móvel português de nove dígitos pode ser reconhecido como `+351`. Não adivinhar outros países. O guard recebe um contacto internacional explícito já resolvido.
- Logs, auditoria e callbacks não expõem conteúdo clínico, contactos ou segredos. O mecanismo evita repetição indevida; não promete entrega exatamente uma vez numa rede externa.

## Relatórios Resend

Eventos `email.delivered`, `email.bounced` e `email.complained`: `https://<dominio>/webhooks/communications/resend` (fora de `/api`, porque o middleware antiforgery exige CSRF em todos os POST sob `/api`). O corpo é lido em bytes exatos antes de qualquer decodificação. Assinatura Svix: HMAC-SHA256 de `{svix-id}.{svix-timestamp}.{corpo exato}` com a chave Base64 de `Resend__WebhookSigningSecret` ou de um segredo `whsec_...` guardado no Admin por organização (`whsec_...`), aceitando qualquer entrada `v1,` do cabeçalho `svix-signature` em tempo constante; janela de ±5 minutos; sem cookies/CSRF. Correlação pela tag `gf-message` (objeto ou lista `name`/`value`). Referência: [webhooks Resend/Svix](https://resend.com/docs/webhooks/introduction).

Assinatura inválida, timestamp fora da janela ou cabeçalhos em falta devolvem 401, signing secret ausente ou inválido 503, envelope inválido 400; evento válido aplicado/ignorado 200. Validam-se contacto (ou a sua impressão HMAC após anonimização) e ID; eventos sem a tag `gf-message` são ignorados porque a conta Resend pode ser partilhada. Processing/Accepted/Unknown podem avançar; um `email.complained` ou `email.bounced` recebido depois de `Delivered` conserva a evidência de entrega e regista o erro terminal em `LastError`. Eventos atrasados não regridem estados terminais nem são sobrescritos pelo dispatcher.

Recibos persistem hashes de `svix-id`/payload, sem payload/contactos. Corpo limitado a 65 536 bytes. ID reutilizado com outro conteúdo devolve 401; o recibo e a atualização da outbox gravam-se na mesma transação.

SMS tem reconciliação de aceitação; a entrega final via DR Forwarder não está integrada. A prova real continua a exigir receção no telemóvel e os identificadores do fornecedor.

## Aniversários

Sem XD, o aniversário dá preferência ao gabinete da marcação não pendente e não cancelada com início mais recente, se tiver SMS e aniversários ativos. Caso contrário, pode ser planeado por outro gabinete elegível. A regra de produto das 12:00 no fuso do gabinete mantém-se; o silêncio para campanhas (`QuietHours`) não se aplica ao aniversário.

Se a data corrigida corresponder a um dia posterior e a mensagem anterior já tiver falhado antes do pedido ao fornecedor (`SubmissionStarted = false` e `AnySubmissionStarted = false`), o planeador pode reagendar a mesma linha anual depois de expirar a janela original. Volta a verificar a ficha, o gabinete e as preferências. Mensagens aceites, incertas ou sem prova persistida mantêm a proteção anual. Um débito na carteira legada mantém também essa proteção, pois o movimento é único por mensagem. `SubmissionStarted` cobre a claim atual; `AnySubmissionStarted` conserva a evidência de qualquer tentativa do evento anual, mesmo depois de uma recusa HTTP 429 e de outra claim. Os registos anteriores à migration `BirthdaySubmissionEvidence` ficam com evidência anual desconhecida e não são reagendados.

## Retenção e verificação

Outbox terminada: 180 dias por omissão (`Retention:OutboxDays`); aniversários pelo menos 370. Pendentes/em processamento/desconhecidas não são purgadas. As desconhecidas encerradas pelo operador perdem contacto, nome, assunto, texto e erro no mesmo prazo, conservam a linha e os identificadores e deixam de reter reservas. Reservas ficam pelo menos o maior de 370 e OutboxDays, conservando proteção quando há mensagens antigas por tratar/reconciliar na mesma empresa/canal. Quotas guardam cerca de 35 dias.

Ver [testes](TESTES.md) e [provas e pendências](ESTADO-PRODUTO.md).
