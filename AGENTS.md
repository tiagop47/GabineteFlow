# AGENTS.md — GabineteFlow

Instruções para agentes de código (Codex/ChatGPT, Claude Code, Antigravity) que trabalham neste repositório. Vários agentes editam **a mesma árvore em simultâneo**: leia a secção «Coordenação» antes de tocar em qualquer ficheiro.

## Fonte central e início de trabalho

Este ficheiro é a **fonte central das instruções partilhadas** de todos os agentes neste repositório. `CLAUDE.md` serve apenas de entrada para o Claude e remete para aqui. Não duplicar regras em ficheiros específicos de cada ferramenta nem criar outros `AGENTS.md` com regras concorrentes. Instruções da plataforma e pedidos explícitos do utilizador mantêm a respetiva precedência; uma melhoria técnica não revoga decisões de produto.

Antes de trabalhar:

1. Ler este ficheiro, [o índice documental](docs/README.md), [a coordenação](docs/COORDENACAO-AGENTES.md) e o diff/estado Git. Ler [o estado do produto](docs/ESTADO-PRODUTO.md) para conhecer pendências e limites da validação.
2. Identificar o contrato da área pelo índice e lê-lo antes de alterar comportamento. SMS e funcionários têm leituras obrigatórias indicadas abaixo.
3. Reservar os ficheiros na coordenação antes de editar; delimitar responsabilidades e validação quando houver colaboração.
4. Corrigir a causa com a menor alteração coerente, preservar trabalho alheio e apresentar provas e limitações no fim.

As fontes têm funções diferentes: **regras permanentes aqui; contratos nos documentos da área; pendências e aceitação em `ESTADO-PRODUTO.md`; reservas e passagens em `COORDENACAO-AGENTES.md`**. Uma pendência não se transforma numa garantia por estar escrita neste ficheiro.

## Critérios de qualidade e segurança

Aplicar estes critérios nas áreas alteradas. As lacunas existentes continuam pendentes até haver implementação e prova; não declarar o produto seguro ou pronto apenas por cumprir documentação ou ter testes aprovados.

- **Autorização:** verificar no backend utilizador, papel, atividade, gabinete, empresa e módulos. Cobrir acessos negados, identificadores de outro gabinete e revogação de acesso. Nunca alargar permissões para contornar erros; falhas na resolução de acesso devem impedir a operação.
- **Privacidade:** seguir o percurso completo dos dados, incluindo mensagens, texto livre, exportações, erros, caches e backups. Anonimizar uma ficha não garante anonimização das suas cópias. Preservar os identificadores e estados necessários à auditoria e reconciliação, removendo dados identificadores que não precisem de ser conservados; documentar as exceções no contrato da área.
- **Logs e segredos:** preferir eventos estruturados com identificadores técnicos e códigos de erro. Não registar corpos de pedidos/respostas, contactos, conteúdo clínico, credenciais ou exceções de fornecedores sem tratamento. Regex de ocultação é defesa adicional; testar com dados fictícios também em texto livre e exceções encadeadas. Segredos nunca entram em fixtures, relatórios, screenshots ou Git.
- **Backups e recuperação:** proteger também cópias manuais e temporárias; incluir chaves/certificados necessários ao restauro sem confundir compressão com cifra. Verificar permissões, cifra, retenção, falhas e restauro numa instalação isolada. A chave privada de recuperação deve ficar fora da VPS e do próprio arquivo cifrado. Não eliminar a última cópia recuperável antes de verificar a nova.
- **Abuso de endpoints públicos:** normalizar contactos antes de comparar limites e chaves; aplicar limites no backend e preservar idempotência. Provar que pedidos inválidos, repetidos ou concorrentes não criam gravações parciais, duplicados nem indisponibilidade desnecessária para a clínica.
- **Concorrência e integrações:** preservar transações, locks, versões e atomicidade de reservas/créditos. Cobrir repetição, timeout, reinício e falhas parciais. Resultado desconhecido de um envio não autoriza repetição; manter a reconciliação possível.
- **Dependências e operação:** verificar vulnerabilidades conhecidas nas dependências diretas e transitivas de backend e frontend, com os comandos de referência abaixo. Registar data, comando, âmbito, resultados e falhas de consulta na pendência de segurança correspondente em `docs/ESTADO-PRODUTO.md`; ausência de resultados não prova ausência de vulnerabilidades. Atualizações exigem compatibilidade e regressões; não introduzir GitHub Actions nem trabalho de escala adiado.
- **Provas proporcionais ao risco:** para correções de segurança ou integridade, acrescentar regressões que falhem antes da correção e cubram o comportamento observável. Usar dados fictícios. Distinguir análise estática, execução local, fornecedor simulado e aceitação real. Manter a validação integral obrigatória e a restrição de contentores descritas abaixo.

## O produto

Plataforma operacional para gabinetes/clínicas (agenda, pacientes, equipa, caixa, comunicações SMS/email, marcação online). Integração XD **só de leitura, exceto telemóvel e email de clientes já ligados** (decisão do utilizador de 01/11/2026; condições em `docs/XD-VALIDACAO.md`): nunca criar nem apagar clientes, nem tocar em dados fiscais. O XD continua responsável pela faturação, e a aplicação funciona sem XD até o cliente o comprar. Dados de saúde de pacientes — RGPD aplica-se; nunca registe telefones, emails, NIF ou passwords em logs.

Stack: ASP.NET Core 10 (SDK em `backend/global.json`), EF Core 10, PostgreSQL 18, Angular 21, Caddy/Docker na VPS.

```text
backend/src/
  GabineteFlow.Domain/          entidades e invariantes (sem dependências)
  GabineteFlow.Application/     serviços, DTOs, PasswordPolicy
  GabineteFlow.Infrastructure/  EF Core, repositórios, migrations, Identity
  GabineteFlow.Api/             API da clínica + Angular compilado em wwwroot (https://localhost:7240)
  GabineteFlow.Admin.*/         painel da plataforma: empresas, subscrições, backups (https://localhost:7241)
  GabineteFlow.Communications/  SMS (uSendit) e email (Mailgun), outbox
backend/Tests/                  Domain.Tests, Application.Tests, Infrastructure.Tests, Api.Integration.Tests, Infrastructure.Integration.Tests, Admin.Tests
frontend/                       Angular
deploy/vps/                     instalação e atualização na VPS (instalar.sh, atualizar.sh, publicar.sh)
deploy/local/                   stack local igual à VPS (scripts/Local-Prod.ps1)
docs/                           documentação funcional e de contratos (português)
```

## SMS: prioridade crítica

Lembrete 24 horas antes da consulta e SMS de aniversário são entrega obrigatória. **Antes de tocar em SMS, créditos ou uSendit, ler `docs/SMS-REGRAS-PRODUTO.md`** (regras) e `docs/SMS-ATIVACAO.md` (configuração e aceitação). Nunca, em nenhum caso:

- enviar mensagens de teste a pacientes reais ou a quem recusou;
- recorrer à conta ou ao saldo principal quando o de uma empresa acaba ou não pode ser lido;
- reenviar às cegas depois de um timeout;
- enviar aniversários sem data de nascimento válida (da ficha ou do XD) ou a quem recusou;
- declarar pronto sem prova de agendamento persistente e de envio/entrega no fornecedor.

## Uma empresa por instalação (decisão de 31/10/2026)

- Decisão do utilizador: **uma VPS por cliente, uma empresa por instalação e vários gabinetes**. Retirar suporte multiempresa e os modos `Tenancy__Enabled`; não voltar a introduzir seleção/encaminhamento entre empresas. A instalação deve resumir-se a um comando, com o DNS já apontado. Contrato e aceitação: `docs/INSTALACAO-EMPRESA-UNICA.md` e `docs/ESTADO-PRODUTO.md`.
- Há um único cliente, em fase de validação: trabalho de escala (I11) só com um segundo cliente.
- O painel Admin nunca é publicado na Internet: corre na VPS só em loopback e abre-se por túnel SSH. Não pôr credenciais SMS de produção no painel que corre no PC com `scripts/Painel-Admin-VPS.ps1`: a API da VPS não partilha essas chaves.

## Um único modelo operacional

- A empresa e o **líder** são configurados uma vez no painel Admin; o líder gere os gabinetes e cria funcionários na app (`/api/team/members`). A API **não** cria utilizadores nem gabinetes ao arrancar e recusa os comandos antigos `--initialize`/`--bootstrap`.
- Preservar os identificadores de propriedade, dados e chaves existentes. O isolamento entre empresas (políticas RLS, filtros EF e escopos) foi retirado por decisão do utilizador de 02/11/2026: **não o voltar a introduzir**. Cada cliente tem o seu servidor e a sua base. A coluna `OrganizationId` continua a identificar a única empresa. As consultas filtram sempre por gabinete (`ClinicId`) ou empresa: isto continua a ser obrigatório, porque já nenhum filtro global o faz por elas. Uma base antiga com várias empresas continua a ser recusada (`InstallationCompany`) e exige separação explícita, sem escolher a primeira, fundir ou apagar dados automaticamente.
- A seleção de gabinete continua necessária quando há vários acessos. Revalidar acessos, papéis, atividade e módulos no backend; a remoção de multiempresa não alarga permissões.

Testar o percurso real de uma empresa com vários gabinetes, incluindo receção, profissionais e líder.

## Funcionários, equipa e agenda

Um funcionário são cinco entidades (`AspNetUsers`, `StaffMember`, `EstablishmentAccess`, `Practitioner`, `PractitionerStaffLink`), associadas sempre por identificador, nunca por nome. Equipa e Agenda mostrarem contagens diferentes é muitas vezes correto. **Antes de tocar nesta área, ler `docs/MODELO-FUNCIONARIOS.md`.** Não alargar permissões para esconder falhas de sincronização.

## Comandos

**Não criar nem arrancar contentores sem pedido explícito do utilizador.** Isto inclui `docker compose up` e `scripts/Validar.ps1`, que cria e arranca as suas próprias bases descartáveis. Quando essa operação não estiver autorizada, executar os checks disponíveis e reportar a validação integral como pendente; nunca apresentá-la como aprovada nem contar integrações ignoradas como sucesso.

```powershell
# Só com autorização explícita: PostgreSQL de dev (127.0.0.1:55432)
docker compose up -d

# Backend
dotnet build GabineteFlow.slnx
dotnet test backend/Tests/Api.Integration.Tests --artifacts-path .local/team-tests --filter "FullyQualifiedName~Team"

# Frontend (pasta frontend/)
npm test            # Vitest
npm run lint        # ESLint
npm run lint:ui     # tokens/guidelines de UI (strict)
npm run format:check
npm run build
npm audit          # dependências diretas e transitivas, incluindo desenvolvimento

# Auditoria backend (raiz; requer SDK e acesso às fontes de vulnerabilidades)
dotnet package list --project GabineteFlow.slnx --vulnerable --include-transitive

# Gate conjunto de dependências (raiz; sem contentores)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Auditar-Dependencias.ps1

# Formatação C#
dotnet tool restore; dotnet csharpier check .
```

- Os testes de integração precisam de PostgreSQL com permissão `CREATE DATABASE`: defina `GABINETEFLOW_TEST_POSTGRES` (`Host=localhost;Port=55432;Database=postgres;Username=gabineteflow;Password=...`). Sem ela, os `[PostgresFact]` são ignorados e os testes do Admin falham no fixture.
- O utilizador costuma ter a API a correr, o que **bloqueia `backend/src/GabineteFlow.Api/bin`**. Compile/teste para outra pasta: `dotnet test <projeto> --artifacts-path <pasta-temporária>`. Não mate o processo dele.
- **Sem GitHub Actions por decisão do utilizador (31/10/2026).** Antes de entregar alterações ou fazer push, executar `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1`: auditoria de dependências, CSharpier, Prettier, ESLint, lint:ui, builds de produção/Release, toda a suite backend/Angular e regressões dos scripts VPS. Não dispensar a suite por a mudança parecer pequena. A execução depende da autorização de contentores indicada acima; sem ela, a validação fica pendente. A auditoria conjunta também pode correr separadamente, sem contentores; exit 0 indica relatório limpo, 1 vulnerabilidades e 2 consulta falhada/incompleta. Os relatórios ficam em `.local/dependency-audit/`.
- Ativar neste clone `git config core.hooksPath .githooks`. O hook pre-push executa a validação completa, exige árvore limpa e recusa revisões diferentes de HEAD. Não usar `--no-verify` nem desativar o hook para ultrapassar falhas. Novos clones precisam de ativar o hook. Push já não publica automaticamente na VPS; atualização é explícita por `deploy/vps/atualizar.sh`.

## Regras que já causaram problemas

1. **Nunca** `dotnet ef migrations remove` (sobretudo com `--no-build`): já apagou a migration de outro agente. Gere migrations a partir de `backend/src/GabineteFlow.Infrastructure` (`dotnet ef migrations add Nome`, sem `-s Api`, sem `--no-build`) e confirme que o `Up()` só tem as suas alterações. Para desfazer a sua, apague os dois ficheiros e reponha o snapshot à mão.
2. **`POSTGRES_PASSWORD` do Windows** pertence a outro projeto e não é a do contentor. O código de dev lê primeiro o `.env` da raiz. Ao correr `docker compose` à mão, remova a variável do ambiente.
3. **Scripts `.sh` em LF** (`.gitattributes`). Um CRLF parte o bash na VPS.
4. **Não escreva dados de negócio diretamente na base** (inserts SQL, DbContext em scripts soltos). Use a API/serviços (`TeamAdministrationService`, provisionamento do Admin): aplicam limites de subscrição, auditoria, `must_change_password` e regras de agenda.
5. **Passwords:** a regra é única, `Application/Security/PasswordPolicy.cs` (API via `PasswordPolicyValidator`, painel Admin e `instalar.sh`). Alterar a regra = alterar aí e nas mensagens do Angular/Admin.
6. **Nunca** faça commit de `.env`, `deploy/vps/.env`, `secrets/`, `.local/` ou credenciais. Não faça commits nem push sem pedido explícito do utilizador.
7. Não use `docker compose down -v`: apaga os volumes de dados.

## Convenções

### UI/UX — trabalho prioritário para colaboração

Por pedido explícito do utilizador, este é o **índice de problemas da auditoria UI/UX de 07/11/2026** para os agentes ajudarem. O contrato visual continua em [UI-GUIDELINES.md](docs/UI-GUIDELINES.md); donos, reservas, resultados e passagens ficam na [coordenação](docs/COORDENACAO-AGENTES.md), e a aceitação real no [estado do produto](docs/ESTADO-PRODUTO.md). Não criar outro `agents.md` nem relatórios concorrentes. Confirmar o código atual e reproduzir antes de corrigir: achados estáticos ou hipóteses de concorrência não são prova de falha no browser.

**Como assumir:** escolher um ID abaixo, consultar reservas, publicar âmbito/ficheiros/prova na coordenação e só depois editar. Não tomar ficheiros por estarem aparentemente parados. Lotes pequenos, independentes, com regressão antes/depois; um agente integra e executa o gate quando a árvore estiver estável. Não executar `npm ci` ou o gate enquanto outros agentes compilam/editam. Uma tarefa só fecha com comportamento observável correto; testes unitários, E2E e aceitação humana são provas distintas.

Prioridades: **P1** confiança, dados, permissões e recuperação; **P2** eficiência, acessibilidade e consistência. Caminhos abaixo relativos a `frontend/src/app/`, salvo indicação.

| ID / prioridade | Problema e ponto de partida                                                                                                                                                                     | Resultado a provar                                                                                                                                                                                                                      |
| --------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| UX-01 / P1      | Venda com resposta perdida: mudar carrinho/cliente pode renovar a chave sem reconciliar a primeira operação (`features/sales/sales.ts`).                                                        | Uma intenção não duplica venda/movimento após timeout. Conservar identidade da operação incerta e reconciliar; não repetir escritas automaticamente nem confundir erro de rede com falha de gravação.                                   |
| UX-02 / P1      | Registo clínico: repetição de criação após resposta perdida, carregamento inicial que pode sobrescrever edição e conflito 412 sem recuperação (`features/patients/clinical-record-editor.*`).   | Não duplicar notas, não sobrescrever texto já introduzido e permitir resolver versão obsoleta conservando rascunho em memória. Não guardar dados clínicos em localStorage.                                                              |
| UX-03 / P1      | Gaveta móvel permite foco/scroll atrás do menu (`layout/shell.*`).                                                                                                                              | Abertura/fecho, Tab, Shift+Tab, Escape e rota atual funcionam; fundo não interativo; foco regressa ao botão do menu. Provar a 390px e com teclado.                                                                                      |
| UX-04 / P1      | Seletor de gabinete com semântica listbox e ações aninhadas, teclado/restauro de foco incompletos (`layout/shell.*`).                                                                           | Escolher/predefinir sem interativos aninhados, nome/estado acessíveis, Escape e foco previsíveis; erro/revogação não deixa foco no body nem dados de outro gabinete. Coordenar com UX-03 por partilhar ficheiros.                       |
| UX-05 / P1      | Revisão pública pode conservar telefone antigo: `computed` lê Reactive Forms sem dependência reativa (`features/online-booking/public-booking.ts`).                                             | Rever → voltar → corrigir número/indicativo → rever mostra o contacto realmente enviado; placeholder acompanha indicativo. Não alterar consentimento, normalização ou idempotência por conveniência visual.                             |
| UX-06 / P1      | Datas iniciais e atalhos de Relatórios usam UTC/fuso do navegador (`features/reports/reports.ts`).                                                                                              | Hoje/semana/mês, dia do fecho e hora impressa seguem o fuso do gabinete, incluindo meia-noite, início do mês/semana e horário de verão.                                                                                                 |
| UX-07 / P1      | Ficha não recarrega identidade após alterações/anonimização; compras tardias podem ser atribuídas à ficha seguinte (`features/patients/patient-detail.*`).                                      | Após guardar/anonimizar, atualizar identidade, versão, ações e listas dependentes; respostas antigas não substituem paciente atual. Reproduzir a corrida de navegação antes de a declarar confirmada. Respeitar reserva de privacidade. |
| UX-08 / P1      | Bloqueio de ecrã espera pelo logout; conta com mudança obrigatória sem saída e destino perdido na seleção de gabinete (`core/screen-lock.ts`, `features/account/`, `features/establishments/`). | Dados ocultos imediatamente ao bloquear, mesmo sem rede; servidor continua a invalidar sessão e reentrada exige autenticação. Logout sempre disponível; destino interno validado sobrevive aos passos de entrada sem alargar acessos.   |
| UX-09 / P2      | Falhas apresentadas como zero/vazio ou sem recuperação: Agenda, nova marcação, horários, comunicações, módulos e conflitos XD.                                                                  | Distinguir carregamento, ausência real, dados antigos, erro e falta de permissão; «Tentar novamente» executável em leituras; não repetir mutações. Estatísticas não mostram zeros inventados após erro.                                 |
| UX-10 / P2      | Hoje congela hora/contagens; atalhos genéricos e regresso a listas/agenda perde contexto (`features/today/`, `features/agenda/`, `features/patients/`).                                         | Estado atualizado, antiguidade explícita em falha, atalhos mantêm intenção e Voltar conserva filtros/página. Não pôr contactos, pesquisas identificadoras ou notas no URL/armazenamento persistente.                                    |
| UX-11 / P2      | Fechar editor/mudar modelo pode perder trabalho; ações destrutivas num clique (horários, modelos, pedidos online, acessos).                                                                     | Proteger alterações por guardar e confirmar ações de efeito relevante, ou permitir anulação real quando suportada. Não acrescentar confirmações indiscriminadas a tarefas reversíveis; não prometer «Anular» sem operação segura.       |
| UX-12 / P2      | Configuração apresenta módulos Email/Sms inexistentes no catálogo; códigos de envio/dependências, PT-BR e terminologia inconsistentes.                                                          | Estados vindos do catálogo real; sem portal comercial inventado ou códigos técnicos na UI. PT-PT, maiúscula só inicial, termos coerentes e próximo passo claro. Não reativar módulos/rotas ocultos sem decisão de produto.              |
| UX-13 / P2      | CSS legado diverge das primitivas: texto <12px, bordas/foco/WhatsApp com contraste insuficiente; lint não cobre todo o CSS (`frontend/src/*.css`, `shared/ui/`, features).                      | Migrar incrementalmente para tokens/primitivas; medir contraste computado e tamanhos reais. Não apagar camada legacy em bloco nem alterar baseline para esconder falhas; manter impressão e responsivo.                                 |
| UX-14 / P2      | Agenda cria 96 paragens de teclado por profissional; toast temporizado pode remover ação focada (`features/agenda/agenda.*`, `shared/ui/toast.ts`).                                             | Percurso eficiente por teclado, foco móvel/setas ou alternativa de lista; avisos com ação não desaparecem durante foco/interação. Provar foco inicial/restaurado e ausência de bloqueio.                                                |
| UX-15 / P2      | Ficha da receção abre/carrega área clínica proibida; vista clínica própria omite campos autorizados; inativos filtrados só na página da equipa.                                                 | UI adaptada às capacidades sem alargar backend; mostrar conteúdo já autorizado; filtros/paginação coerentes no servidor. Não conceder edição de registos alheios ou acesso clínico para esconder erros.                                 |
| UX-16 / P2      | Cobertura responsiva/axe incompleta: vendas, artigos, entrada e estados de menu/diálogo não integralmente exercitados (`frontend/e2e/`).                                                        | Matriz 390/1024/1440, líder/receção/profissional, erro/vazio/carregamento e overlays; teclado, zoom e leitor de ecrã além de axe. Medir sucesso, erros, ações e tempo com utilizadores representativos, sem inventar métricas.          |

**Já corrigido no primeiro lote — preservar:** impressão da Caixa é resumo, não fecho; fecho persistente de Relatórios mantém identidade própria; erros de venda/movimento/artigo aparecem no diálogo e preservam os campos; guardar acesso mantém o papel existente ao mudar pessoa/gabinete. Provas e limites na coordenação. Isto **não** fecha UX-01 nem significa aceitação visual/produção.

**Limites comuns:** sem redesenho por gosto, nova biblioteca visual, alargamento de permissões ou funcionalidades fora de produto. Uma ação principal por vista; formulários com rótulos/erros associados; foco visível; alvos ≥40px; texto ≥12px e campos ≥16px; datas no fuso do gabinete. Usar só dados sintéticos; sem SMS/XD reais, dados de negócio diretos, commit/push/deploy ou contentores não autorizados. Cumprir o gate obrigatório da secção Comandos e reportar explicitamente o que ficou por testar.

### Horários orientam disponibilidade; não bloqueiam trabalho manual

- Por instrução explícita do utilizador, definir horário habitual é **opcional**. Um colaborador com conta, acesso ao gabinete e perfil de agenda ativos pode entrar, trabalhar e criar marcações manuais sem horário configurado.
- Criação e reagendamento manuais permitem horas extra, pausas, dias de ausência e outros períodos fora do horário habitual. Não exigir preencher/desativar o horário para guardar; registar a exceção na auditoria existente.
- Preservar os controlos de sobreposição de paciente/profissional, deslocação entre gabinetes, atividade do perfil e autorização. Não confundir ausência de horário com ausência de perfil ou de acesso.
- Sugestões de vagas e marcação pública usam disponibilidade publicada; esta regra de flexibilidade é para operações manuais da equipa.

### Sem limite de utilizadores por organização

- Por instrução explícita do utilizador, **não deve haver limite de utilizadores ativos por organização**.
- As clínicas não devem ser bloqueadas ao criar, atribuir ou reativar funcionários por tetos de subscrição (`subscription.MaxActiveUsers`).
- O painel Admin deve apresentar o número de utilizadores ativos sem impor ou exibir limites restritivos (ex.: mostrar apenas utilizadores ativos ou «Ilimitado» em vez de `6 / 10`).

### Regras gerais

- Texto visível ao utilizador e documentação em **português de Portugal**. Código, identificadores e comentários em inglês, curtos e só quando explicam o porquê.
- Siga o estilo do ficheiro que edita (densidade de comentários, nomes, idioma). Formatação: csharpier (C#) e prettier (frontend).
- Autorização é sempre repetida no backend; capacidades da sessão (`/api/auth/me`) só controlam a UI.
- Erros HTTP: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 recurso inexistente ou fora do âmbito autorizado (gabinete/empresa), 409 conflito, 412 versão obsoleta. Respeitar a partilha de pacientes pela única empresa; não exigir que todos os recursos pertençam exclusivamente ao gabinete atual nem reintroduzir isolamento multiempresa.
- Novos endpoints para funcionários ficam bloqueados por omissão (`EmployeeAccessFilter`).
- Queries usam LINQ, navegações e projeção com `Select`, sem `Include`. SQL apenas para primitivas sem equivalente seguro em EF e no adaptador XD; preservar locks e atomicidade. Contrato em `docs/API-TIPOS-E-CONSULTAS.md`.

## Coordenação

### Ajuda entre agentes

O Claude Code pode pedir ajuda ao **Codex (ChatGPT)** e ao **Gemini (Antigravity/AGY)** quando precisar: diagnóstico, revisão, testes de regressão ou uma parte do trabalho noutra área. O pedido é feito em `docs/COORDENACAO-AGENTES.md` com uma entrada `### AAAA-MM-DD — Claude Code → Codex|Gemini — <tema>` que diga o que é preciso, os ficheiros envolvidos e o que não deve ser tocado. Codex e Gemini: quando lerem um pedido destes, respondam na mesma página (`<Agente> → Claude Code`), reservem os ficheiros antes de editar e indiquem o que foi verificado. O mesmo vale no sentido inverso: podem pedir ajuda ao Claude Code da mesma forma.

`docs/COORDENACAO-AGENTES.md` é o canal entre agentes:

1. Leia-o antes de começar. Mantenha só reservas, decisões e pendências úteis; o histórico concluído fica no Git.
2. Reserve os ficheiros que vai tocar com uma entrada datada no topo: `### AAAA-MM-DD — <Agente> — <tema> (em curso)`.
3. Respeite ficheiros reservados por outros. Não reverta trabalho alheio; se a árvore não compila por causa do trabalho de outro agente, valide numa `git worktree` isolada.
4. No fim, marque `(concluído)` com o que foi verificado (testes, contagens) e o que **não** foi verificado.
5. Antes de apagar ou reescrever dados da base de dev, confirme que nenhum outro agente está a trabalhar nela.

## Documentação

- Começar por `docs/README.md`; atualizar o contrato existente da área. Não criar outro plano/relatório para repetir decisões e estados já documentados.
- `docs/ESTADO-PRODUTO.md` concentra a aceitação pendente; `docs/COORDENACAO-AGENTES.md` contém reservas/pedidos úteis atuais. Histórico concluído fica no Git.
- Antes de apagar ou renomear documentos, preservar decisões/pendências válidas e atualizar referências. Remover afirmações substituídas, não as repetir como recomendações atuais.
