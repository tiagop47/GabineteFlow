# Módulo de comunicações

Implementação: `backend/src/GabineteFlow.Communications`, com contratos públicos e implementação interna. SMS e email usam a mesma base da aplicação, no esquema `communications`. Regras de negócio em [SMS-REGRAS-PRODUTO.md](SMS-REGRAS-PRODUTO.md); configuração operacional em [SMS-ATIVACAO.md](SMS-ATIVACAO.md).

## Responsabilidades

| Percurso | Implementação |
| --- | --- |
| Modelos, definições, preferências e histórico | `Application/`, tabelas de modelos/definições, `recipient_preferences`, `outbox_messages` |
| Planeamento com a consulta | `Delivery/AppointmentNotificationInterceptor`, na mesma transação do negócio |
| Recuperação e aniversários | `ReminderRecovery`, `BirthdayDispatcher` |
| Envio e reconciliação | `OutboxProcessor`, gateways uSendit/Resend |
| Saldo e retenção | `SmsBalanceMonitor`, `OutboxRetention` |
| Limites e proteção contra repetição | `SendSafeguards`, `RecipientGuard`, quotas/reservas persistentes |
| Carteira interna legada | `SmsCreditService`, `sms_wallets`, `sms_ledger`; não substitui o saldo da conta uSendit configurada no Admin |

O host regista `AddCommunications`, integra o modelo EF e o interceptor da agenda, e fornece `ICommunicationsDatabase` e licenciamento. Todas as leituras e escritas mantêm âmbito explícito de empresa/gabinete. Só o módulo escreve carteira e reservas.

## Planeamento e estados

1. Criar, alterar ou cancelar uma consulta planeia ou retira notificações na mesma gravação. O fornecedor fica fora da transação da consulta. Uma falha na leitura da conta SMS não deve impedir a gravação da consulta, a retirada de mensagens pendentes anteriores nem o planeamento do canal de email.
2. A outbox PostgreSQL conserva `NextAttemptAt`, identificador estável e unicidade de empresa/canal/evento. A reclamação é atómica entre processos; uma mensagem não é enviada simultaneamente por dois workers.
3. Antes da chamada, revalidar licença, configuração, destinatário/contacto atual, data/estado, preferências, lista permitida, bloqueio do fornecedor, quotas, créditos aplicáveis e cooldown.
4. Uma chamada por tentativa, com timeout HTTP de 30 s nos clientes uSendit/Resend. O ID da outbox permite correlação e reconciliação. O processador considera uma reclamação abandonada após 15 minutos e espera pelo menos 5 minutos antes de uma tentativa de reconciliação. Reiniciar após possível envio mantém a proteção contra repetição.

| Estado | Significado |
| --- | --- |
| Pending / Processing | Aguarda ou está reclamada pelo processador |
| Accepted | Fornecedor aceitou; não é confirmação de entrega |
| Delivered | Entrega confirmada por relatório válido suportado |
| Failed / Cancelled | Falha terminal ou retirada antes do envio |
| Unknown | Pode ter sido aceite; apenas reconciliar, nunca reenviar automaticamente |

`NotAttempted` só permite nova tentativa quando há prova de que o pedido não chegou ao fornecedor ou foi recusado antes de ser agendado, como em HTTP 401, 403 ou 429. Os lembretes SMS e aniversários voltam à fila com intervalos de 1, 4, 16 e até 64 minutos, limitados às 08:00–21:00 no fuso do gabinete. Se a próxima tentativa já não couber antes do início atual da consulta ou da expiração do aniversário, a mensagem fica falhada e a receção pode contactar o paciente. Cada nova tentativa por `NotAttempted` incrementa o contador e o limite persistentes em conjunto, preservando as tentativas disponíveis para erros internos, eventos já reservados e conflitos cuja causa não foi confirmada. As novas tentativas pendentes aparecem em Comunicações e em Hoje, mesmo antes de vencer o próximo horário.

Uma ausência em `GetPartnerEvents` não prova ausência de envio. Mensagens por reconciliar mantêm proteção contra repetição; uma falha de uma mensagem não deve bloquear a reconciliação das restantes.

O registo persistente em `Processing` precede o pedido ao fornecedor. Se a gravação do resultado falhar, a recuperação de um processamento antigo só o pode mover para `Unknown`. Uma falha no registo de saúde do fornecedor conserva o resultado já conhecido. Os workers registam o tipo do erro e voltam a correr após o intervalo normal. Um `Retention:IntervalHours` inválido usa seis horas e gera um aviso. O intervalo configurável vai de 1 a 1193 horas devido ao limite dos temporizadores.

Se a leitura da conta SMS falhar, a alteração da consulta e a retirada dos avisos antigos continuam na mesma transação. Nesse evento, o planeamento é interrompido. O processo periódico volta a procurar o lembrete para o horário atual, enquanto ainda for possível cumprir as 24 horas.

## Conta e configuração

A API operacional lê a conta SMS pelo [contrato uSendit](USENDIT-SUBUTILIZADORES.md). No Admin, credenciais, remetente e parâmetros pertencem à empresa da instalação. O modo SMS da conta é independente do email.

Email usa o SDK oficial `Resend` sobre um `HttpClient` nomeado (`IHttpClientFactory`), criado por envio com as opções efetivas da conta. A conta Resend pode ser da organização (Admin → Integrações → Resend, cifrada como a uSendit) ou, na falta dela, a conta da plataforma: `Resend__ApiKey`, `Resend__FromEmail`, `Resend__FromName`, `Resend__ReplyTo`, `Resend__BaseUrl` e `Resend__WebhookSigningSecret` (segredo Svix `whsec_...`). O modo global `Communications__Delivery__Mode` controla o percurso global/email; SMS usa a conta configurada no Admin. Sem configuração completa, o canal falha fechado. Redirects HTTP estão sempre desligados no cliente Resend. Cada envio leva a tag `gf-message` com o ID da outbox e uma chave de idempotência igual a esse ID.

O email de acesso usa o mesmo transporte, destinatários autorizados e bloqueio por falhas. Para estes links, a utilização total após o envio tem de caber em metade de cada quota diária de email (empresa e plataforma, arredondada para baixo). As mensagens operacionais podem usar a capacidade restante até ao limite integral. O Resend não injeta monitorização de cliques e aberturas por omissão; confirmar essa configuração e definir `PatientPortal__EmailTrackingDisabled=true` para autorizar o envio destes links (a antiga `PatientPortal__MailgunTrackingDisabled` já não tem efeito). O envio é imediato. O link de acesso não entra na outbox nem no histórico de comunicações. Em caso de resultado ambíguo, não há repetição automática.

| Salvaguarda | Configuração / comportamento |
| --- | --- |
| Lista de testes | `Communications:RestrictRecipients=true` e `AllowedRecipients:0..n`; lista vazia não permite ninguém |
| Chave persistente | `Communications:RecipientHashKey`, pelo menos 32 caracteres, estável e conservada nos backups |
| Quotas UTC | No email, `Communications:Limits:EmailsPerOrganizationPerDay` e `EmailsPlatformPerDay`. No SMS, os limites em créditos vêm da conta guardada. Valores ausentes ou inválidos bloqueiam o envio; a configuração exige limites explícitos (desvio do Admin em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md#outras-pendências)). O teto global das quotas persistidas abrange a instalação. |
| Fornecedor em falha | `ProviderFailuresBeforeBlocking` (5) e `ProviderBlockMinutes` (15), sob `Communications:Limits`; bloqueio temporário persistente |
| Saldo baixo | `Communications:LowSmsCredits`; saldo, data e falhas visíveis no painel, sem enviar SMS de alerta |

Cada nova reserva guarda o dia UTC e as unidades debitadas. Quando há prova de que o pedido não chegou ao fornecedor, o processador devolve as unidades na mesma transação que grava o estado da mensagem. Uma nova tentativa volta a verificar a capacidade disponível. Resultados desconhecidos conservam o débito.

Reservas anteriores à migração `SmsQuotaAndRequestIdempotency` só guardam o dia e ficam com `Units = NULL`. O custo atual, os segmentos e o saldo da carteira não permitem apurar o débito original. O processador conserva a reserva e, numa falha terminal antes do envio, regista os identificadores da mensagem e da empresa para reconciliação. Na investigação, cruzar esses identificadores com `communications.send_quota_usage` e registar o dia original. A utilização permanece no dia original e a quota do dia seguinte é independente. A retenção remove os registos antigos conforme a política de quotas.

`RecipientGuard` reserva contacto e cliente por empresa/canal, com intervalo mínimo de 60 segundos medido pelo PostgreSQL. Contacto, cliente e evento são resolvidos pelo servidor e persistidos como HMAC. A reserva do evento impede a repetição mesmo que mudem o contacto e o cliente. Quando o bloqueio de um lembrete SMS ou aniversário resulta apenas de intervalos confirmados, o envio é adiado até ao fim do último intervalo e ajustado à janela e ao prazo útil, sem consumir uma tentativa. Uma falha ambígua conserva a reserva.

A carteira interna mantém ledger imutável, unicidade por mensagem/tipo e reservas/acertos/devoluções transacionais. O percurso de conta uSendit guardada usa o saldo do fornecedor e não exige uma segunda atribuição interna.

O formulário de ajustes do Admin envia um identificador de pedido gravado na mesma transação que o saldo e o movimento. A repetição do mesmo ajuste na empresa devolve o saldo após o movimento original. Reutilizar o identificador com outro operador, valor ou motivo devolve 409.

A criação de modelos aceita `Idempotency-Key` com um UUID e a UI conserva-o nas repetições do formulário. No mesmo gabinete, repetir os dados de criação devolve o mesmo modelo e mantém uma única entrada de auditoria. Reutilizar a chave com dados diferentes devolve 409. Clientes existentes podem continuar a criar modelos sem cabeçalho.

## Segurança e preferências

- Envio desligado/incompleto não produz sucesso nem identificadores simulados. `ExternalHttpSafety` só permite HTTPS para o fornecedor de um canal explicitamente pronto, nos clientes criados por `IHttpClientFactory`. O cliente `USenditCredentials` permite testar credenciais nos hosts uSendit permitidos sem exigir um canal pronto. Não acrescentar transportes alternativos com `new HttpClient`, SMTP ou sockets para contornar a barreira.
- `GET /api/communications/{summary,health,logs,settings,templates}` permite Admin e Receção com sessão, módulo e gabinete autorizado. Alterar definições/modelos exige Admin e CSRF. Novos endpoints de funcionário são bloqueados por omissão. A API não expõe envio manual de campanhas.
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

Sem XD, o aniversário dá preferência ao gabinete da marcação não pendente e não cancelada com início mais recente, se tiver SMS e aniversários ativos. Caso contrário, pode ser planeado por outro gabinete elegível. A regra de produto das 12:00 no fuso do gabinete mantém-se (ver [pendência sobre `QuietHours`](ESTADO-PRODUTO.md#outras-pendências)).

## Retenção e verificação

Outbox terminada: 180 dias por omissão (`Retention:OutboxDays`); aniversários pelo menos 370. Pendentes/em processamento/desconhecidas não são purgadas. Reservas ficam pelo menos o maior de 370 e OutboxDays, conservando proteção quando há mensagens antigas por tratar/reconciliar na mesma empresa/canal. Quotas guardam cerca de 35 dias.

Ver [testes](TESTES.md) e [provas e pendências](ESTADO-PRODUTO.md).
