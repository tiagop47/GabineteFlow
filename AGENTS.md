# AGENTS.md — GabineteFlow

Regras partilhadas por Codex, Claude Code, Gemini/Antigravity e OpenCode. Árvore partilhada. `CLAUDE.md` remete para aqui. Sem duplicar regras ou criar outros `AGENTS.md`. Precedência para a plataforma e o utilizador. Melhorias técnicas não revogam decisões de produto.

[Índice dos contratos](docs/README.md) · [Pendências e aceitação](docs/ESTADO-PRODUTO.md) · [Reservas e passagens](docs/COORDENACAO-AGENTES.md). Fechar só com implementação e prova.

## Antes de editar

1. Ver `git status` e o diff dos ficheiros a tocar. Preservar alterações alheias.
2. Ler o protocolo e só as reservas relevantes: `rg -n "^### .*(em curso|por assumir)" docs/COORDENACAO-AGENTES.md`. Reservar antes de editar; antes de reescrever dados de dev, confirmar que ninguém os usa.
3. Ler contrato e pendências da área, incluindo leituras obrigatórias abaixo. Corrigir a causa com a menor alteração coerente. Fechar com provas e limites.

## Leitura económica

- Procurar com `rg` (glob/tipo), listar títulos de documentos grandes com `rg -n "^#" <ficheiro>` e ler só o intervalo necessário. Não abrir ficheiros de milhares de linhas, `package-lock.json`, migrations antigas, `*.Designer.cs`, `*ModelSnapshot.cs` nem saídas compiladas (`bin/`, `obj/`, `dist/`, `wwwroot/`, `node_modules/`, `.angular/`). O Claude Code tem estas leituras e os `.env` bloqueados em `.claude/settings.json`.
- Usar testes filtrados (`--filter`, `npx ng test --watch=false --include <ficheiro>` em `frontend/`). Suite completa no gate. Saídas longas em `.local/<tarefa>.log`; ler resumo/falhas com `Select-String` ou `rg -n "error|failed|Falh"`. Coordenação curta; histórico no Git.

## Qualidade e segurança

- **Autorização:** confirmar no backend utilizador, papel, atividade, gabinete, empresa e módulos. Cobrir negações, IDs de outro gabinete e revogação. Falha de resolução impede a operação. Não alargar permissões para contornar falhas.
- **Privacidade:** seguir dados em mensagens, texto livre, exportações, erros, caches e backups. Anonimizar também as cópias, conservando apenas identificadores/estados de auditoria e reconciliação e exceções do contrato.
- **Logs e segredos:** eventos estruturados com IDs técnicos/códigos de erro. Excluir corpos HTTP, contactos, NIF, dados clínicos, credenciais e exceções de fornecedores sem tratamento. Regex é defesa adicional. Testar texto livre e exceções encadeadas com dados fictícios. Segredos fora de fixtures, relatórios, screenshots e Git.
- **Backups:** proteger cópias manuais e temporárias, incluindo chaves/certificados do restauro. Compressão não é cifra. Verificar permissões, cifra, retenção, falhas e restauro isolado. Chave privada de recuperação fora da VPS e do arquivo. Conservar a última cópia recuperável até verificar a nova.
- **Endpoints públicos:** normalizar contactos antes de verificar limites/chaves. Limites no backend e idempotência. Pedidos inválidos, repetidos ou concorrentes não podem gravar parcialmente, duplicar ou causar indisponibilidade.
- **Concorrência e integrações:** preservar transações, locks, versões e atomicidade de reservas/créditos. Cobrir repetição, timeout, reinício e falhas parciais. Resultado desconhecido de envio não autoriza repetição.
- **Dependências:** auditar diretas/transitivas. Registar data, comando, âmbito, resultados e falhas de consulta no estado do produto. Atualizações exigem compatibilidade e regressões. Resultado limpo só cobre as fontes consultadas.
- **Provas:** segurança/integridade exige regressão observável que falhe antes, com dados fictícios. Distinguir análise estática, execução local, fornecedor simulado e aceitação real.

## O produto

Dados de saúde sujeitos ao RGPD. ASP.NET Core 10 (SDK em `backend/global.json`), EF Core 10, PostgreSQL 18, Angular 21 e Caddy/Docker.

[Arquitetura](docs/ARQUITETURA.md). API/Angular: `https://localhost:7240`. Admin: `https://localhost:7241`. VPS em `deploy/vps/`, stack equivalente em `deploy/local/`.

- **XD:** só leitura, exceto telemóvel e email de clientes já ligados (decisão de 01/11/2026; condições em `docs/XD-VALIDACAO.md`). Nunca criar/apagar clientes nem tocar em dados fiscais do XD. O XD fatura; a app funciona sem XD.
- **Faturação certificada (04/12/2026):** módulo `Invoicing` pede a emissão ao software certificado do cliente (Moloni primeiro) pela API; só este módulo trata dados fiscais (NIF, linhas, IVA). Nunca duplicar documentos nem reenviar após resultado desconhecido. Ler [Faturação](docs/FATURACAO-MOLONI.md) antes de tocar em vendas, recebimentos ou talões.
- **Multi-instância numa VPS partilhada (20/11/2026):** uma instalação por cliente (uma empresa, vários gabinetes, `InstallationCompany` ativo; sem RLS, filtros globais nem seleção entre empresas). **Sem RLS nem filtros globais: as consultas filtram sempre explicitamente por gabinete (`ClinicId`) ou empresa; base com várias empresas é recusada (`InstallationCompany`), sem escolher, fundir ou apagar automaticamente.** Vários clientes na mesma VPS: PostgreSQL único com uma base e um papel por cliente, Caddy por hostname, uma pilha `app`+`migrate` por cliente a partir de um modelo. Contrato: [plataforma multi-instância](docs/PLATAFORMA-MULTI-INSTANCIA.md); regras de cada instalação: [instalação única](docs/INSTALACAO-EMPRESA-UNICA.md).
- **Admin:** nunca publicado na Internet; corre em loopback na VPS e abre-se por túnel SSH. Não pôr credenciais SMS de produção no painel local de `scripts/Painel-Admin-VPS.ps1`.
- **Modelo operacional:** configurar empresa e líder uma vez no Admin. O líder gere gabinetes e funcionários (`/api/team/members`). API sem provisionamento ao arrancar e sem `--initialize`/`--bootstrap`. Selecionar gabinete se houver vários acessos. Preservar IDs, dados e chaves. Provar o percurso real com vários gabinetes, receção, profissionais e líder.
- **Horários são opcionais:** conta, acesso e perfil ativos permitem criar/reagendar manualmente fora do horário, em pausas ou ausências, com auditoria. Manter autorização, sobreposições e deslocação. Sugestões e marcação pública usam horários publicados.
- **Sem limite de utilizadores ativos:** não bloquear criar/atribuir/reativar por `subscription.MaxActiveUsers`; o Admin mostra o número de ativos ou «Ilimitado», não `6 / 10`.

### SMS: prioridade crítica

Lembrete 24 h antes e aniversário são entrega obrigatória. **Antes de tocar em SMS, créditos ou uSendit, ler `docs/SMS-REGRAS-PRODUTO.md` e `docs/SMS-ATIVACAO.md`.** Nunca:

- enviar testes a pacientes reais ou a quem recusou;
- recorrer à conta/saldo principal quando o da empresa acaba ou não pode ser lido;
- reenviar às cegas depois de um timeout;
- enviar aniversários sem data de nascimento válida (ficha ou XD) ou a quem recusou;
- declarar pronto sem prova de agendamento persistente e de envio/entrega no fornecedor.

### Funcionários

**Ler `docs/MODELO-FUNCIONARIOS.md` antes de alterar.** Ligar `AspNetUsers`, `StaffMember`, `EstablishmentAccess`, `Practitioner` e `PractitionerStaffLink` por ID, nunca por nome. Equipa e Agenda podem ter contagens diferentes. Não alargar permissões para ocultar falhas de sincronização.

## Convenções

- UI e documentação em **PT-PT**. Código, identificadores e comentários em inglês. Comentários curtos sobre o motivo. Seguir o estilo e usar CSharpier/Prettier.
- Autorização sempre repetida no backend; capacidades de `/api/auth/me` só controlam a UI. Novos endpoints para funcionários bloqueados por omissão (`EmployeeAccessFilter`).
- HTTP: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 inexistente ou fora do âmbito (gabinete/empresa), 409 conflito, 412 versão obsoleta. Pacientes partilhados pela empresa: não exigir que tudo pertença ao gabinete atual.
- Testes verificam o caso de uso pelo resultado observável (resposta, estado gravado, pedido HTTP, DOM), nomeados pelo cenário. Sem `VerifyNoOtherCalls`, contagens de chamadas internas nem acesso a membros privados; `Times.Never` só na fronteira de escrita/envio em negações. Ao tocar num ficheiro com mais de ~800 linhas, extrair a responsabilidade alterada.
- Código legível sem IA: métodos com complexidade ≤ 15 e ≲ 60 linhas, lidos de cima para baixo, com nomes do domínio (não `Handle`/`Process`/`Helper`) e sem flags booleanas que mudam o comportamento. Comentários só para o porquê (locks, regras, exceções). Sem interfaces, genéricos ou helpers para um único uso. No frontend, o ESLint `complexity` tem um teto de avisos em `package.json` (`--max-warnings`) que só desce.
- Consultas com LINQ, navegações e `Select`, sem `Include`. SQL só para primitivas sem equivalente seguro em EF e no adaptador XD, preservando locks e atomicidade. Contrato: `docs/API-TIPOS-E-CONSULTAS.md`.

### Páginas públicas

Reutilizar `/marcar/:slug`, pesquisa e configuração. Antes de alterar vagas/imagens, ler [Marcação online](docs/MARCACAO-ONLINE.md), [Scheduling](docs/SCHEDULING.md), [Funcionários](docs/MODELO-FUNCIONARIOS.md) e [Módulos](docs/MODULOS.md). Fotografias só em armazenamento interno; não aumentar o limite HTTP global; máquinas nunca são funcionários fictícios (ver MARCACAO-ONLINE e SCHEDULING).

### UI/UX

Seguir [UI-GUIDELINES.md](docs/UI-GUIDELINES.md) e [pendências UX](docs/ESTADO-PRODUTO.md#auditoria-uiux-de-07112026). Escolher ID, reproduzir no browser, trabalhar em lotes pequenos e provar antes/depois. Um agente integra e corre o gate com árvore estável. Sem `npm ci` ou gate enquanto outros compilam.

Sem redesenho por gosto, nova biblioteca, ampliação de permissões ou funcionalidades fora do produto. Usar dados sintéticos, sem SMS/XD reais.

## Comandos

**Contentores só com pedido explícito**, incluindo `docker compose up` e `scripts/Validar.ps1` (bases descartáveis). Sem autorização, executar checks disponíveis e indicar gate pendente. Integrações ignoradas não contam como sucesso.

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
- A API em execução bloqueia `backend/src/GabineteFlow.Api/bin`. Usar `--artifacts-path <pasta-temporária>` no build e testes. Não matar a API.
- **Gate antes de entregar ou fazer push** (sem GitHub Actions): `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -Auto` (usado pelo `pre-push` com `-RequireClean`). Escolhe `-Rapido` (sem contentores) só para o conjunto ligeiro (templates/CSS e componentes de `features/` sem `core`/SMS/caixa/agenda, visuais, `docs/**`, `*.md`); o resto escala para o gate integral, que exige autorização de contentores. Regras e fases em [Testes](docs/TESTES.md#execução).
- Hook: `git config core.hooksPath .githooks` (novos clones também). O pre-push corre a validação, exige árvore limpa e revisão igual a HEAD; nunca `--no-verify`. Push não publica na VPS; atualização explícita por `deploy/vps/atualizar.sh`.
- Cada worktree de frontend precisa de `npm ci` próprio. Junções de `node_modules` duplicam Angular (NG0203). Remover a junção antes de apagar a worktree.

## Regras que já causaram problemas

1. **Nunca** `dotnet ef migrations remove` (sobretudo `--no-build`): já apagou a migration de outro agente. Gerar a partir de `backend/src/GabineteFlow.Infrastructure` (`dotnet ef migrations add Nome`, sem `-s Api`, sem `--no-build`) e confirmar que o `Up()` só tem as suas alterações. Para desfazer a sua, apagar os dois ficheiros e repor o snapshot à mão.
2. **`POSTGRES_PASSWORD` do Windows** é de outro projeto. O código de dev lê primeiro o `.env` da raiz; ao correr `docker compose` à mão, remover a variável do ambiente.
3. **Scripts `.sh` em LF** (`.gitattributes`): CRLF parte o bash na VPS.
4. **Não escrever dados de negócio diretamente na base** (SQL, DbContext em scripts soltos). Usar API/serviços (`TeamAdministrationService`, provisionamento do Admin): aplicam estado/módulos da subscrição, auditoria, `must_change_password` e regras de agenda.
5. **Passwords:** regra única em `Application/Security/PasswordPolicy.cs` (API via `PasswordPolicyValidator`, Admin, `instalar.sh`). Alterar aí e nas mensagens do Angular/Admin.
6. **Nunca** commit de `.env`, `deploy/vps/.env`, `secrets/`, `.local/` ou credenciais. Sem commits nem push sem pedido explícito do utilizador.
7. Nunca `docker compose down -v`: apaga os volumes de dados.

## Documentação

Atualizar o contrato existente pelo [índice](docs/README.md). Remover afirmações substituídas. Antes de apagar/renomear, transferir decisões e pendências válidas e corrigir todas as referências. Histórico no Git.
