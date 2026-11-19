# AGENTS.md — GabineteFlow

Instruções partilhadas por todos os agentes (Codex/ChatGPT, Claude Code, Gemini/Antigravity, OpenCode). Vários agentes editam **a mesma árvore em simultâneo**. Esta é a fonte central: `CLAUDE.md` só remete para aqui; não duplicar regras noutros ficheiros nem criar outros `AGENTS.md`. Instruções da plataforma e pedidos explícitos do utilizador têm precedência; uma melhoria técnica não revoga decisões de produto.

Cada fonte tem uma função: **regras permanentes aqui; contratos nos documentos da área ([índice](docs/README.md)); pendências e aceitação em [ESTADO-PRODUTO.md](docs/ESTADO-PRODUTO.md); reservas e passagens em [COORDENACAO-AGENTES.md](docs/COORDENACAO-AGENTES.md)**. Uma pendência não passa a garantia por estar escrita.

## Início de trabalho

1. `git status` e o diff dos ficheiros que vai tocar: uma alteração existente pode ser de outro agente.
2. Coordenação: ler o protocolo (topo) e as entradas abertas — `rg -n "^### .*(em curso|por assumir)" docs/COORDENACAO-AGENTES.md` — e abrir só as que tocam a sua área.
3. Contrato da área pelo [índice](docs/README.md) e a secção correspondente de `ESTADO-PRODUTO.md`. Leituras obrigatórias: SMS e funcionários (abaixo).
4. Reservar os ficheiros na coordenação antes de editar. Corrigir a causa com a menor alteração coerente, preservar trabalho alheio e terminar com provas e limitações.

## Leitura económica

O contexto é partilhado e caro; ler com objetivo.

- Procurar antes de abrir: `rg`/Grep com `glob` ou tipo, depois ler só o intervalo relevante. Não abrir ficheiros inteiros de milhares de linhas, `package-lock.json`, migrations antigas, `*.Designer.cs`, `*ModelSnapshot.cs` nem saídas compiladas (`bin/`, `obj/`, `dist/`, `wwwroot/`, `node_modules/`, `.angular/`). O Claude Code tem estas leituras e os `.env` bloqueados em `.claude/settings.json`.
- Documentos grandes (`UI-GUIDELINES.md`, `SCHEDULING.md`, `ARTIGOS-E-VENDAS.md`, `COMUNICACOES.md`, `ESTADO-PRODUTO.md`): listar os títulos (`rg -n "^#" <ficheiro>`) e ler a secção necessária.
- Testes filtrados durante o trabalho (`--filter`, `npx ng test --watch=false --include <ficheiro>` na pasta `frontend/`); a suite completa fica para o gate. Redirecionar saídas longas para `.local/<tarefa>.log` e ler só o resumo/falhas (`Select-String`/`rg -n "error|failed|Falh"`).
- Na coordenação, escrever entradas curtas (protocolo, ponto 8). Histórico e diagnósticos ficam no Git, não nesta página nem neste ficheiro.

## Critérios de qualidade e segurança

Aplicar nas áreas alteradas. Lacunas existentes continuam pendentes até haver implementação e prova; não declarar o produto seguro ou pronto por cumprir documentação ou ter testes aprovados.

- **Autorização:** verificar no backend utilizador, papel, atividade, gabinete, empresa e módulos. Cobrir acessos negados, identificadores de outro gabinete e revogação. Nunca alargar permissões para contornar erros; falha na resolução de acesso impede a operação.
- **Privacidade:** seguir o percurso completo dos dados (mensagens, texto livre, exportações, erros, caches, backups). Anonimizar uma ficha não anonimiza as cópias. Conservar identificadores/estados necessários à auditoria e reconciliação, remover o resto; exceções no contrato da área.
- **Logs e segredos:** eventos estruturados com identificadores técnicos e códigos de erro. Nunca registar corpos de pedidos/respostas, contactos, conteúdo clínico, credenciais ou exceções de fornecedores sem tratamento. Regex de ocultação é defesa adicional; testar com dados fictícios, incluindo texto livre e exceções encadeadas. Segredos nunca em fixtures, relatórios, screenshots ou Git.
- **Backups:** proteger também cópias manuais e temporárias; incluir chaves/certificados do restauro; compressão não é cifra. Verificar permissões, cifra, retenção, falhas e restauro isolado. Chave privada de recuperação fora da VPS e do arquivo. Não eliminar a última cópia recuperável antes de verificar a nova.
- **Endpoints públicos:** normalizar contactos antes de comparar limites/chaves; limites no backend; idempotência. Pedidos inválidos, repetidos ou concorrentes não criam gravações parciais, duplicados nem indisponibilidade.
- **Concorrência e integrações:** preservar transações, locks, versões e atomicidade de reservas/créditos. Cobrir repetição, timeout, reinício e falhas parciais. Resultado desconhecido de um envio não autoriza repetição.
- **Dependências:** auditar diretas e transitivas (comandos abaixo); registar data, comando, âmbito, resultados e falhas de consulta na pendência de segurança de `ESTADO-PRODUTO.md`. Ausência de resultados não prova ausência de vulnerabilidades. Atualizações exigem compatibilidade e regressões.
- **Provas proporcionais ao risco:** correções de segurança/integridade levam regressões que falham antes e cobrem o comportamento observável, com dados fictícios. Distinguir análise estática, execução local, fornecedor simulado e aceitação real.

## O produto

Plataforma operacional para gabinetes/clínicas: agenda, pacientes, equipa, caixa, SMS/email, marcação online. Dados de saúde — RGPD; nunca registar telefones, emails, NIF ou passwords em logs. Stack: ASP.NET Core 10 (SDK em `backend/global.json`), EF Core 10, PostgreSQL 18, Angular 21, Caddy/Docker na VPS.

```text
backend/src/  Domain (sem dependências) · Application (serviços, DTOs, PasswordPolicy) · Infrastructure (EF, migrations, Identity)
              Api (clínica + Angular em wwwroot, https://localhost:7240) · Admin.* (painel, https://localhost:7241) · Communications (uSendit, Mailgun, outbox)
backend/Tests/  Domain, Application, Infrastructure, Api.Integration, Infrastructure.Integration, Admin
frontend/ Angular · deploy/vps/ instalar/atualizar/publicar.sh · deploy/local/ stack igual à VPS · docs/ contratos (PT)
```

- **XD:** só leitura, exceto telemóvel e email de clientes já ligados (decisão de 01/11/2026; condições em `docs/XD-VALIDACAO.md`). Nunca criar/apagar clientes nem tocar em dados fiscais. O XD fatura; a app funciona sem XD.
- **Plataforma partilhada multi-empresa (19/11/2026):** decisão do utilizador que substitui «uma empresa por instalação» (31/10) e «sem isolamento entre empresas» (02/11). Tenant = empresa (`OrganizationId`); o gabinete continua a unidade operacional. Base partilhada com filtros explícitos por empresa/gabinete em todas as consultas e escritas, FKs compostas e RLS como segunda barreira (contexto local à transação, falha fechada sem âmbito, papel runtime sem BYPASSRLS). Slug/host nunca concedem autorização. A migração é faseada (F1–F6); `InstallationCompany` mantém-se até F5 e só se aceita uma segunda empresa real depois do ensaio completo. Contrato e fases: `docs/PLATAFORMA-MULTIEMPRESA.md`; o contrato antigo `docs/INSTALACAO-EMPRESA-UNICA.md` descreve as instalações atuais até à migração.
- **Admin:** nunca publicado na Internet; corre em loopback na VPS e abre-se por túnel SSH. Não pôr credenciais SMS de produção no painel local de `scripts/Painel-Admin-VPS.ps1`.
- **Modelo operacional:** empresa e **líder** configurados uma vez no Admin; o líder gere gabinetes e cria funcionários na app (`/api/team/members`). A API não cria utilizadores/gabinetes ao arrancar e recusa `--initialize`/`--bootstrap`. Seleção de gabinete continua necessária com vários acessos; revalidar acessos, papéis, atividade e módulos no backend. Preservar identificadores, dados e chaves existentes. Testar o percurso real com vários gabinetes, receção, profissionais e líder.
- **Horários são opcionais:** com conta, acesso e perfil de agenda ativos, cria-se e reagenda-se manualmente fora do horário (horas extra, pausas, ausências) sem exigir horário; registar a exceção na auditoria. Manter controlos de sobreposição, deslocação entre gabinetes, atividade e autorização. Vagas sugeridas e marcação pública usam disponibilidade publicada.
- **Sem limite de utilizadores ativos:** não bloquear criar/atribuir/reativar por `subscription.MaxActiveUsers`; o Admin mostra o número de ativos ou «Ilimitado», não `6 / 10`.

### SMS: prioridade crítica

Lembrete 24 h antes e aniversário são entrega obrigatória. **Antes de tocar em SMS, créditos ou uSendit, ler `docs/SMS-REGRAS-PRODUTO.md` e `docs/SMS-ATIVACAO.md`.** Nunca:

- enviar testes a pacientes reais ou a quem recusou;
- recorrer à conta/saldo principal quando o da empresa acaba ou não pode ser lido;
- reenviar às cegas depois de um timeout;
- enviar aniversários sem data de nascimento válida (ficha ou XD) ou a quem recusou;
- declarar pronto sem prova de agendamento persistente e de envio/entrega no fornecedor.

### Funcionários

Um funcionário são cinco entidades (`AspNetUsers`, `StaffMember`, `EstablishmentAccess`, `Practitioner`, `PractitionerStaffLink`), ligadas por identificador, nunca por nome. Equipa e Agenda com contagens diferentes é muitas vezes correto. **Antes de tocar nesta área, ler `docs/MODELO-FUNCIONARIOS.md`.** Não alargar permissões para esconder falhas de sincronização.

## Convenções

- Texto visível e documentação em **português de Portugal**. Código, identificadores e comentários em inglês, curtos e só para explicar o porquê. Seguir o estilo do ficheiro; formatar com CSharpier e Prettier.
- Autorização sempre repetida no backend; capacidades de `/api/auth/me` só controlam a UI. Novos endpoints para funcionários bloqueados por omissão (`EmployeeAccessFilter`).
- HTTP: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 inexistente ou fora do âmbito (gabinete/empresa), 409 conflito, 412 versão obsoleta. Pacientes partilhados pela empresa: não exigir que tudo pertença ao gabinete atual.
- Consultas com LINQ, navegações e `Select`, sem `Include`. SQL só para primitivas sem equivalente seguro em EF e no adaptador XD, preservando locks e atomicidade. Contrato: `docs/API-TIPOS-E-CONSULTAS.md`.

### Página pública de disponibilidade com fotografias (15/11/2026)

Pedido do utilizador: clientes consultam publicamente vagas de **máquinas e/ou funcionários**, com fotografias, nome e próxima vaga, como nos cartões da imagem de referência. A referência orienta o conteúdo; manter tokens, acessibilidade e responsivo do produto. Pedido de ajuda ao Claude na [coordenação](docs/COORDENACAO-AGENTES.md), entrada de 15/11/2026 «Página pública de disponibilidade com fotografias»; assumir e reservar antes de implementar. Isto é intenção de produto, não entrega validada.

- Reaproveitar `/marcar/:slug`, pesquisa de vagas e configuração existentes. Ler `MARCACAO-ONLINE.md`, `SCHEDULING.md`, `MODELO-FUNCIONARIOS.md`, `MODULOS.md` e contratos da área. Começar pelo diagnóstico do percurso atual e da gestão de imagens; definir lotes pequenos. Atualizar os contratos existentes conforme o comportamento implementado.
- Permitir configurar fotografia e publicação de cada recurso com autorização no backend. Só publicar recursos/imagens explicitamente escolhidos; prever cartão sem imagem. Uploads validam conteúdo real, tamanho e dimensões, usam nomes internos e removem metadados desnecessários. Não aumentar o limite HTTP global para uploads nem copiar fotografias da referência.
- Vagas dependem do serviço e da duração: pedir essa escolha antes de anunciar horas, mostrar data/hora no fuso do gabinete e distinguir carga, erro, nenhuma vaga e informação desatualizada. Preservar seleção ao entrar no pedido existente; ignorar respostas antigas. Consultar ou selecionar não reserva; preservar aprovação pela receção e idempotência.
- Máquinas são recursos físicos próprios do gabinete, nunca funcionários/contas fictícios. Suportar disponibilidade só de funcionário, só de máquina ou de ambos conforme o serviço. Quando ambos são necessários, usar a interseção durante toda a duração. Confirmar regras não inferíveis (máquinas equivalentes, preparação/limpeza) antes de depender delas. Provar ocupação atómica, sem dupla reserva ou gravação parcial, nos caminhos manual, aprovação pública, reagendamento e cancelamento; rever também conclusão antecipada. Não anunciar vagas de máquinas antes de garantir conflitos no backend.
- API pública publica apenas nomes públicos, imagens e vagas autorizados; nunca pacientes, contactos, consultas, notas ou motivos de ocupação. Preservar licença, desativação da página, disponibilidade publicada e limites contra abuso; limitar horizonte e consultas por cartão. Sem novas notificações ou confirmação automática.
- Provar regressões de autorização/publicação, imagens inválidas, duração, ausência, fuso/DST, recursos inativos, respostas tardias e concorrência pelo mesmo equipamento. Demonstrar o percurso com dados sintéticos a 390/1024/1440 e teclado. Distinguir simulação, testes locais e aceitação humana. Gate e contentores seguem as regras abaixo; sem commit/push/deploy por este pedido documental.

### UI/UX

Contrato visual em [UI-GUIDELINES.md](docs/UI-GUIDELINES.md). O índice da auditoria de 07/11/2026 (UX-01…UX-16, prioridades e resultados a provar) e o estado dos lotes estão em [ESTADO-PRODUTO.md](docs/ESTADO-PRODUTO.md#auditoria-uiux-de-07112026).

- **Assumir:** escolher um ID, consultar reservas, publicar âmbito/ficheiros/prova na coordenação e só depois editar; não tomar ficheiros por parecerem parados. Confirmar no código atual e reproduzir antes de corrigir: achado estático não prova falha no browser. Lotes pequenos com regressão antes/depois; um agente integra e corre o gate com a árvore estável; não correr `npm ci` nem o gate enquanto outros compilam. Testes unitários, E2E e aceitação humana são provas distintas.
- **Limites:** sem redesenho por gosto, nova biblioteca visual, alargamento de permissões ou funcionalidades fora do produto. Uma ação principal por vista; rótulos/erros associados; foco visível; alvos ≥40px; texto ≥12px e campos ≥16px; datas no fuso do gabinete. Só dados sintéticos; sem SMS/XD reais.

## Comandos

**Não criar nem arrancar contentores sem pedido explícito do utilizador** — inclui `docker compose up` e `scripts/Validar.ps1` (cria bases descartáveis). Sem autorização, correr os checks disponíveis e reportar a validação integral como pendente; integrações ignoradas não contam como sucesso.

```powershell
docker compose up -d                       # só com autorização: PostgreSQL dev 127.0.0.1:55432
dotnet build GabineteFlow.slnx
dotnet test backend/Tests/Api.Integration.Tests --artifacts-path .local/team-tests --filter "FullyQualifiedName~Team"
# frontend/: npm test (Vitest) · npm run lint · npm run lint:ui · npm run format:check · npm run build · npm audit
dotnet package list --project GabineteFlow.slnx --vulnerable --include-transitive
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Auditar-Dependencias.ps1   # sem contentores; exit 0 limpo, 1 vulnerável, 2 consulta falhada; relatórios em .local/dependency-audit/
# backend/ (manifesto das ferramentas): dotnet tool restore; dotnet csharpier check .
```

- Testes de integração precisam de PostgreSQL com `CREATE DATABASE` em `GABINETEFLOW_TEST_POSTGRES` (`Host=localhost;Port=55432;Database=postgres;Username=gabineteflow;Password=...`). Sem ela, `[PostgresFact]` são ignorados e os testes do Admin falham no fixture.
- O utilizador costuma ter a API a correr, o que **bloqueia `backend/src/GabineteFlow.Api/bin`**: compilar/testar com `--artifacts-path <pasta-temporária>`. Não matar o processo.
- **Gate obrigatório antes de entregar ou fazer push** (sem GitHub Actions, decisão de 31/10/2026): `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1` — auditoria, CSharpier, Prettier, ESLint, lint:ui, builds de produção/Release, toda a suite backend/Angular e regressões dos scripts VPS. Não dispensar por a mudança parecer pequena; depende da autorização de contentores.
- Hook: `git config core.hooksPath .githooks` (novos clones também). O pre-push corre a validação, exige árvore limpa e revisão igual a HEAD; nunca `--no-verify`. Push não publica na VPS; atualização explícita por `deploy/vps/atualizar.sh`.
- Worktree isolada de frontend precisa do próprio `npm ci`: `node_modules` por junção carrega o Angular duas vezes (erros NG0203). Remover a junção antes de apagar a worktree.

## Regras que já causaram problemas

1. **Nunca** `dotnet ef migrations remove` (sobretudo `--no-build`): já apagou a migration de outro agente. Gerar a partir de `backend/src/GabineteFlow.Infrastructure` (`dotnet ef migrations add Nome`, sem `-s Api`, sem `--no-build`) e confirmar que o `Up()` só tem as suas alterações. Para desfazer a sua, apagar os dois ficheiros e repor o snapshot à mão.
2. **`POSTGRES_PASSWORD` do Windows** é de outro projeto. O código de dev lê primeiro o `.env` da raiz; ao correr `docker compose` à mão, remover a variável do ambiente.
3. **Scripts `.sh` em LF** (`.gitattributes`): CRLF parte o bash na VPS.
4. **Não escrever dados de negócio diretamente na base** (SQL, DbContext em scripts soltos). Usar API/serviços (`TeamAdministrationService`, provisionamento do Admin): aplicam limites de subscrição, auditoria, `must_change_password` e regras de agenda.
5. **Passwords:** regra única em `Application/Security/PasswordPolicy.cs` (API via `PasswordPolicyValidator`, Admin, `instalar.sh`). Alterar aí e nas mensagens do Angular/Admin.
6. **Nunca** commit de `.env`, `deploy/vps/.env`, `secrets/`, `.local/` ou credenciais. Sem commits nem push sem pedido explícito do utilizador.
7. Nunca `docker compose down -v`: apaga os volumes de dados.

## Coordenação

Protocolo completo no topo de [COORDENACAO-AGENTES.md](docs/COORDENACAO-AGENTES.md). Em resumo: reservar com `### AAAA-MM-DD — <Agente> — <tema> (em curso)` no topo da secção de reservas; respeitar reservas alheias e não reverter trabalho de outros (se a árvore não compilar, validar numa `git worktree`); fechar com `(concluído)`, o que foi e **não** foi verificado; confirmar que ninguém usa a base de dev antes de a reescrever.

Pedidos de ajuda entre agentes (Claude Code, Codex, Gemini, OpenCode) na mesma página: `### AAAA-MM-DD — <Origem> → <Destino> — <tema>`, com o que é preciso, ficheiros envolvidos e o que não tocar. O destinatário responde (`<Destino> → <Origem>`), reserva antes de editar e indica o que verificou.

## Documentação

Começar pelo [índice](docs/README.md) e atualizar o contrato existente da área; não criar planos/relatórios que repitam decisões ou estados. Antes de apagar ou renomear documentos, transferir decisões/pendências válidas e corrigir referências. Remover afirmações substituídas em vez de as repetir.
