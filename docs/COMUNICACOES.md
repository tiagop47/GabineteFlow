# Módulo de comunicações

SMS e email transacionais do GabineteFlow: confirmações, lembretes, alterações e cancelamentos de consultas, com modelos por gabinete, regras de envio, carteira de créditos SMS e histórico. **Os envios reais continuam desligados** (`CommunicationDeliveryPolicy.SendingEnabled => false`); este documento descreve o que existe e o que falta para os ligar.

## Onde está cada coisa

Um só módulo, `backend/src/GabineteFlow.Communications`, com tudo o que é email, SMS e marketing. Depende só de `Domain`; a implementação é `internal` e os outros projetos veem apenas os contratos públicos (`CommunicationsArchitectureTests` falha se isto mudar). Uma só base de dados: as tabelas do módulo estão no esquema `communications`.

| Responsabilidade | Onde (dentro do módulo) | Tabelas (`communications.`) |
|---|---|---|
| Regras puras: variáveis dos modelos, segmentos SMS, política (canal, licença, preferências, finalidade, silêncio), planeamento de notificações de consultas | raiz do projeto | — |
| Modelos de mensagem, definições por gabinete, preferências/consentimento do paciente, painel e histórico | `Application/` (`IMessageTemplateService`, `ICommunicationSettingsService`, `IRecipientPreferencesService`, `ICommunicationsService`) | `MessageTemplates`, `CommunicationSettings`, `recipient_preferences`, `outbox_messages` |
| Ligação à Agenda | `Delivery/AppointmentNotificationInterceptor` — no mesmo `SaveChanges` da consulta | `outbox_messages` |
| Envio, reconciliação e limpeza | `Delivery/OutboxProcessor` (só alojado quando o gate está aberto), `Delivery/OutboxRetention` | `outbox_messages` |
| uSendit / Mailgun | `Delivery/UsenditSmsGateway`, `Delivery/MailgunEmailGateway`; barreira HTTP `Delivery/ExternalHttpSafety` | — |
| Carteira de créditos SMS | `Credits/SmsCreditService` (`ISmsCreditAdministration` para a página Admin **Créditos SMS**) | `sms_wallets`, `sms_ledger` |
| Intervalo/duplicados por destinatário | `Delivery/RecipientGuard` (ver `SEGURANCA-COMUNICACOES.md`) | `communication_reservations` |

Os anfitriões só tocam em `CommunicationsModule`:

- `services.AddCommunications(configuration, CommunicationsHost.Api | Admin, connectionString)` — a API clínica compõe tudo; o painel Admin só a carteira;
- `model.ApplyCommunications(organizationOwned, clinicOwned)` — tabelas do módulo no modelo da aplicação; o anfitrião aplica os seus filtros de organização/gabinete;
- `options.UseCommunications(sp)` — gancho de `SaveChanges` da agenda.

O anfitrião fornece três portas: `ICommunicationsDatabase` (o `DbContext` da clínica, para mensagens e consulta na mesma transação), `ICommunicationsTenantScope` (organização fora de pedidos HTTP) e `ICommunicationsLicensing` (módulo «Communications» contratado). As tabelas transacionais têm filtros EF e RLS por organização/gabinete; a carteira e as reservas são livros da plataforma, escritos só pelo módulo em ligações próprias.

Não há Hangfire nem event bus: a outbox em PostgreSQL já dá fila persistente, agendamento (`NextAttemptAt`), concorrência entre instâncias (`FOR UPDATE SKIP LOCKED`) e consistência transacional com a consulta.

## Fluxo

1. A receção marca, altera, cancela ou aceita um pedido online. O interceptor deteta a alteração da consulta e, se o envio estiver ligado, planeia as mensagens com as definições do gabinete, o modelo escolhido para o evento, as preferências do paciente e a licença do módulo. As mensagens entram na outbox **na mesma transação** da consulta; um fornecedor em baixo nunca impede a marcação.
2. Alterar ou cancelar retira (`Cancelled`) as mensagens ainda pendentes dessa consulta (ex.: o lembrete da hora antiga). Cada alteração tem um evento próprio (`appointment:{id}:v{versão}:{tipo}`).
3. O processador reclama mensagens vencidas e, para cada uma, dentro da organização dela:
   - volta a verificar as regras (um lembrete planeado há dias respeita as definições e preferências de hoje);
   - reserva os créditos SMS (segmentos × créditos por segmento); sem créditos fica em espera;
   - reserva o intervalo por destinatário/evento; se estiver dentro do intervalo, espera (a reserva de créditos mantém-se);
   - faz **uma** chamada ao fornecedor.
4. Resultado:
   - `Accepted`: aceite pelo fornecedor (não é entrega confirmada); créditos acertados com o que a uSendit diz ter cobrado (`CreditsSpent`).
   - `Failed`: recusado ou não enviado; créditos devolvidos.
   - `Unknown`: timeout, ligação interrompida ou resposta ambígua; **nunca reenviado automaticamente** (especificação uSendit, secção 7). Só conta como "nada saiu" (`NotAttempted`) uma ligação que nunca chegou a existir: DNS, recusada, rede/anfitrião inalcançável ou falha de TLS. A cada 5 minutos, `GetPartnerEvents` com o nosso id: encontrado → `Accepted`. **Sem registo continua `Unknown`, com os créditos reservados**: a especificação não garante que a pesquisa seja imediata, por isso a ausência não prova que não saiu. Fica para revisão manual se nunca aparecer.
   - `Delivered` fica reservado para relatórios de entrega (DR Forwarder, ainda não integrado).

## uSendit (especificação v2.3.2 + WSDL `http://api.usendit.pt/v2/`)

- Conta única da plataforma; credenciais só em configuração: `USendit__Username`, `USendit__Password`. Por omissão usa o **sandbox** (`https://apitest.usendit.pt/v2/remoteusendit.asmx`, credenciais próprias pedidas à Sendit); produção exige `USendit__Endpoint=https://api.usendit.pt/v2/remoteusendit.asmx`.
- `SendMessage` e `GetPartnerEvents` por HTTPS POST (binding `HttpPost` do WSDL). `partnerEventId` = `partnerMsgId` = id da mensagem na outbox, para reconciliar.
- MSISDN com indicativo, sem `+`/`00`; guardamos E.164 e nunca adivinhamos o país (um número sem `+351` não recebe SMS).
- Remetente: até 11 letras/números ou 16 dígitos e **tem de estar autorizado na conta** (senão `SENDER_NOT_ALLOWED`).
- Preço: a especificação dá 1 crédito por segmento em Portugal e 4 no estrangeiro **como exemplo**, não como preço garantido da conta. Por isso `USendit__CreditsPerSegmentPortugal` e `USendit__CreditsPerSegmentInternational` são **obrigatórios**: sem os dois, nenhum SMS sai (`Failed`, sem reservar créditos). Confirma-os com a Sendit para a tua conta. A carteira interna não está sincronizada com o saldo real da uSendit. Acentos como «á», «ã», «ç» passam o SMS a UCS-2: 70 caracteres por SMS (67 por parte).
- Não documentado na API pública e por isso **não usado**: subutilizadores e transferências de créditos. A carteira por organização é interna; o saldo real da conta tem de cobrir a soma atribuída.

## Carteira de créditos

Cada movimento é uma linha imutável em `communications.sms_ledger` (um trigger recusa `UPDATE`/`DELETE`) (`Credit`, `Debit`, `Reserve`, `Refund`, `Settle`); `(MessageId, Kind)` é único, por isso reservar, devolver ou acertar a mesma mensagem duas vezes não tem efeito. As operações correm em transações próprias com bloqueio da linha da carteira: 40 reservas simultâneas com saldo 10 dão exatamente 10 envios. Uma reserva devolvida nunca é reutilizada.

## Preferências e consentimento

Em `communications.recipient_preferences`, por organização e paciente (já não no próprio paciente): `TransactionalSmsAllowed`, `TransactionalEmailAllowed` (confirmações/lembretes), `PromotionalSmsConsent`, `PromotionalEmailConsent` (campanhas), com data, autor e versão próprios; cada autorização dada ou retirada fica na auditoria (`Patient.<autorização>.Granted/Revoked`). A anonimização retira todas na mesma transação. Começam desligadas: ninguém recebe mensagens sem autorização registada. Paciente inativo/anonimizado não recebe nada. O período de silêncio aplica-se só a mensagens promocionais (adiadas, não perdidas).

## Antes de ligar envios reais

Feito: reserva por destinatário no percurso real, uma tentativa por mensagem, desconhecido sem reenvio e com reconciliação (SMS), carteira por organização com reserva antes da chamada, desligar por gabinete (canais nas definições), sandbox por omissão, logs sem contactos nem segredos, testes de concorrência, reinício (mensagens interrompidas passam a `Unknown`) e indisponibilidade com fornecedores simulados.

Barreiras antes da chamada ao fornecedor (`Delivery/SendSafeguards`, contadores em PostgreSQL, atómicos entre instâncias), pela ordem do processador: regras → destinatário permitido → fornecedor não bloqueado → limites diários → créditos → intervalo por destinatário → envio.

| Barreira | Configuração (omissão) | Quando atua |
|---|---|---|
| Destinatários permitidos | `Communications:RestrictRecipients` (`true`), `Communications:AllowedRecipients:0..n` (números com indicativo ou emails) | Restrito por omissão: sem lista, ninguém recebe. Fora da lista → `Failed` sem reservar créditos. Para abrir a todos: `RestrictRecipients=false`, numa decisão explícita. |
| Limites diários (dia UTC) | `Communications:Limits:SmsCreditsPerOrganizationPerDay`, `EmailsPerOrganizationPerDay`, `SmsCreditsPlatformPerDay`, `EmailsPlatformPerDay` (todos `0` se ausentes ou inválidos; configurar explicitamente) | SMS conta créditos, email conta mensagens; organização e plataforma em conjunto (tudo ou nada). Atingido → adiada para o dia seguinte, sem contar tentativa. Uma nova tentativa da mesma mensagem não conta duas vezes. `0` fecha o canal. Tabelas `send_quotas`, `send_quota_usage`. |
| Circuit breaker | `Communications:Limits:ProviderFailuresBeforeBlocking` (5), `ProviderBlockMinutes` (15) | Respostas `Unknown`/`NotAttempted` seguidas bloqueiam o canal; mensagens adiadas até ao fim do bloqueio. Uma resposta (aceite ou recusada) desbloqueia. Depois do bloqueio, uma nova falha volta a bloquear logo. Tabela `provider_health`. |

Em falta (bloqueia a ativação):

- credenciais de sandbox uSendit e remetente autorizado na conta;
- `Unknown` de email fica para análise manual (o Mailgun não tem consulta equivalente a `GetPartnerEvents` neste adaptador);
- relatórios de entrega (DR Forwarder) para passar de `Accepted` a `Delivered`.

Ligar exige: credenciais de sandbox, a lista de destinatários permitidos com os teus contactos de teste, os pontos acima, mudar `CommunicationDeliveryPolicy.SendingEnabled` numa alteração revista e aplicar as migrations `CommunicationsModule` e `CommunicationsSchema` (clínica) e `SmsCreditWallet` e `CommunicationsLeaveAdmin` (admin) e `CommunicationsSafeguards` (clínica), seguidas de `permissoes-runtime.sh` (permissões no esquema `communications`). `CommunicationsSchema` move as tabelas com as linhas (preferências copiadas do paciente, carteira e reservas do esquema admin); `CommunicationsLeaveAdmin` só apaga as cópias admin depois de existirem as do módulo, por isso a ordem das duas APIs não importa (`CommunicationsSchemaMigrationTests`).
