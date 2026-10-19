# Módulo de comunicações

SMS e email transacionais do GabineteFlow: confirmações, lembretes, alterações e cancelamentos de consultas, com modelos por gabinete, regras de envio, carteira de créditos SMS e histórico. **Os envios reais continuam desligados** (`CommunicationDeliveryPolicy.SendingEnabled => false`); este documento descreve o que existe e o que falta para os ligar.

## Onde está cada coisa

| Responsabilidade | Onde |
|---|---|
| Regras puras: variáveis dos modelos, segmentos SMS, política (canal, licença, preferências, finalidade, silêncio), definições por gabinete, planeamento de notificações de consultas, contratos de fornecedores/créditos/cooldown/gate | `backend/src/GabineteFlow.Communications` (só depende de `Domain`) |
| Fila e histórico (`outbox_messages`), modelos (`MessageTemplates`), definições (`CommunicationSettings`), preferências do paciente | `ApplicationDbContext` (filtros EF + RLS por organização/gabinete) |
| Ligação à Agenda | `Infrastructure/Communications/AppointmentNotificationInterceptor` — no mesmo `SaveChanges` da consulta |
| Envio | `Infrastructure/Communications/OutboxProcessorService` (só alojado quando o gate está aberto) |
| uSendit | `Infrastructure/Communications/UsenditSmsGateway` |
| Mailgun | `Infrastructure/Communications/MailgunEmailGateway` |
| Carteira de créditos SMS | `admin.sms_wallets` + `admin.sms_ledger`, `Admin.Core/Credits/SmsCreditService`; página Admin **Créditos SMS** |
| Intervalo/duplicados por destinatário | `admin.communication_reservations` (`CommunicationRecipientGuard`, ver `SEGURANCA-COMUNICACOES.md`) |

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
   - `Unknown`: timeout ou resposta ambígua; **nunca reenviado automaticamente** (especificação uSendit, secção 7). A cada 5 minutos, `GetPartnerEvents` com o nosso id: encontrado → `Accepted`; sem registo → `Failed` e créditos devolvidos.
   - `Delivered` fica reservado para relatórios de entrega (DR Forwarder, ainda não integrado).

## uSendit (especificação v2.3.2 + WSDL `http://api.usendit.pt/v2/`)

- Conta única da plataforma; credenciais só em configuração: `USendit__Username`, `USendit__Password`. Por omissão usa o **sandbox** (`https://apitest.usendit.pt/v2/remoteusendit.asmx`, credenciais próprias pedidas à Sendit); produção exige `USendit__Endpoint=https://api.usendit.pt/v2/remoteusendit.asmx`.
- `SendMessage` e `GetPartnerEvents` por HTTPS POST (binding `HttpPost` do WSDL). `partnerEventId` = `partnerMsgId` = id da mensagem na outbox, para reconciliar.
- MSISDN com indicativo, sem `+`/`00`; guardamos E.164 e nunca adivinhamos o país (um número sem `+351` não recebe SMS).
- Remetente: até 11 letras/números ou 16 dígitos e **tem de estar autorizado na conta** (senão `SENDER_NOT_ALLOWED`).
- Preço: 1 crédito por segmento em Portugal, 4 no estrangeiro (`USendit__CreditsPerSegmentPortugal`, `USendit__CreditsPerSegmentInternational`). Acentos como «á», «ã», «ç» passam o SMS a UCS-2: 70 caracteres por SMS (67 por parte).
- Não documentado na API pública e por isso **não usado**: subutilizadores e transferências de créditos. A carteira por organização é interna; o saldo real da conta tem de cobrir a soma atribuída.

## Carteira de créditos

Cada movimento é uma linha imutável em `admin.sms_ledger` (`Credit`, `Debit`, `Reserve`, `Refund`, `Settle`); `(MessageId, Kind)` é único, por isso reservar, devolver ou acertar a mesma mensagem duas vezes não tem efeito. As operações correm em transações próprias com bloqueio da linha da carteira: 40 reservas simultâneas com saldo 10 dão exatamente 10 envios. Uma reserva devolvida nunca é reutilizada.

## Preferências e consentimento

No paciente: `TransactionalSmsAllowed`, `TransactionalEmailAllowed` (confirmações/lembretes), `PromotionalSmsConsent`, `PromotionalEmailConsent` (campanhas), com data e autor da última alteração. Começam desligadas: ninguém recebe mensagens sem autorização registada. Paciente inativo/anonimizado não recebe nada. O período de silêncio aplica-se só a mensagens promocionais (adiadas, não perdidas).

## Antes de ligar envios reais

Feito: reserva por destinatário no percurso real, uma tentativa por mensagem, desconhecido sem reenvio e com reconciliação (SMS), carteira por organização com reserva antes da chamada, desligar por gabinete (canais nas definições), sandbox por omissão, logs sem contactos nem segredos, testes de concorrência, reinício (mensagens interrompidas passam a `Unknown`) e indisponibilidade com fornecedores simulados.

Em falta (bloqueia a ativação):

- limites por período (ex.: SMS/dia por organização) e teto global da plataforma, também para email;
- lista de destinatários permitidos no sandbox/primeiro arranque;
- bloqueio temporário após falhas sucessivas do fornecedor (circuit breaker);
- `Unknown` de email fica para análise manual (o Mailgun não tem consulta equivalente a `GetPartnerEvents` neste adaptador);
- relatórios de entrega (DR Forwarder) para passar de `Accepted` a `Delivered`.

Ligar exige: credenciais de sandbox, os pontos acima, mudar `CommunicationDeliveryPolicy.SendingEnabled` numa alteração revista e aplicar as migrations `CommunicationsModule` (clínica) e `SmsCreditWallet` (admin).
