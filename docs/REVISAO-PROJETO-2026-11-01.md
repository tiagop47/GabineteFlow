# Revisão do projeto — plano de correção Claude Code + Codex

Revisão feita pelo Claude Code a 01/11/2026 sobre a revisão `b0ec2cb`, a pedido do utilizador. Este documento é o pedido de ajuda ao Codex e a lista de trabalho comum. `AGENTS.md` prevalece sobre tudo o que está aqui.

As linhas indicadas referem-se a `b0ec2cb` e podem mudar. **Antes de corrigir, confirme o achado no código atual.** Se não se confirmar, registe isso aqui e não altere nada.

## Como trabalhar

1. Leia `AGENTS.md` e `docs/COORDENACAO-AGENTES.md`. Para R1, R2 e R6, leia também `docs/SMS-REGRAS-PRODUTO.md` e `docs/SMS-EXECUCAO-CLAUDE-CODEX.md`.
2. Marque a tarefa «em curso» na tabela e reserve os ficheiros na coordenação antes de editar. Nenhum ficheiro está reservado por este documento.
3. As tarefas «aguarda decisão» só começam depois de o utilizador decidir. As recomendações abaixo **não** são decisões aprovadas.
4. Só um agente de cada vez gera migrations (R3, R7, eventual R1). Gere-as a partir de `backend/src/GabineteFlow.Infrastructure` e confirme que o `Up()` só tem as suas alterações. Nunca use `dotnet ef migrations remove`.
5. No fim, execute `scripts/Validar.ps1`, marque a tarefa «concluída» e indique o que foi e o que não foi verificado. Sem commit nem push salvo pedido explícito do utilizador.

Nunca: enviar SMS reais ou de teste a pacientes, recorrer à conta principal uSendit, reenviar às cegas após timeout, escrever dados de negócio diretamente na base, tocar na base de dev sem confirmar que ninguém a usa, ou escrever no XD.

## Tarefas

| # | Prioridade | Tarefa | Dono proposto | Estado |
|---|---|---|---|---|
| R1 | Alta | Lembretes para todos, exceto recusas | Claude | concluída (01/11); falta prova com a uSendit (T9) |
| R2 | Alta | SMS de aniversário (T5/T6 já existentes) | Codex | implementada e validada localmente com R17; faltam leitura real do adaptador e T9 |
| R3 | Alta | Guardar o fecho de caixa cego | Claude | concluída (01/11); validação integral aprovada |
| R4 | Alta | Pesquisa de pacientes sem depender do XD, com importação automática | Claude | concluída (01/11) sem XD real; atualizar fichas ligadas fica em R16 |
| R5 | Média | Fichas duplicadas na marcação online | Claude | concluída (01/11) |
| R6 | Média | Reconciliação SMS resistente a falhas | Claude | concluída (01/11) |
| R7 | Média | Pesquisa sem sensibilidade a acentos | Claude | concluída (02/11): `gf_unaccent` com índice próprio |
| R8 | Média | Agenda mantém dados quando a atualização falha | Claude | concluída (01/11) |
| R9 | Média | Reduzir consultas de autorização | Codex | concluída; validação integral aprovada |
| R10 | Média | Proteção e observabilidade da VPS | Claude | concluída (01/11), exceto o aviso de paragem dos SMS, que fica com T7; por ensaiar numa VPS |
| R11 | Média | Campos, zonas de toque e agenda em telemóvel/tablet | Claude | concluída (01/11) com API simulada; falta E2E completo e telemóvel físico |
| R12 | Baixa | Limpeza: escrita XD e versões de imagens | Claude | concluída (02/11): imagens fixadas; por ensaiar numa VPS |
| R13 | Média | Nome da clínica configurável no painel Admin | Claude | concluída (02/11): editável em Empresas › Contas |
| R14 | Média | HTTP 500 ocasional em pedidos concorrentes logo após arrancar | Claude | corrigida (02/11) com `MvcValidationWarmup`; causa deduzida do stack, sem reprodução à vontade |
| R15 | Alta | Lembrete perde-se se o número mudar depois de marcar | Claude | concluída (01/11); falta prova com a uSendit (T9) |
| R16 | Alta | Ligar o XD a uma clínica já em uso, com telemóvel e email nos dois sentidos | Claude | implementada (03/11) e testada em MariaDB descartável; falta prova no XD de demonstração e no XD real. Comportamento em `XD-VALIDACAO.md` |
| R17 | Alta | Data de nascimento na ficha, para aniversários sem XD | Codex (com T6) | concluída localmente; suite completa aprovada |

Divisão proposta: o Claude mantém o que já tinha reservado (SMS T1–T4, instalador e responsividade); o Codex mantém T5–T8 e assume a maior parte do backend. Quem quiser trocar regista-o aqui.

## Decisões pedidas ao utilizador

| # | Decisão | Recomendação (não aprovada) |
|---|---|---|
| A | Quem recebe o lembrete | **Decidido pelo utilizador (01/11/2026): todos com telemóvel, exceto quem recusou.** Regra de aplicação em `SMS-EXECUCAO-CLAUDE-CODEX.md`. Base legal por confirmar. |
| B | Regras do fecho de caixa | **Aprovado pelo utilizador (01/11/2026):** um fecho por gabinete e por dia; a resposta mostra diferenças só depois de gravar; reabrir exige Admin, motivo e auditoria. |
| C | O que fazer quando um pedido online traz um telefone já existente | **Aprovado pelo utilizador (01/11/2026):** não associar automaticamente. A receção vê possíveis duplicados ao aprovar e escolhe a ficha existente ou a nova. |
| E | Importação de clientes do XD | **Decidido pelo utilizador (01/11/2026):** com o XD ativo, os clientes são importados automaticamente, para o XD ser a fonte de verdade; uma mudança de telemóvel no XD atualiza a ficha ligada. |
| D1–D4 | Registadas em `SMS-EXECUCAO-CLAUDE-CODEX.md` | Decididas a 01/11/2026: lembrete 1 dia antes, aniversário às 12:00 (29/02 envia a 28/02 em anos comuns), sem lembrete em marcações a menos de 24 h, mensagens sem saldo perdem-se com aviso, e aniversário para todos exceto recusas. |

## Detalhe

### R1 — Autorização dos lembretes

- **Achado:** sem linha em `CommunicationPreferences`, o paciente não recebe lembrete: `ReminderRecovery.cs:103`, `OutboxProcessor.cs:514` e `:586`. A linha só é criada em `PreferencesService.cs:42`, ao gravar as preferências. A importação XD e a marcação online não a criam.
- **Efeito:** um cliente importado do XD ou uma ficha criada online não recebe lembrete até alguém o autorizar. A amostra XD validada tem 501 clientes ativos.
- **Aceitação:** segundo a decisão A, sem linha de preferências o lembrete sai, tanto em fichas criadas à mão como importadas ou online; uma recusa registada nunca é ultrapassada; cada alteração fica auditada; o ecrã mostra quem recusou; as campanhas promocionais continuam a exigir consentimento.
- **Entregue:** regra «exceto recusas» no planeamento, na recuperação e no envio; a recusa vê-se ficha a ficha, sem lista geral. Encontrado durante a tarefa: números de 9 dígitos eram ignorados sem aviso, o que deixava sem SMS as fichas sem `+351`. Agora um telemóvel português é reconhecido sem indicativo.

### R14 — HTTP 500 em pedidos concorrentes após arrancar

- **Achado:** dois pedidos simultâneos falham com `InvalidOperationException` em `DefaultComplexObjectValidationStrategy.Enumerator.MoveNext`, na validação do corpo pelo MVC, antes do código da aplicação. Ocorreu em 1 de 8 execuções da classe `ApiTests` e numa `Validar.ps1`, em testes diferentes; o Codex já tinha visto um 500 igual. Não se reproduziu em 12 execuções isoladas do teste. Causa exata por confirmar; a hipótese é uma corrida no MVC na primeira validação de cada tipo.
- **Efeito:** nada é gravado e o pedido pode ser repetido, mas falha a validação obrigatória de vez em quando, o que bloqueia pushes.
- **Aceitação:** causa confirmada; correção no produto, sem repetir testes às cegas nem enfraquecer as verificações.
- **Investigação do Claude (01/11), sem correção:** não reproduziu em 3000 rondas de validações concorrentes isoladas, nem em 18 execuções de `ApiTests` numa worktree com a mensagem da exceção registada. A causa continua por confirmar, e por isso não foi alterado nada no produto. Registar a mensagem da exceção no percurso de erro ajudaria; hoje só ficam o tipo e o stack.

### R16 — Ligar o XD a uma clínica já em uso, nos dois sentidos

**Percurso real (utilizador, 01/11/2026):** a clínica começa só com a app e compra o XD mais tarde. A base XD deste PC é de demonstração. Telemóvel e email são sincronizados nos dois sentidos; em caso de conflito, prevalece a última alteração.

**Primeira ligação**

- **Achado:** `SyncAllXdCustomersAsync` cria uma ficha nova para cada cliente XD por ligar. Pelo código e pelo índice único `OrganizationId + TaxNumber`, se uma ficha da app tiver o mesmo NIF, o lote inteiro deve falhar; sem NIF, cria uma ficha duplicada. Não foi executado.
- **Aceitação:** corresponder por NIF. Sem NIF, um telemóvel igual só sugere a ligação, para a receção confirmar. Nunca fundir nem apagar fichas ou histórico automaticamente. Os clientes só da app ficam numa lista para a clínica os criar no XD; depois ligam-se ao sincronizar. Pré-visualizar o resultado antes da primeira ligação.

**Escrita no XD: condições obrigatórias**

- Só `MobilePhone1` e `ContactEmail` de clientes já ligados, mais o `SyncStamp`, com `UPDATE` parametrizado por `Id`. Nunca `INSERT`, `DELETE` nem outros campos.
- Conta própria com permissão só nessas colunas (`GRANT UPDATE (MobilePhone1, ContactEmail, SyncStamp) ON xd.entities`) e `SELECT`; nunca `root`.
- Desligada por omissão, ligada por conexão no painel Admin, e auditada sem registar o valor.
- Validar antes de escrever: `varchar(20)` no telemóvel e `varchar(255)` no email. A app aceita 30 no telemóvel; um valor que não caiba não é escrito nem cortado.
- XD indisponível: a alteração fica em fila e nunca bloqueia a app. Sem reenvio às cegas.

**Conflitos**

- Guardar por ficha o último valor sincronizado de cada campo. Só um lado mudou: esse lado prevalece.
- Os dois mudaram: prevalece a última alteração, se o ensaio abaixo provar que o XD a regista; caso contrário, assinalar à receção, sem escolher às cegas.
- Um campo vazio num dos lados não apaga o outro, e uma ficha anonimizada nunca é reidentificada nem escreve no XD.

**Vários contactos por cliente (utilizador, 01/11/2026; estrutura confirmada na base de demonstração)**

- O ecrã do XD tem nome de contacto, telefones e móveis. Em `entities`: `ContactName`, `ContactPhone`, `Phone1`–`Phone4`, `MobilePhone1`, `MobilePhone2`. A tabela `customerscontacts` guarda pessoas de contacto adicionais, por `CustomerKeyId`, com contactos e data de nascimento próprios.
- **Achado:** `XdReadAdapter` só lê `COALESCE(NULLIF(MobilePhone1, ''), Phone1)`. Um cliente com fixo em `Phone1` e telemóvel em `MobilePhone2` fica com o fixo e sem SMS. Na demonstração, 4 clientes têm um telemóvel em algum destes campos e o adaptador só apanha 3.
- **Regra decidida pelo utilizador (01/11/2026):** o telemóvel da ficha é o primeiro número móvel, por esta ordem: `MobilePhone1`, `MobilePhone2`, `Phone1`, `Phone2`. Só o próprio cliente recebe: `ContactPhone` (1.º «Telefones») e `customerscontacts` ficam de fora, por poderem ser outra pessoa. Fixos são ignorados. Efeito a mostrar à receção: um telemóvel escrito só no 1.º «Telefones» não recebe SMS. `Phone3`/`Phone4` são «Outros telefones» por confirmar e não entram. Email (decisão do utilizador, 01/11/2026): `ContactEmail` pode ser usado, antes de `Email1`; a escrita de email fica em `ContactEmail`.
- **Escrita (decisão do utilizador, 01/11/2026): escreve e deteta perdas.** Depois de cada escrita, guardar o valor anterior e o novo. Se o XD voltar a ter o valor anterior com um `SyncStamp` mais recente do que a escrita, não aceitar como alteração nem reescrever às cegas: avisar a receção, que escolhe o número certo. Esta deteção é obrigatória, e substitui a regra simples de «última alteração» nesse caso. Mantêm-se as condições abaixo, e cada escrita tem de atualizar também o `SyncStamp`, para o XD saber que a ficha mudou.
- A escrita continua a ser só em `MobilePhone1`, sem tocar nos restantes campos.

**Ensaio na base de demonstração (01/11/2026, cliente `KeyId` 500, `Id` 502)**

- O utilizador escreveu um número de teste no primeiro campo de telefone do ecrã do XD: o valor ficou em **`ContactPhone`**, e não em `Phone1`. **Um número escrito nesse campo não é visto pelo adaptador atual.**
- Ao gravar, o XD preencheu o `SyncStamp` deste cliente (estava vazio). É uma observação de uma única edição: falta confirmar uma segunda edição.
- `terminalsync`, `cloudsync`, `recordaudit` e `xdcloudsynclog` continuaram vazias, e `cloudaccsync` manteve 3075 linhas. Nesta base não há sinal de sincronização a registar; o comportamento com terminais ou nuvem continua por provar.
- O Claude escreveu `MobilePhone1` diretamente neste cliente. A captura das 17:08 mostra os dois «Móveis» vazios; a das 17:13, depois de reabrir o XD, **mostra o valor no 1.º «Móveis»**: `MobilePhone1` confirmado, e o XD lê uma escrita direta, mas com o programa aberto continua a mostrar dados antigos.
- **Risco confirmado (17:16):** com a ficha aberta no XD, o Claude escreveu `912000996` em `MobilePhone1`; ao gravar outro campo, o XD repôs `912000998`, sem qualquer aviso. **O XD grava a ficha inteira, e uma escrita direta perde-se se a ficha estiver aberta nesse momento.**
- O `SyncStamp` mudou nas duas gravações feitas no XD e em nenhuma das duas escritas diretas: serve para saber que o XD gravou a ficha, mas não que campo mudou. O 3.º «Telefones» é `Phone2`.
- **Consequência para «última alteração»:** a reposição acima tem o `SyncStamp` mais recente, por isso seria tratada como a alteração mais nova e apagaria a correção feita na app. A regra de «prevalece a última alteração» não basta sem detetar este caso: decidido em «Vários contactos por cliente». Números de teste limpos, exceto `ContactPhone`, gravado pelo utilizador.
- **Ecrã «Contactos» do XD confirmado pela captura:** o 1.º «Telefones» é `ContactPhone` e o 2.º é `Phone1`; «Email Contacto» é `ContactEmail`. Por confirmar: 3.º «Telefones», «Móveis», «Email Geral» e «Outros telefones».
- **Achado sobre emails:** em 502 clientes ativos, `ContactEmail` está preenchido em 501 e `Email1` só em 1. O adaptador lê apenas `Email1`, por isso a importação traz quase sempre a ficha sem email. Com `ContactPhone` preenchido em 500, o mesmo vale para o primeiro telefone. Na leitura, considerar `ContactEmail` antes de `Email1`; na escrita, o campo certo do email é `ContactEmail`.

**Continua por provar (risco aceite pelo utilizador; não declarar como verificado)**

`entities` não tem triggers nem `ON UPDATE`. Tem `SyncStamp` (`timestamp`) e `SyncGuid`, e a base tem `terminalsync`, `cloudsync` e `recordaudit`. Uma escrita direta pode assim não chegar aos outros terminais nem à nuvem do XD. O utilizador considera rara a situação de vários terminais e não pediu confirmação ao fornecedor do XD: a escrita pode ser implementada, desligada por omissão. Rever antes de a ligar numa clínica com mais postos.

### R17 — Data de nascimento na ficha

Decisão G. Campo opcional na ficha, para fichas sem XD; com ligação, a data do XD prevalece e o campo fica só de leitura. Não é escrita no XD (não faz parte de R16). T6 passa a aceitar as duas origens, com as mesmas regras de 12:00, 29/02, recusas e um envio por ano. Tratar como dado pessoal: fora de logs, incluída na exportação RGPD e apagada na anonimização.

**Entrega Codex (01/11/2026):** campo opcional, validação de datas futuras e proteção backend da origem, criação/edição compatível com pedidos anteriores (omissão preserva; `null` retira), prioridade XD e data local anterior preservada na exportação. Anonimização apaga a data e a constraint da base reforça a regra. T6 passa a funcionar sem XD; falha XD só impede as fichas ligadas. Migration `PatientBirthDate` só adiciona a coluna e atualiza a constraint. `Validar.ps1` integral aprovado: Application 418 + 1 volume opcional ignorado, Admin 156, Domain 97, Angular 196, builds/formatação/lint e regressões VPS. Sem aplicação à base em uso, envios, commit ou push; T9 e browser/E2E não realizados.

### R15 — Número corrigido depois de marcar

- **Achado:** `OutboxProcessor` recusa enviar se o contacto mudou e a mensagem fica `Failed`. `ReminderRecovery` não planeia outra, porque já existe um lembrete que não está cancelado.
- **Efeito:** corrigir o telemóvel de um paciente depois de marcar faz perder o lembrete, a não ser que a consulta seja reagendada.
- **Aceitação:** o lembrete sai para o número atual, uma só vez, sem usar o número antigo; o teste `outdated-contact` continua a provar que o antigo nunca recebe.

### R2 — SMS de aniversário

- **Achado:** não há referências a `Birthday` em `backend/src`. Entrega obrigatória por `AGENTS.md`.
- **Aceitação:** a de T5 e T6 em `SMS-EXECUCAO-CLAUDE-CODEX.md`. Não criar um plano paralelo.

### R3 — Fecho de caixa cego

- **Achado:** `ClinicApplication.cs:739` (`PerformBlindCashCloseAsync`) calcula e devolve o resultado, sem persistência nem auditoria. A resposta traz os valores esperados.
- **Efeito:** pode repetir-se até bater certo, e não fica registo de quem fechou nem com que contagem.
- **Aceitação:** o fecho fica guardado e auditado segundo a decisão B; pedidos concorrentes não criam dois fechos; a contagem não pode ser refeita para ajustar ao esperado; o histórico pode ser consultado e reimpresso.
- **Testes:** integração com repetição, concorrência, papéis (Admin, Receção, Profissional) e gabinete errado.

### R4 — Pesquisa de pacientes

- **Achado:** `PatientsPageAsync` (`ClinicApplication.cs:102`) e a pesquisa em `:535` esperam por `SyncMatchingXdCustomersAsync` antes de consultar a base local. Limites de 3 s em `XdReadAdapter.cs:46`, `LOCATE` sem índice em `:105`, falhas sem registo em `:308`, e um GET que cria pacientes em `:306`.
- **Efeito:** com o XD lento ou inacessível, cada pesquisa pode atrasar segundos. O problema agrava-se com a ligação VPS → gabinete (I10).
- **Aceitação:** a pesquisa local responde sem esperar pelo XD, mesmo com o XD indisponível; o GET não escreve dados; a importação XD é uma ação explícita, autorizada e auditada; as falhas ficam registadas sem dados pessoais.
- **Decisão E:** a importação automática **fica**: com o XD ativo, os clientes entram sozinhos e o XD é a fonte de verdade. Sai apenas de dentro da pesquisa, que não pode esperar pelo XD nem escrever num GET. Proposta de execução: uma rotina periódica em segundo plano, só de leitura no XD, por gabinete com ligação ativa, idempotente, com auditoria e estado visível da última importação. A ação manual existente pode continuar.
- **Decidido pelo utilizador (01/11/2026):** se um cliente mudar de telemóvel no XD, a ficha ligada também muda. O código atual só cria fichas novas, por isso a rotina tem de passar a atualizar as ligadas; uma correção feita só na app é sobreposta na importação seguinte. Salvaguardas: um campo vazio no XD não apaga o contacto local, uma ficha anonimizada nunca é reidentificada, e a alteração fica auditada sem registar o número nos logs. Mostrar na ficha que o contacto vem do XD. O lembrete tem de sair para o número novo: coordenar com R15.
- **Testes:** XD simulado lento e indisponível; a pesquisa não muda dados.

### R5 — Fichas duplicadas online

- **Achado:** `FindOrCreatePatientAsync` (`OnlineBookingRepository.cs:172`) cria sempre uma ficha nova, e não há função de fusão.
- **Efeito:** um cliente habitual fica com o histórico dividido, e a ficha nova não tem autorização para lembretes (ligado a R1).
- **Aceitação:** segundo a decisão C. Não associar pedidos não verificados a fichas reais sem confirmação humana. Corrigir o nome do método se continuar a criar sempre.

### R6 — Reconciliação SMS

- **Achado:** em `OutboxProcessor.cs:125` não há tratamento de erro por item. Uma exceção interrompe o ciclo e, como a lista começa pela mensagem mais antiga, um erro persistente pode bloquear as restantes. Não está confirmado que o gateway lance exceções neste percurso.
- **Aceitação:** uma mensagem com falha não impede as outras; continua `Unknown`, nunca é reenviada; o erro fica registado sem telefone nem conteúdo.
- **Testes:** primeiro item falha e os seguintes são reconciliados; reinício; sem chamadas reais à uSendit.

### R7 — Acentos na pesquisa

- **Achado:** o backend usa `ILIKE` sem `unaccent`, por isso «Joao» não deve encontrar «João». A agenda já normaliza no browser (`agenda.ts:285`). Comportamento deduzido do código, não executado.
- **Aceitação:** pesquisa com e sem acentos dá o mesmo resultado em pacientes e na escolha de paciente da marcação; continua a usar índice (confirmar com `EXPLAIN`); a migration funciona no fluxo da VPS e o papel de runtime continua sem direitos de esquema.

### R8 — Agenda quando a atualização falha

- **Achado:** `agenda.ts:267` limpa as marcações em qualquer erro, incluindo a atualização automática de 60 s.
- **Aceitação:** um erro numa atualização mantém os últimos dados com um aviso e a hora da última atualização; ao mudar de dia não se mostram dados de outro dia.
- **Testes:** Vitest para os dois casos.

### R9 — Consultas de autorização

- **Achado:** validação do carimbo de segurança em todos os pedidos (`DependencyInjection.cs:152`); 5 leituras mais 1 por gabinete em `EstablishmentAccessService.cs:21`; o histórico repete esse percurso por gabinete em `ClinicRepository.cs:64`. A estimativa de mais de 100 consultas com 10 gabinetes **não foi medida**.
- **Aceitação:** medir primeiro. Resolver os acessos numa só leitura e sem ciclos por gabinete. A revogação de acesso, papel, módulo ou subscrição continua a ter efeito imediato: não introduzir cache que atrase a revogação sem decisão do utilizador.
- **Testes:** contagem de consultas com 1 e 10 gabinetes; os testes de permissões existentes continuam a passar.

- **Implementação de 01/11:** medição real antes da alteração: 6 SELECTs com um gabinete e 15 com dez. Depois: 4 em ambos, incluindo leitura de todos os contextos autorizados. Projeções tipadas só com os campos necessários, sem ciclo de consultas por gabinete no histórico. Mantidos snapshot de leitura, revalidação por pedido e intervalo de segurança; suspensão verificada imediatamente. Validação integral `Validar.ps1` aprovada: 428 Application + 1 volume opcional ignorado, 156 Admin, 97 Domain, 199 Angular; builds, formatação, lint e regressões VPS aprovados. A contagem refere-se ao serviço de autorização, não ao total de consultas de qualquer pedido HTTP; não foi feito ensaio de carga.

### R10 — VPS

- **Achado:** não há limites de memória nem `statement_timeout` em `deploy/`; os logs do EF abaixo de Fatal estão desligados (`DependencyInjection.cs:62`) e ficam 30 MB de logs por contentor; não foi encontrado alerta externo para paragem dos SMS.
- **Aceitação:** limites adequados à VPS sem afetar `pg_dump` nem o teste de restauro; registo de consultas lentas sem parâmetros nem dados pessoais; aviso visível no painel quando o envio para ou há mensagens atrasadas (coordenar com T7).
- **Testes:** regressões de `deploy/vps/tests`. Os scripts `.sh` ficam em LF.

### R11 — Interface

Medido com a build de produção no Edge e API simulada, em 17 rotas e 9 tamanhos (320 a 1920 px). Não houve transbordo de página, elementos cortados nem erros de JavaScript.

| Problema | Onde | Evidência |
|---|---|---|
| Campos com 13 px, abaixo dos 16 px que evitam o zoom no iOS | Pacientes, caixa, relatórios, configuração, equipa, conta. Origem provável em `styles-components.css` | Medido; zoom não testado em iPhone |
| Agenda com altura fixa de 640 px (`max-h-160`) | Telemóvel na horizontal: a grelha começa aos 291 px num ecrã de 390 px | Medido |
| Lista de receção repete todas as marcações | 13 712 px de página com 48 marcações; os totais ficam no fim | Medido |
| «Guardar alterações» com 24 px de altura | `online-booking-settings.ts:192` | Medido |
| Alvos de 28 px e 35 px, e opção de 18 px | `.chip-preset` (`settings.css:153`), `.icon-button` na caixa, opção em equipa/funcionários | Medido em tablet e telemóvel na horizontal |
| A grelha pode prender o deslizar da página (`overscroll-contain`) | Agenda em telemóvel | Só pelo CSS; testar com toque real |

- **Aceitação:** os problemas acima resolvidos sem regredir o desktop; `frontend/e2e/responsive.spec.ts` passa também em 768 e 1024 px e no telemóvel na horizontal; o teste responsivo passa a fazer parte da validação ou fica registado porque não pode.
- **Script usado (temporário, pode desaparecer):** `C:\Users\tiago\AppData\Local\Temp\claude\C--projects-GabineteFlow\9fee1251-5008-40d5-a55b-cc4768020e3a\scratchpad\sweep\sweep.mjs`.

### R12 — Limpeza

- `XdReadAdapter.cs:139` tem um `INSERT` no XD, contra a regra de só leitura. Hoje está inacessível porque `CustomerWrite` é `false` (`:84`, `ClinicApplication.cs:176`). Apagar `CreateCustomerAsync` em toda a cadeia e os respetivos testes.
- Fixar versões exatas de `postgres:18` e `caddy:2` (`deploy/vps/compose.yaml`), `aspnet:10.0` e `node:24` (`Dockerfile`). Verificar também `Dockerfile.admin` e `deploy/local/compose.yaml`. A mudança de versão do PostgreSQL tem de respeitar o volume existente.
- **Entrega Codex (01/11/2026):** escrita XD removida da interface, adaptador, wrappers API, criação local e fake de testes. `CustomerWrite=false` mantido no DTO por compatibilidade. O teste de criação local exige zero chamadas XD mesmo com capacidade de escrita simulada. `scripts/Validar.ps1` integral aprovado (Angular 192, Admin 156, Application 365 + 1 volume opcional ignorado, Domain 97; builds, formatação/lint e regressões VPS). Sem contacto com XD real. Fixação de imagens ainda pendente da coordenação I4.

### R13 — Nome da clínica na aplicação

- **Pedido explícito do utilizador (01/11/2026):** onde a aplicação apresenta «GabineteFlow» como nome, apresentar o nome da própria clínica, editável no painel Admin. A instalação tem uma única empresa e pode ter vários gabinetes.
- **Aceitação:** o Admin permite guardar o nome apresentado; a aplicação usa esse nome nos elementos de identidade, títulos de página e ecrãs de entrada, incluindo antes do login. A alteração mantém-se após reinício e é refletida ao recarregar a aplicação. Preservar o nome próprio de cada gabinete nos contextos em que identifica o local da consulta.
- **Implementação:** verificar primeiro se o nome comercial da empresa já serve como fonte, evitando definições duplicadas; disponibilizar antes do login apenas o nome público necessário. Validar comprimento e conteúdo e apresentar como texto. Não renomear assemblies, namespaces, cookies, chaves, IDs nem recursos de instalação.
- **Leitura inicial:** `Organization` já tem `TradeName` opcional e `LegalName` (máximo 150 caracteres) e `UpdateDetails`; o formulário Admin de criação já pede o nome comercial. O cabeçalho/rodapé de `frontend/src/app/layout/shell.html` e os títulos de `app.routes.ts` continuam fixos. Rever o percurso de edição no Admin e a disponibilização pública do nome; não usar o `clinicName` da sessão como nome global, porque identifica o gabinete selecionado.
- **Testes:** guardar/alterar no Admin; leitura pública sem expor informação privada; aplicação autenticada e sem sessão; reinício; nomes longos em telemóvel; vários gabinetes da mesma clínica.

## Sem trabalho por agora

Por decisão do utilizador, trabalho de escala só com um segundo cliente (I11). Fica registado, sem tarefa:

- A agenda tem 96 linhas por profissional: 5 624 elementos e 376 ms com 12 profissionais, 22 496 e 753 ms com 50 (medido num PC, com dados simulados).
- O rate limit em memória e os serviços de fundo dentro da API impedem uma segunda instância sem alterações.
- Atualização e monitorização são feitas VPS a VPS.
- O histórico clínico não tem paginação (`ClinicRepository.cs:820`) e a auditoria cresce sem limite por decisão.

## Pontos já verificados que não precisam de correção

- O envio em segundo plano corre em âmbito de sistema, fora de um pedido HTTP (`OrganizationDataScope.cs:22`). Pelo código, as políticas RLS não o bloqueiam. Não foi executado com o papel de runtime.
- O carregamento inicial tem cerca de 90 kB transferidos e as rotas são carregadas a pedido.

## O que esta revisão não cobriu

Não foram executados a suite completa, testes de carga, auditoria de CVE nem testes em telemóvel físico. O backend foi revisto só por leitura de código. Na simulação, vários ecrãs ficaram quase vazios (como comunicações), a página pública de marcação não carregou conteúdo e os diálogos não foram abertos. Também ficaram de fora ficheiros como `TeamAdministrationService` e as análises do Admin.
