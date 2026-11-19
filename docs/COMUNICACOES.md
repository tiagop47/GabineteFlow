# Módulo de comunicações

Implementação: `backend/src/GabineteFlow.Communications`, com contratos públicos e implementação interna. SMS e email usam a mesma base da aplicação, no esquema `communications`. Regras de negócio em [SMS-REGRAS-PRODUTO.md](SMS-REGRAS-PRODUTO.md); configuração operacional em [SMS-ATIVACAO.md](SMS-ATIVACAO.md).

## Responsabilidades

| Área                                          | Implementação                                                                                                |
| --------------------------------------------- | ------------------------------------------------------------------------------------------------------------ |
| Modelos, definições, preferências e histórico | `Application/`, tabelas de modelos/definições, `recipient_preferences`, `outbox_messages`                    |
| Planeamento com a consulta                    | `Delivery/AppointmentNotificationInterceptor`, na mesma transação do negócio                                 |
| Recuperação e aniversários                    | `ReminderRecovery`, `BirthdayDispatcher`                                                                     |
| Envio e reconciliação                         | `OutboxProcessor`, gateways uSendit/Mailgun                                                                  |
| Saldo e retenção                              | `SmsBalanceMonitor`, `OutboxRetention`                                                                       |
| Limites e proteção contra repetição           | `SendSafeguards`, `RecipientGuard`, quotas/reservas persistentes                                             |
| Carteira interna legada                       | `SmsCreditService`, `sms_wallets`, `sms_ledger`; não substitui o saldo da conta uSendit configurada no Admin |

O host regista `AddCommunications`, integra o modelo EF e o interceptor da agenda, e fornece `ICommunicationsDatabase` e licenciamento. Há uma empresa por instalação; não existem escopos de tenant, filtros globais de empresa ou RLS. Todas as leituras/alterações mantêm âmbito explícito de empresa/gabinete. A carteira/reservas continuam a ser escritas apenas pelo módulo.

## Planeamento e estados

1. Criar/alterar/cancelar uma consulta planeia ou retira notificações na mesma gravação, com modelo e preferências atuais. O fornecedor não é contactado na transação da consulta.
2. A outbox PostgreSQL conserva `NextAttemptAt`, identificador estável e unicidade de empresa/canal/evento. A reclamação é atómica entre processos; uma mensagem não é enviada simultaneamente por dois workers.
3. Antes da chamada, revalidar licença, configuração, destinatário/contacto atual, data/estado, preferências, lista permitida, bloqueio do fornecedor, quotas, créditos aplicáveis e cooldown.
4. Uma chamada por tentativa. O identificador da outbox é usado para correlação/reconciliação. Reinício após possível envio não autoriza repeti-lo.

| Estado               | Significado                                                              |
| -------------------- | ------------------------------------------------------------------------ |
| Pending / Processing | Aguarda ou está reclamada pelo processador                               |
| Accepted             | Fornecedor aceitou; não é confirmação de entrega                         |
| Delivered            | Entrega confirmada por relatório válido suportado                        |
| Failed / Cancelled   | Falha terminal ou retirada antes do envio                                |
| Unknown              | Pode ter sido aceite; apenas reconciliar, nunca reenviar automaticamente |

`NotAttempted` só permite backoff quando há prova de que o pedido não chegou ao fornecedor. Uma ausência em `GetPartnerEvents` não prova ausência de envio. Mensagens por reconciliar mantêm proteção contra repetição; uma falha de uma mensagem não deve bloquear a reconciliação das restantes.

## Conta e configuração

A empresa usa o subutilizador uSendit cifrado do Admin, sem fallback para `USendit__*` do `.env` nem para a conta principal. O modo SMS da conta não ativa email. O [contrato recebido](USENDIT-SUBUTILIZADORES.md) descreve AuthenticateUser, HTTPS POST, identificadores persistentes, remetente e parâmetros do fornecedor; não é prova de acesso à conta real.

Email usa `Mailgun__ApiKey`, `Mailgun__Domain`, `Mailgun__FromEmail`, `Mailgun__BaseUrl` e `Mailgun__WebhookSigningKey`. O modo global `Communications__Delivery__Mode` controla o percurso global/email; SMS usa a conta configurada no Admin. Sem configuração completa, o canal falha fechado.

O email de acesso usa o mesmo transporte, destinatários autorizados e bloqueio por falhas. Para estes links, a utilização total após o envio tem de caber em metade de cada quota diária de email (empresa e plataforma, arredondada para baixo). As mensagens operacionais podem usar a capacidade restante até ao limite integral. No domínio de envio Mailgun, desligar a monitorização de cliques e aberturas e configurar `PatientPortal__MailgunTrackingDisabled=true` para autorizar o envio destes links. O envio é imediato. O link de acesso não entra na outbox nem no histórico de comunicações. Em caso de resultado ambíguo, não há repetição automática.

| Salvaguarda         | Configuração / comportamento                                                                                                                                                       |
| ------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Lista de testes     | `Communications:RestrictRecipients=true` e `AllowedRecipients:0..n`; lista vazia não permite ninguém                                                                               |
| Chave persistente   | `Communications:RecipientHashKey`, pelo menos 32 caracteres, estável e conservada nos backups                                                                                      |
| Quotas UTC          | `Communications:Limits:SmsCreditsPerOrganizationPerDay`, `SmsCreditsPlatformPerDay`, `EmailsPerOrganizationPerDay`, `EmailsPlatformPerDay`; ausentes/inválidas valem 0 e bloqueiam |
| Fornecedor em falha | `ProviderFailuresBeforeBlocking` (5) e `ProviderBlockMinutes` (15), sob `Communications:Limits`; bloqueio temporário persistente                                                   |
| Saldo baixo         | `Communications:LowSmsCredits`; saldo, data e falhas visíveis no painel, sem enviar SMS de alerta                                                                                  |

Quotas SMS contam créditos, não garantem quantidade de mensagens. Atingir quota diária pode adiar até ao dia seguinte, respeitando a expiração do evento; saldo esgotado é falha terminal pelas regras de produto.

`RecipientGuard` reserva contacto e cliente por empresa/canal, com intervalo mínimo de 60 segundos. Contacto, cliente e evento são resolvidos pelo servidor e persistidos como HMAC; não guardar o telefone/email na reserva. Mesmo evento não volta a ser enviado por mudar o contacto. Falha ambígua nunca liberta a reserva para reenvio.

A carteira interna mantém ledger imutável, unicidade por mensagem/tipo e reservas/acertos/devoluções transacionais. O percurso de conta uSendit guardada usa o saldo do fornecedor e não exige uma segunda atribuição interna.

## Segurança e preferências

- Envio desligado/incompleto não produz sucesso nem identificadores simulados. `ExternalHttpSafety` só permite HTTPS para o fornecedor de um canal explicitamente pronto, nos clientes criados por `IHttpClientFactory`. Não acrescentar transportes alternativos com `new HttpClient`, SMTP ou sockets para contornar a barreira.
- Gerir modelos/definições exige Admin, sessão, CSRF, módulo e âmbito do gabinete. Novos endpoints de funcionário ficam bloqueados por omissão. Não há endpoint de envio manual/campanhas que possa contornar este percurso.
- Preferências têm versão, autor e auditoria. Anonimização retira autorizações na mesma transação. Campanhas mantêm consentimento próprio; lembretes/aniversários aplicam as decisões do produto, incluindo a recusa.
- A anonimização remove as cópias identificadoras das mensagens de consultas/aniversários, preservando estados e identificadores de reconciliação. Inserção e remoção partilham um lock transacional por paciente; antes do HTTP, o dispatcher confirma que a mensagem ainda não foi anonimizada e persiste o destinatário efetivo. Resultados de workers antigos não repõem contactos. O email conserva apenas HMAC por mensagem para validar relatórios assinados; não é exposto no histórico. Alcance e limitações em [Pacientes](PACIENTES-ORGANIZACAO-API.md#alcance-da-anonimização).
- Números são normalizados para E.164; um móvel português de nove dígitos pode ser reconhecido como `+351`. Não adivinhar outros países. O guard recebe um contacto internacional explícito já resolvido.
- Logs, auditoria e callbacks não expõem conteúdo clínico, contactos ou segredos. O mecanismo evita repetição indevida; não promete entrega exatamente uma vez numa rede externa.

## Relatórios Mailgun

Eventos Delivered e Permanent failure: `https://<dominio>/webhooks/communications/mailgun`. HMAC-SHA256 com `Mailgun__WebhookSigningKey`, diferente da API key; sem cookies/CSRF. Correlação por `v:gf-message`. Referências: [assinaturas](https://documentation.mailgun.com/docs/mailgun/user-manual/webhooks/securing-webhooks) e [payloads](https://documentation.mailgun.com/docs/mailgun/user-manual/webhooks/webhook-payloads).

Assinatura inválida devolve 401, signing key ausente 503, envelope inválido 400; evento válido aplicado/ignorado 200. Validam-se domínio, contacto (ou a sua impressão HMAC após anonimização) e ID. Processing/Accepted/Unknown podem avançar; eventos atrasados não regridem estados terminais nem são sobrescritos pelo dispatcher. Test mode não conta como entrega real; falhas temporárias não geram outro envio pela aplicação.

Recibos persistem hashes de token/payload, sem payload/contactos. Token repetido com outro conteúdo é recusado; retenção de dois dias. Assinaturas com mais de 24 horas ou cinco minutos no futuro são recusadas.

SMS tem reconciliação de aceitação; a entrega final via DR Forwarder não está integrada. A prova real continua a exigir receção no telemóvel e os identificadores do fornecedor.

## Retenção e verificação

Outbox terminada: 180 dias por omissão (`Retention:OutboxDays`); aniversários pelo menos 370. Pendentes/em processamento/desconhecidas não são purgadas. Reservas ficam pelo menos o maior de 370 e OutboxDays, conservando proteção quando há mensagens antigas por tratar/reconciliar na mesma empresa/canal. Quotas guardam cerca de 35 dias; recibos de webhook dois dias.

Testes e fixtures em `Infrastructure.Integration.Tests` usam fornecedores substituídos e bases isoladas. Preflight não contacta o fornecedor. Provas reais e limitações atuais em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
