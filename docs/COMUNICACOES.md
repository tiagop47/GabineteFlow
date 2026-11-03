# Módulo de comunicações

SMS e email transacionais do GabineteFlow: confirmações, lembretes, alterações e cancelamentos de consultas, com modelos por gabinete, regras de envio, carteira de créditos SMS e histórico. **Os envios ligam-se por configuração, não por código**: `Communications:Delivery:Mode` (Off por omissão) e, por canal, as credenciais e salvaguardas. Ver [Ligar SMS e email](#ligar-sms-e-email).

## Onde está cada coisa

Um só módulo, `backend/src/GabineteFlow.Communications`, com tudo o que é email, SMS e marketing. Depende só de `Domain`; a implementação é `internal` e os outros projetos veem apenas os contratos públicos (`CommunicationsArchitectureTests` falha se isto mudar). Uma só base de dados: as tabelas do módulo estão no esquema `communications`.

| Responsabilidade                                                                                                                                            | Onde (dentro do módulo)                                                                                                               | Tabelas (`communications.`)                                                             |
| ----------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------- |
| Regras puras: variáveis dos modelos, segmentos SMS, política (canal, licença, preferências, finalidade, silêncio), planeamento de notificações de consultas | raiz do projeto                                                                                                                       | —                                                                                       |
| Modelos de mensagem, definições por gabinete, preferências/consentimento do paciente, painel e histórico                                                    | `Application/` (`IMessageTemplateService`, `ICommunicationSettingsService`, `IRecipientPreferencesService`, `ICommunicationsService`) | `MessageTemplates`, `CommunicationSettings`, `recipient_preferences`, `outbox_messages` |
| Ligação à Agenda                                                                                                                                            | `Delivery/AppointmentNotificationInterceptor` — no mesmo `SaveChanges` da consulta                                                    | `outbox_messages`                                                                       |
| Envio, reconciliação e limpeza                                                                                                                              | `Delivery/OutboxProcessor` (só alojado quando o gate está aberto), `Delivery/OutboxRetention`                                         | `outbox_messages`                                                                       |
| uSendit / Mailgun                                                                                                                                           | `Delivery/UsenditSmsGateway`, `Delivery/MailgunEmailGateway`; barreira HTTP `Delivery/ExternalHttpSafety`                             | —                                                                                       |
| Carteira de créditos SMS                                                                                                                                    | `Credits/SmsCreditService` (`ISmsCreditAdministration` para a página Admin **Créditos SMS**)                                          | `sms_wallets`, `sms_ledger`                                                             |
| Intervalo/duplicados por destinatário                                                                                                                       | `Delivery/RecipientGuard` (ver `SEGURANCA-COMUNICACOES.md`)                                                                           | `communication_reservations`                                                            |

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
   - `Delivered`: email confirmado pelo webhook Mailgun; SMS continua `Accepted` até existir integração com o DR Forwarder da Sendit.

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

Em `communications.recipient_preferences`, por organização e paciente (já não no próprio paciente): `TransactionalSmsAllowed`, `TransactionalEmailAllowed` (confirmações/lembretes), `PromotionalSmsConsent`, `PromotionalEmailConsent` (campanhas), com data, autor e versão próprios; cada autorização dada ou retirada fica na auditoria (`Patient.<autorização>.Granted/Revoked`). A anonimização retira todas na mesma transação. Sem registo, os avisos sobre consultas seguem (decisão do utilizador de 01/11/2026) e as campanhas não; num registo existente, desligado significa recusa. Paciente inativo/anonimizado não recebe nada. Sem indicativo, só um telemóvel português (9 dígitos a começar por 9) é reconhecido e enviado como `+351…`. O período de silêncio aplica-se só a mensagens promocionais (adiadas, não perdidas).

## Salvaguardas de envio

Feito: reserva por destinatário no percurso real, uma tentativa por mensagem, desconhecido sem reenvio e com reconciliação (SMS), carteira por organização com reserva antes da chamada, desligar por gabinete (canais nas definições), sandbox por omissão, logs sem contactos nem segredos, testes de concorrência, reinício (mensagens interrompidas passam a `Unknown`) e indisponibilidade com fornecedores simulados.

Barreiras antes da chamada ao fornecedor (`Delivery/SendSafeguards`, contadores em PostgreSQL, atómicos entre instâncias), pela ordem do processador: regras → destinatário permitido → fornecedor não bloqueado → limites diários → créditos → intervalo por destinatário → envio.

| Barreira                  | Configuração (omissão)                                                                                                                                                                                     | Quando atua                                                                                                                                                                                                                                                                           |
| ------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Destinatários permitidos  | `Communications:RestrictRecipients` (`true`), `Communications:AllowedRecipients:0..n` (números com indicativo ou emails)                                                                                   | Restrito por omissão: sem lista, ninguém recebe. Fora da lista → `Failed` sem reservar créditos. Para abrir a todos: `RestrictRecipients=false`, numa decisão explícita.                                                                                                              |
| Limites diários (dia UTC) | `Communications:Limits:SmsCreditsPerOrganizationPerDay`, `EmailsPerOrganizationPerDay`, `SmsCreditsPlatformPerDay`, `EmailsPlatformPerDay` (todos `0` se ausentes ou inválidos; configurar explicitamente) | SMS conta créditos, email conta mensagens; organização e plataforma em conjunto (tudo ou nada). Atingido → adiada para o dia seguinte, sem contar tentativa. Uma nova tentativa da mesma mensagem não conta duas vezes. `0` fecha o canal. Tabelas `send_quotas`, `send_quota_usage`. |
| Circuit breaker           | `Communications:Limits:ProviderFailuresBeforeBlocking` (5), `ProviderBlockMinutes` (15)                                                                                                                    | Respostas `Unknown`/`NotAttempted` seguidas bloqueiam o canal; mensagens adiadas até ao fim do bloqueio. Uma resposta (aceite ou recusada) desbloqueia. Depois do bloqueio, uma nova falha volta a bloquear logo. Tabela `provider_health`.                                           |

Limitações conhecidas (não bloqueiam a ativação):

- Email `Unknown` é resolvido por webhook de entrega/falha definitiva. Sem callback, continua por confirmar e não é reenviado.
- SMS: o DR Forwarder ainda exige o contrato e método de autenticação da Sendit. O envio e a reconciliação de aceitação estão implementados; a entrega final não é comprovada pela aplicação.

## Ligar SMS e email

Tudo por variáveis de ambiente da API clínica (`.env` / `environment` no compose). Cada canal só envia quando **tudo** o que precisa está configurado. Enquanto faltar algo, a página **Comunicações → Estado dos envios** lista exatamente o que falta (nomes das definições, nunca valores). A barreira HTTP só deixa passar HTTPS para o fornecedor de um canal pronto.

**1. Antes:** aplicar as migrations (`--migrate` da API clínica e do Admin) e correr `permissoes-runtime.sh` na VPS.

**2. Comum aos dois canais:**

| Variável                                       | Valor                                                                                    |
| ---------------------------------------------- | ---------------------------------------------------------------------------------------- |
| `Communications__Delivery__Mode`               | `Sandbox` para testar, `Live` para produção (omissão `Off`: nada é planeado nem enviado) |
| `Communications__RecipientHashKey`             | segredo estável, 32+ caracteres (não rodar sem plano)                                    |
| `Communications__AllowedRecipients__0`, `__1`… | os teus números (+351…) e emails de teste; **obrigatório em Sandbox**                    |

**3. SMS (uSendit):**

| Variável                                                                               | Valor                                                                                           |
| -------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------- |
| `USendit__Username`, `USendit__Password`                                               | credenciais da conta da plataforma (sandbox: pedir à Sendit)                                    |
| `USendit__CreditsPerSegmentPortugal`, `USendit__CreditsPerSegmentInternational`        | preço confirmado com a Sendit para a tua conta                                                  |
| `Communications__Limits__SmsCreditsPerOrganizationPerDay`, `…SmsCreditsPlatformPerDay` | tetos diários em créditos                                                                       |
| `USendit__Endpoint`                                                                    | só em `Live`: `https://api.usendit.pt/v2/remoteusendit.asmx` (em Sandbox omitir: usa `apitest`) |

Além disso: o remetente (definido em Comunicações → Envios automáticos) tem de estar autorizado na conta uSendit. Cada empresa precisa de créditos atribuídos no Admin (**Créditos SMS**) e de ter o módulo SMS ativo.

**4. Email (Mailgun):**

| Variável                                                                       | Valor                                                                                   |
| ------------------------------------------------------------------------------ | --------------------------------------------------------------------------------------- |
| `Mailgun__ApiKey`, `Mailgun__Domain`                                           | chave e domínio verificado                                                              |
| `Mailgun__WebhookSigningKey`                                                   | HTTP webhook signing key da conta, diferente da API key                                 |
| `Mailgun__BaseUrl`                                                             | `https://api.eu.mailgun.net/v3` se o domínio estiver na região UE (omissão: região EUA) |
| `Mailgun__FromEmail`                                                           | opcional (omissão `no-reply@<domínio>`)                                                 |
| `Communications__Limits__EmailsPerOrganizationPerDay`, `…EmailsPlatformPerDay` | tetos diários                                                                           |

**5. Reiniciar a API** (a configuração lê-se no arranque) e confirmar em Comunicações que o canal está **Pronto**.

**6. Primeiro teste (Sandbox):**

- ativar o canal e escolher modelos em Comunicações → Envios automáticos;
- criar um paciente de teste com o teu número (lista completa em `SMS-ATIVACAO.md`);
- marcar uma consulta: a confirmação sai na hora; o lembrete sai X horas antes.
- O histórico mostra o resultado de cada envio.

**7. Produção:** `Communications__Delivery__Mode=Live` e `USendit__Endpoint` de produção. Para abrir a todos os pacientes, define `Communications__RestrictRecipients=false`; é uma decisão explícita, nunca a omissão.

Migrations envolvidas: `CommunicationsModule`, `CommunicationsSchema` e `CommunicationsSafeguards` e `CommunicationDeliveryReports` (clínica); `SmsCreditWallet` e `CommunicationsLeaveAdmin` (admin). `CommunicationsSchema` move as tabelas com as linhas; `CommunicationsLeaveAdmin` só apaga as cópias admin depois de existirem as do módulo (`CommunicationsSchemaMigrationTests`).

## Preparar a VPS e verificar sem enviar

O Compose já passa as variáveis à API. Usar
[`comunicacoes.env.example`](../deploy/vps/comunicacoes.env.example) como referência;
acrescentar apenas entradas em falta a `.env`, sem apagar valores existentes.
O instalador gera uma `RecipientHashKey` aleatória uma vez e conserva-a.
Os tetos e preços a zero mantêm o respetivo canal bloqueado.

Em `deploy/vps`, verificar sem contactar fornecedores:

```bash
docker compose run --rm --no-deps app --check-communications
docker compose run --rm --no-deps app --check-sms
docker compose run --rm --no-deps app --check-email
```

Código 0: há um canal configurado, ou o canal pedido está configurado. Código 2:
nenhum dos canais pedidos está configurado. Não verifica credenciais, DNS, saldo,
licenças, modelos ou permissões dos pacientes. Aplicar a nova migration e as
permissões runtime pelo procedimento de atualização antes de recriar a API.
Alterar `.env` exige recriar o contentor; `docker compose restart` não atualiza variáveis.

No gabinete, ativar o canal, escolher remetente SMS aprovado e modelos ativos para
os eventos desejados. Cada evento usa o canal do modelo escolhido; escolher um
modelo SMS não envia também email. Confirmar licença Communications mais Sms/Email,
carteira SMS e permissão transacional do paciente.

## Relatórios de entrega Mailgun

Configurar no domínio Mailgun os eventos **Delivered** e **Permanent failure** para:

```text
https://<dominio-da-instalacao>/webhooks/communications/mailgun
```

A rota autentica por HMAC-SHA256 com `Mailgun__WebhookSigningKey` (diferente da API key).
Não exige cookies nem CSRF. Usa o envelope JSON documentado pela
[Mailgun](https://documentation.mailgun.com/docs/mailgun/user-manual/webhooks/securing-webhooks),
com `signature` e `event-data`. O envio inclui `v:gf-message` para correlação.
Os [payloads oficiais](https://documentation.mailgun.com/docs/mailgun/user-manual/webhooks/webhook-payloads)
definem `delivered` e `failed` com `severity=permanent`.

- 401 para assinatura inválida, 503 sem signing key, 400 para envelope inválido;
  200 para eventos válidos aplicados ou ignorados.
- Verifica domínio, contacto e id. Apenas Processing, Accepted e Unknown avançam para
  Delivered ou Failed. Eventos atrasados não regridem resultados terminais.
- Uma callback durante o envio é gravada e não é sobrescrita pelo dispatcher.
- Falhas temporárias ficam a cargo do Mailgun, sem outro envio pela aplicação.
- Eventos `is-test-mode=true` nunca são classificados como entrega real.
- Deduplicação persistente por hashes do token e payload, gravados na mesma transação
  do resultado. Token repetido com conteúdo diferente é recusado. Hashes retidos por
  2 dias; assinaturas com mais de 24 h ou 5 min no futuro são recusadas.
- Não guarda payloads, contactos ou segredos nos recibos nem os devolve no endpoint.

## Validação desta preparação

Testes locais com PostgreSQL descartável e eventos assinados sintéticos: repetições
simultâneas, adulteração, assinatura inválida, ordem dos eventos, teste versus entrega
real, Unknown, corrida com dispatcher e utilizador runtime sem privilégios de dono.
O envio também recusa contactos antigos, modelos inativos e consultas expiradas.
Não envia SMS/email reais. A validação final exige um envio controlado na conta do
fornecedor, receção no destinatário e callback real; o preflight só valida configuração.

Resultado local em 20/10/2026: Application 290 aprovados e 1 teste opcional de volume
ignorado; após a última alteração do preflight, os 19 testes de configuração voltaram
a passar. Postman: 216 pedidos HTTP, 861 asserções, zero falhas. Preflight executado
em Development com ligação à base deliberadamente inválida: devolve o diagnóstico
e código 2 sem tentar inicializar a base. Nenhuma migration aplicada à instalação em uso.

## Aniversários na ficha e no XD (01/11/2026)

`GET /api/communications/settings` inclui `birthdaySmsEnabled` (ativo por defeito), `birthdayCheckedAt` e `birthdayLastResult` (última verificação e contagens por motivo, sem contactos nem datas de nascimento). O `PUT` continua reservado a Admin, auditado e sujeito à versão: aceita `birthdaySmsEnabled`; se omitido, preserva o valor guardado, para compatibilidade com clientes anteriores. Desligar a automação também impede enviar mensagens já planeadas.

O worker corre ao arrancar (após um minuto) e de 15 em 15 minutos, em âmbito da empresa. Usa pacientes ativos com data válida e telemóvel. Sem ligação, a data vem da ficha e o XD não é necessário; com ligação, só a data XD é elegível, através da integração atual, só de leitura e com os módulos ativos. Uma falha XD impede os aniversários ligados mas não os das fichas locais. A ausência de preferências permite este aniversário; um registo existente com `PromotionalSmsConsent=false` impede-o. Campanhas promocionais mantêm a exigência de consentimento existente.

Criar paciente aceita `birthDate` opcional (`yyyy-MM-dd`); atualizar aceita a mesma propriedade, distinguindo omissão (preserva) de `null` explícito (retira). Datas futuras são recusadas no backend. Com ligação XD em qualquer gabinete da empresa, o backend recusa editar a data local. Ao ligar uma ficha, preserva a data local já introduzida, mas esta não serve de alternativa ao XD nos aniversários. `GET /api/patients/{id}` devolve `birthDateReadOnly` e a data da origem correta; nas fichas ligadas, `localBirthDate` conserva a data local anterior e permite a sua exportação RGPD. Este GET não grava dados. A consulta de data XD exige o módulo XD e não bloqueia editar os restantes campos se o XD estiver indisponível. A data local é removida na anonimização; a constraint da base também impede uma ficha anonimizada com data. Não aparece em logs nem auditorias com o valor. A migration `PatientBirthDate` só acrescenta a coluna opcional e atualiza esta constraint.

A fila persistente usa `birthday:{org}:{patient}:{ano}`, com índice único entre gabinetes. Uma ficha sem ligação XD é assinada pelo gabinete da consulta mais recente, se esse gabinete enviar aniversários; sem consultas, ou se esse gabinete não os enviar, o primeiro gabinete elegível na ordenação por identificador agenda o SMS, para a mensagem não se perder. Os restantes encontram a mesma chave. Agenda para as 12:00 locais e expira à meia-noite local; 29/02 passa a 28/02 nos anos comuns. Reinício recupera a fila; não há recuperação de aniversários de dias anteriores. As chaves/mensagens de aniversário são conservadas por pelo menos 370 dias para manter a deduplicação anual mesmo com retenção geral inferior. A migration `BirthdaySmsAutomation` acrescenta apenas seis colunas às duas tabelas existentes de Communications.

Antes de cada envio, revalida licença, canal, data na origem atual, ligação quando aplicável, atividade, recusa, dia/hora e contacto atual, seguindo depois pela lista de destinatários permitidos, limites, silêncio, créditos, cooldown e reconciliação normais. O número antigo nunca recebe. Saldo interno insuficiente é falha terminal por D3. `Unknown` nunca é reenviado. Ainda não há prova de envio/entrega uSendit; T9 continua obrigatório.
