# AGENTS.md — GabineteFlow

Instruções para agentes de código (Codex/ChatGPT, Claude Code, Antigravity) que trabalham neste repositório. Vários agentes editam **a mesma árvore em simultâneo**: leia a secção «Coordenação» antes de tocar em qualquer ficheiro.

## O produto

Plataforma operacional para gabinetes/clínicas (agenda, pacientes, equipa, caixa, comunicações SMS/email, marcação online). Integração XD **só de leitura**: o XD continua responsável pela faturação. Dados de saúde de pacientes — RGPD aplica-se; nunca registe telefones, emails, NIF ou passwords em logs.

Stack: ASP.NET Core 10 (SDK em `backend/global.json`), EF Core 10, PostgreSQL 18, Angular 21, Caddy/Docker na VPS.

```text
backend/src/
  GabineteFlow.Domain/          entidades e invariantes (sem dependências)
  GabineteFlow.Application/     serviços, DTOs, PasswordPolicy
  GabineteFlow.Infrastructure/  EF Core, repositórios, migrations, Identity
  GabineteFlow.Api/             API da clínica + Angular compilado em wwwroot (https://localhost:7240)
  GabineteFlow.Admin.*/         painel da plataforma: empresas, subscrições, backups (https://localhost:7241)
  GabineteFlow.Communications/  SMS (uSendit) e email (Mailgun), outbox
backend/Tests/                  Domain.Tests, Application.Tests (Unitarios/ e Integracao/), Admin.Tests
frontend/                       Angular
deploy/vps/                     instalação e atualização na VPS (instalar.sh, atualizar.sh, publicar.sh)
deploy/local/                   stack local igual à VPS (scripts/Local-Prod.ps1)
docs/                           documentação funcional e de contratos (português)
```

## Dois modos de execução — importante

- **Multiempresa** (`Tenancy__Enabled=true`): é o modo do `dotnet run` em dev (`Properties/launchSettings.json`). Empresas, gabinetes e o **líder** são criados no painel Admin; o líder cria os funcionários na app (`/api/team/members`). A API **não** cria utilizadores ao arrancar.
- **Gabinete único** (`Tenancy__Enabled=false`): é o modo atual da VPS (`deploy/vps/compose.yaml`). `--initialize` cria o `admin`. Neste modo **não existe gestão de equipa** (`Team.Manage` só é dado a um líder em multiempresa).

Teste sempre no modo em que a funcionalidade vai ser usada.

## Comandos

```powershell
# PostgreSQL de dev (contentor dev_gabineteflow, 127.0.0.1:55432)
docker compose up -d

# Backend
dotnet build GabineteFlow.slnx
dotnet test backend/Tests/Application.Tests --filter "FullyQualifiedName~Team"

# Frontend (pasta frontend/)
npm test            # Vitest
npm run lint        # ESLint
npm run lint:ui     # tokens/guidelines de UI (strict)
npm run format:check
npm run build

# Formatação C# (exigida pela CI)
dotnet tool restore; dotnet csharpier check .
```

- Os testes de integração precisam de PostgreSQL com permissão `CREATE DATABASE`: defina `GABINETEFLOW_TEST_POSTGRES` (`Host=localhost;Port=55432;Database=postgres;Username=gabineteflow;Password=...`). Sem ela, os `[PostgresFact]` são ignorados e os testes do Admin falham no fixture.
- O utilizador costuma ter a API a correr, o que **bloqueia `backend/src/GabineteFlow.Api/bin`**. Compile/teste para outra pasta: `dotnet test <projeto> --artifacts-path <pasta-temporária>`. Não mate o processo dele.
- A CI (`.github/workflows/tests.yml`) corre build Release, todos os testes, csharpier, prettier, ESLint, `lint:ui` e os testes dos scripts da VPS; em `main` publica na VPS.

## Regras que já causaram problemas

1. **Nunca** `dotnet ef migrations remove` (sobretudo com `--no-build`): já apagou a migration de outro agente. Gere migrations a partir de `backend/src/GabineteFlow.Infrastructure` (`dotnet ef migrations add Nome`, sem `-s Api`, sem `--no-build`) e confirme que o `Up()` só tem as suas alterações. Para desfazer a sua, apague os dois ficheiros e reponha o snapshot à mão.
2. **`POSTGRES_PASSWORD` do Windows** pertence a outro projeto e não é a do contentor. O código de dev lê primeiro o `.env` da raiz. Ao correr `docker compose` à mão, remova a variável do ambiente.
3. **Scripts `.sh` em LF** (`.gitattributes`). Um CRLF parte o bash na VPS.
4. **Não escreva dados de negócio diretamente na base** (inserts SQL, DbContext em scripts soltos). Use a API/serviços (`TeamAdministrationService`, provisionamento do Admin): aplicam limites de subscrição, auditoria, `must_change_password` e regras de agenda.
5. **Passwords:** a regra é única, `Application/Security/PasswordPolicy.cs` (API via `PasswordPolicyValidator`, painel Admin e `instalar.sh`). Alterar a regra = alterar aí e nas mensagens do Angular/Admin.
6. **Nunca** faça commit de `.env`, `deploy/vps/.env`, `secrets/`, `.local/` ou credenciais. Não faça commits nem push sem pedido explícito do utilizador.
7. Não use `docker compose down -v`: apaga os volumes de dados.

## Convenções

- Texto visível ao utilizador e documentação em **português de Portugal**. Código, identificadores e comentários em inglês, curtos e só quando explicam o porquê.
- Siga o estilo do ficheiro que edita (densidade de comentários, nomes, idioma). Formatação: csharpier (C#) e prettier (frontend).
- Autorização é sempre repetida no backend; capacidades da sessão (`/api/auth/me`) só controlam a UI.
- Erros HTTP: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 fora do âmbito (também para recursos de outra empresa), 409 conflito, 412 versão obsoleta.
- Novos endpoints para funcionários ficam bloqueados por omissão (`EmployeeAccessFilter`).

## Coordenação

`docs/COORDENACAO-AGENTES.md` é o canal entre agentes:

1. Leia-o antes de começar.
2. Reserve os ficheiros que vai tocar com uma entrada datada no topo: `### AAAA-MM-DD — <Agente> — <tema> (em curso)`.
3. Respeite ficheiros reservados por outros. Não reverta trabalho alheio; se a árvore não compila por causa do trabalho de outro agente, valide numa `git worktree` isolada.
4. No fim, marque `(concluído)` com o que foi verificado (testes, contagens) e o que **não** foi verificado.
5. Antes de apagar ou reescrever dados da base de dev, confirme que nenhum outro agente está a trabalhar nela.
