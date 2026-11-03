# AGENTS.md — GabineteFlow

Instruções para agentes de código (Codex/ChatGPT, Claude Code, Antigravity) que trabalham neste repositório. Vários agentes editam **a mesma árvore em simultâneo**: leia a secção «Coordenação» antes de tocar em qualquer ficheiro.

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

```powershell
# PostgreSQL de dev (contentor dev_gabineteflow, 127.0.0.1:55432)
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

# Formatação C#
dotnet tool restore; dotnet csharpier check .
```

- Os testes de integração precisam de PostgreSQL com permissão `CREATE DATABASE`: defina `GABINETEFLOW_TEST_POSTGRES` (`Host=localhost;Port=55432;Database=postgres;Username=gabineteflow;Password=...`). Sem ela, os `[PostgresFact]` são ignorados e os testes do Admin falham no fixture.
- O utilizador costuma ter a API a correr, o que **bloqueia `backend/src/GabineteFlow.Api/bin`**. Compile/teste para outra pasta: `dotnet test <projeto> --artifacts-path <pasta-temporária>`. Não mate o processo dele.
- **Sem GitHub Actions por decisão do utilizador (31/10/2026).** Antes de entregar alterações ou fazer push, executar `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1`: CSharpier, Prettier, ESLint, lint:ui, builds de produção/Release, toda a suite backend/Angular e regressões dos scripts VPS. Não dispensar a suite por a mudança parecer pequena. O script usa PostgreSQL descartável próprio; não ignorar integrações por falta de BD.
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
- Erros HTTP: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 fora do âmbito (também para recursos de outra empresa), 409 conflito, 412 versão obsoleta.
- Novos endpoints para funcionários ficam bloqueados por omissão (`EmployeeAccessFilter`).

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
- Queries usam LINQ, navegações e projeção com `Select`, sem `Include`. SQL apenas para primitivas sem equivalente seguro em EF e no adaptador XD; preservar locks e atomicidade. Contrato em `docs/API-TIPOS-E-CONSULTAS.md`.
- Não criar/arrancar contentores sem pedido do utilizador. `Validar.ps1` faz ambas as operações; quando não estiver autorizado, executar os checks disponíveis e reportar a validação integral pendente.
