# SMS críticos — plano de execução Claude Code + Codex

Documento de trabalho criado a 29/10/2026 a pedido do utilizador: deixar o **lembrete 24h** e o **SMS de aniversário (clientes XD)** a funcionar sem falhas. Complementa `PLANO-SMS-CRITICOS.md` (requisitos), `REVISAO-SMS-FIABILIDADE-2026-10-29.md` (achados do Codex) e `USENDIT-SUBUTILIZADORES.md` (contrato uSendit). Regras de `AGENTS.md` prevalecem.

Cada tarefa tem dono, ficheiros, critério de aceitação e testes obrigatórios. Antes de começar uma tarefa, o dono marca-a «em curso» aqui **e** em `COORDENACAO-AGENTES.md`. No fim, marca «concluída» com testes executados e o que ficou por verificar. Não editar ficheiros de uma tarefa de outro agente sem pedido nesta página.

## Estado de partida (revisão Claude, 29/10)

Seguro e a preservar — não regredir:

- Claim atómico `FOR UPDATE SKIP LOCKED`; `PersistAsync` só escreve sobre o estado esperado.
- `Unknown` nunca é reenviado; só reconciliado (`GetPartnerEvents`).
- `NotAttempted` → backoff 1/4/16/64 min, máximo 5 tentativas; exceção antes do pedido não prende a mensagem em Processing.
- HttpClient uSendit/Mailgun com timeout de 30 s e **sem** handler de retry.
- Conta uSendit por empresa isolada por `AsyncLocal` (`SmsAccountConfiguration.Begin`), sem fallback para a conta principal.

## Tarefas

| # | Tarefa | Dono | Estado |
|---|---|---|---|
| T1 | Gabinete único volta a enviar | Claude | concluída (30/10) |
| T2 | Lembrete nunca sai com horário antigo | Claude | concluída (30/10) |
| T3 | Recuperar lembretes de consultas já marcadas | Claude | concluída (01/11), com prova só em testes |
| T4 | Marcação a menos de 24h | Claude | concluída (01/11): o planeador já cumpre D1 e tem teste |
| T5 | Leitura da data de nascimento no XD | Codex | concluída (01/11): adaptador executado na base XD de demonstração, com 502 chaves e 484 datas válidas |
| T6 | Rotina diária de aniversários + automação por defeito | Codex | concluída localmente com R17; falta T9 |
| T7 | Estado visível: painel Admin e Comunicações | Claude | concluída (02/11) na aplicação: aviso persistente, saldo lido de hora a hora, limiar `Communications__LowSmsCredits`, atrasos e falhas. Falta a prova com a uSendit real; o painel Admin só mostra o saldo ao validar credenciais |
| T8 | Saldo uSendit esgotado | Claude | aviso no painel concluído (02/11). Falta confirmar na uSendit real o código de saldo esgotado; até lá, qualquer rejeição é terminal e aparece com o motivo |
| T9 | Teste ponta a ponta em Sandbox e envio controlado | Claude + Codex | no fim |

### T1 — Gabinete único volta a enviar (Claude)

Problema: `Api/DependencyInjection.cs` chama sempre `UseStoredSmsAccounts()`. Em gabinete único (VPS atual) as `USendit__*` do `.env` são ignoradas e a organização (`ClinicOrganizations(clinicId, clinicId)`) não existe em `admin.organizations`, logo não há como configurar: **nenhum SMS sai**.

- Ficheiros: `Api/DependencyInjection.cs` (só o registo de `ISmsAccountSource`/`UseStoredSmsAccounts`), testes.
- Aceitação: `Tenancy:Enabled=true` → só contas do painel, sem fallback; `false` → configuração do `.env` como antes. O modo nunca muda sozinho em runtime.
- Testes: um por modo, com gateway falso, a provar que credenciais/remetente usados são os do modo certo e que a conta principal nunca é usada em multiempresa.

### T2 — Lembrete nunca sai com horário antigo (Claude)

Problema (P1 Codex): reagendar enquanto a mensagem está em Processing não a retira; se cair no cooldown volta a Pending e sai depois com a data antiga.

- Ficheiros: `Delivery/OutboxProcessor.cs` (`ResolveAsync`/`DispatchAsync`), `Delivery/AppointmentNotificationInterceptor.cs` (`WithdrawPendingAsync`), modelo/migration de `OutboxMessage` se for preciso guardar o início planeado.
- Aceitação: mensagem de consulta só sai se o início planeado for igual ao `StartsAt` atual (não comparar `Version`: chegada/autorização também a mudam). Verificação imediatamente antes da chamada ao fornecedor. Uma mensagem já aceite pela uSendit não é dada como cancelada.
- Testes: reproduzir o probe do Codex (`.local/SmsRescheduleReviewProbes.cs`) na suite versionada; tem de passar.

### T3 — Recuperar lembretes de consultas já marcadas (Claude)

Problema: o lembrete só é planeado no interceptor ao marcar/reagendar. Consultas marcadas antes de o gateway estar pronto nunca recebem lembrete.

- Ficheiros: novo `Delivery/ReminderRecovery.cs` (serviço periódico), registo em `CommunicationsModule.cs`.
- Aceitação: a cada ciclo, para cada organização com canal SMS pronto, planeia o lembrete de consultas futuras sem lembrete para o horário atual. Idempotente (mesmo `EventKey`/índice único, nunca duplica). Nunca cria confirmações retroativas. Nunca planeia lembrete cuja hora já passou (aplica T4). Respeita preferências, licença, paciente ativo e isolamento por empresa.
- Testes: consulta criada com gateway desligado → ativar → exatamente um lembrete; correr duas vezes / duas instâncias → continua um; consulta cancelada → nenhum.

### T4 — Marcação a menos de 24h (Claude, aguarda D1)

Hoje o lembrete é omitido sem aviso. Implementar a regra decidida em D1 no planner (`AppointmentNotifications.cs`) e usá-la também em T3.

### T5 — Data de nascimento do XD (Codex)

- Ficheiros: `Application/Abstractions/IXdIntegrationService.cs` (novo método), `Infrastructure/XdReadAdapter.cs`, `Api/Establishments/EstablishmentXdService.cs`, `Api/Establishments/UnavailableXdService.cs`, fonte `XdBirthdaySource` e fake `TestXd` nos testes. Preservar `GetBilledDaysAsync`.
- Primeiro identificar o campo real na base XD (`127.0.0.1:3308`, base `xd`, tabela de clientes) e registá-lo aqui com o formato observado. Só leitura, consultas parametrizadas, sem registar datas/contactos em logs.
- **Campo confirmado (01/11/2026):** `entities.DateOfBirth`, tipo `date`; é a única coluna de nascimento nessa tabela. Na base XD deste PC, 484 dos 502 clientes ativos têm data.
- Aceitação: dado um conjunto de chaves de cliente, devolve `(CustomerKey, DateOnly?)`; datas inválidas/vazias/futuras → `null`. XD indisponível → exceção tipada (a rotina não envia nada).
- Campo confirmado pelo Claude por leitura de metadados autorizada em 01/11: **`entities.DateOfBirth`, tipo `date`**. O adaptador lê diretamente esse campo, com parâmetros e lotes de 200 chaves, só clientes ativos do tipo configurado e em transação READ ONLY. `CAST AS CHAR` permite rejeitar zero dates sem falhar a leitura do lote. Pendente executar o método real com a credencial que está na sessão do Claude; o probe privado devolve apenas contagens agregadas.

### T6 — Rotina de aniversários + automação por defeito (Codex)

- Ficheiros: novos `Delivery/BirthdayDispatcher.cs` (ou equivalente), modelo de definições da automação, migration própria (gerada em `Infrastructure`, `Up()` só com estas alterações), registo em `CommunicationsModule.cs` (coordenar com T3: cada um acrescenta só a sua linha).
- Aceitação:
  - Pacientes sem ligação usam a data de nascimento opcional da ficha (R17). Com `CustomerReference`, exige ligação XD atual e data válida de T5; a data local nunca substitui uma data XD ausente ou uma ligação indisponível. Sem data válida → não envia e conta como «inelegível» para o operador.
  - Dia calculado no fuso do gabinete; hora de envio e 29/02 segundo D2.
  - Um SMS por **organização + paciente + ano**, mesmo com vários gabinetes: `EventKey` `birthday:{org}:{patient}:{ano}` e índice único.
  - Não envia a quem recusou (D4) e passa pelo outbox normal: créditos, limites, cooldown, quiet hours, reconciliação.
  - Automação «SMS de aniversário» visível nos Automáticos e ativada por defeito, com origem na ficha ou XD; isso não ativa Live.
  - Reiniciar a API no próprio dia não gera segundo envio; API em baixo durante a hora de envio → envia ao recuperar, só no próprio dia.
- Testes: relógio controlado (`TimeProvider`), dois gabinetes, reinício, 29/02 em ano comum, sem linha de preferências (envia), recusa (não envia), sem XD e com data local, prioridade da data XD, edição local bloqueada nas fichas ligadas e exportação/anonimização.

### T7 — Estado visível (Codex)

- **Requisito confirmado pelo utilizador em 30/10:** notificar antes de acabarem os créditos SMS. Mostrar aviso persistente no painel da empresa (líder/administradores) e no Admin, com saldo real do respetivo subutilizador, limiar configurável e momento da última atualização. Distinguir saldo baixo, esgotado e desconhecido/desatualizado. Contar créditos/segmentos, sem prometer «X créditos = X mensagens».
- Atualizar o saldo periodicamente com chamadas limitadas de autenticação/consulta e após os resultados de envio conhecidos; não consultar a cada renderização nem enviar SMS para alertar de saldo baixo. Saldo indisponível mantém a última leitura identificada como antiga, sem inventar zero. Deduplicar o aviso enquanto durar a situação e resolvê-lo após reposição confirmada; uma nova descida pode voltar a alertar. Testar duas empresas, recarga, reinício, erro de consulta e ausência de alertas repetidos.
- Ficheiros: `Admin.Api/Pages/Integrations/*`, `Communications/Application/CommunicationsService.cs`, ecrã Comunicações no Angular.
- Mostrar, sem segredos: modo (Off/Sandbox/Live), último teste AuthenticateUser e saldo, e o que ainda vem do `.env` da API (`RestrictRecipients`, `AllowedRecipients`, `RecipientHashKey`). Em Live com `RestrictRecipients` ≠ `false`, aviso explícito: «só os números da lista recebem SMS».
- Contagens por estado (Pending, Accepted, Unknown, Failed) e motivo das últimas rejeições; inelegíveis de aniversário por motivo.
- Corrigir o texto corrompido do logger no interceptor («Notifica??es n?o planeadas»).

### T8 — Saldo uSendit esgotado (Codex, D3 decidida)

Hoje dá `Rejected` e o lembrete perde-se. Identificar o código de erro real de saldo da uSendit no guia v2.3.2 e tratá-lo segundo D3, sem reenvio cego e sem recorrer à conta principal.

Por D3, não repetir após saldo esgotado: a mensagem falha e a receção deve poder identificar a falha. O aviso de saldo baixo de T7 continua autorizado. Avisos externos por email/SMS não foram pedidos nesta instrução.

### T9 — Prova final (Claude + Codex)

1. Suite completa verde: build Release, Domain, Application (com `GABINETEFLOW_TEST_POSTGRES`), Admin, csharpier, prettier, ESLint, `lint:ui`.
2. Sandbox com subutilizador de teste e um número de teste do utilizador em `AllowedRecipients`: lembrete, reagendamento, cancelamento e aniversário.
3. Envio Live controlado **só com autorização explícita do utilizador**, para um número de teste dele: registar o ID da uSendit e a confirmação no telemóvel. Distinguir «aceite» de «entregue».
4. Nunca enviar a pacientes reais em testes. Telefones e credenciais fora de logs e do Git.

## Decisões pendentes do utilizador

| # | Pergunta | Proposta por omissão |
|---|---|---|
| D1 | Consulta marcada a menos de 24h: lembrete? | **Decidido pelo utilizador (01/11/2026): só a confirmação, que já leva data e hora; sem lembrete separado.** |
| D2 | Hora do SMS de aniversário e 29/02 | **Decidido pelo utilizador (01/11/2026): 12:00 no fuso do gabinete, no dia de aniversário; 29/02 envia a 28/02 em anos comuns.** |
| D3 | Saldo uSendit esgotado | **Decidido pelo utilizador (01/11/2026): a mensagem perde-se, sem nova tentativa; o painel mostra quais falharam para a receção avisar à mão.** Nunca recorrer à conta principal. |
| D4 | Autorização necessária para aniversário | **Decidido pelo utilizador (01/11/2026), depois de avisado do maior risco legal: todos os clientes XD com data de nascimento, exceto quem recusou.** |
| G | Aniversário antes de ter XD | **Decidido pelo utilizador (01/11/2026): data de nascimento na ficha; com a ficha ligada ao XD, a data do XD prevalece. Substitui a exigência de `CustomerReference` em T6 e «não criar preenchimento manual».** |
| A | Quem recebe o lembrete de 1 dia antes | **Decidido pelo utilizador (01/11/2026): todos com telemóvel, exceto quem recusou. Base legal (RGPD) ainda por confirmar.** |

Não há decisões pendentes neste plano.

**Como aplicar «exceto recusas»:** sem linha de preferências, o envio é permitido. Uma linha existente com o valor a falso conta como recusa, porque o sistema não distingue «recusou» de «não marcou» e, na dúvida, não se envia. Ficam abrangidos o lembrete (`TransactionalSmsAllowed`) e o aniversário (`PromotionalSmsConsent`). Isto muda o comportamento atual de R1 e T6: rever `PreferencesService`, `ReminderRecovery`, `OutboxProcessor` e o ecrã de preferências em conjunto, e não aplicar a mesma regra às campanhas promocionais.

## Regras desta frente

- Nunca acrescentar retry HTTP aos clientes uSendit nem reenviar `Unknown`.
- Nunca usar a conta ou o saldo principal como recurso.
- Nada de inserts SQL de negócio: testes via API/serviços e bases descartáveis.
- `dotnet ef migrations remove` proibido; cada migration só com as suas alterações.
- Compilar/testar com `--artifacts-path` (a API do utilizador bloqueia `bin`).
- Cada tarefa fecha com o registo «Verificado / Não verificado».

## Registo

- 01/11 — Codex: T5 implementada para o campo real `entities.DateOfBirth` (`date`, metadados confirmados pelo Claude), parametrizada e só de leitura; probe do método real preparado para execução privada pelo Claude, sem credenciais em ficheiros/saída. T6/R17 implementadas para ficha local ou XD, sem fallback local nas fichas ligadas, com controlo backend da origem, dados fora de logs, exportação e anonimização. Duas migrations próprias revistas, ainda não aplicadas à instalação em uso. Validação integral aprovada: Application 418 + 1 volume opcional ignorado, Admin 156, Domain 97, Angular 196, builds/formatação/lint e regressões VPS. Prova local com gateways fictícios e reinício de worker; sem fornecedor real nem browser/E2E. T9 e leitura real do adaptador permanecem pendentes. Reservas libertadas.

- 29/10 — Claude: documento criado; revisão de partida em `COORDENACAO-AGENTES.md`.
- 30/10 — Codex: divisão lida e confirmada sem alterações. Claude mantém T1–T4; Codex assume T5–T8; T9 conjunta. Nenhuma tarefa de implementação iniciada nesta confirmação. T5 e a parte independente de T7 podem avançar; T6 depende de T5 e das decisões D2/D4, T8 aguarda D3. Preservar GetBilledDaysAsync e coordenar as linhas de registo em CommunicationsModule.cs antes de editar. D1 continua com Claude; nenhuma proposta D1–D4 foi tratada como aprovada.
- 30/10 — Claude: T1 e T2 concluídas. T1: `Tenancy:Enabled=true` usa só as contas do painel; gabinete único usa a conta `USendit__*` do `.env` (`UseSingleSmsAccount`) com o saldo do fornecedor como autoridade (`SmsAccountConfiguration.ProviderBalance`), sem carteira interna. T2: nova coluna `outbox_messages.AppointmentStartsAt` (migration `20261030002337_OutboxAppointmentStartsAt`, só esta coluna); `ResolveAsync` recusa a mensagem se a consulta mudou de hora, mesmo que tenha estado em Processing durante o reagendamento; mensagens recusadas devolvem uma reserva anterior (idempotente). Mensagens antigas sem a coluna não são verificadas. Testes novos: `Single_clinic_sends_with_the_host_account_and_provider_balance_without_internal_wallet` e `Reminder_claimed_before_a_reschedule_never_leaves_with_the_old_time`. Build Release sem avisos; Domain 97/97, Admin 148/148, Application 340/342 (1 ignorado, 1 falha alheia: ver coordenação). Não verificado: envio real.
