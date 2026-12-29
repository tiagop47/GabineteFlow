# Projetos de testes

Cada suite tem o seu `.csproj` e é executada pela solução `GabineteFlow.slnx`:

| Projeto em `backend/Tests/`        | Responsabilidade                                                                         |
| ---------------------------------- | ---------------------------------------------------------------------------------------- |
| `Domain.Tests`                     | Entidades, invariantes e transições do domínio                                           |
| `Application.Tests`                | Serviços e regras isolados, com dependências substituídas; sem PostgreSQL                |
| `Infrastructure.Tests`             | Modelo EF e parser do adaptador XD; sem ligação à base                                   |
| `Api.Integration.Tests`            | Pipeline HTTP, contratos JSON, autenticação, permissões e percursos API com persistência |
| `Infrastructure.Integration.Tests` | PostgreSQL, migrations, contagem SQL, outbox e execução das comunicações                 |
| `Admin.Tests`                      | Serviços, persistência e HTTP do painel Admin                                            |

`Api.Integration.Tests` inclui testes da pipeline HTTP com mocks e percursos completos com PostgreSQL. XD/SMS/email são substituídos nesses percursos; não são enviados SMS reais. A leitura real do XD fica em `Infrastructure.Integration.Tests/XdConnectionTests.cs`, opcional e ativada apenas por `GABINETEFLOW_TEST_XD_CONNECTION` para uma base XD de testes só de leitura. Sem configuração fica explicitamente ignorada; quando configurada, erros de ligação fazem o teste falhar. `Infrastructure.Tests` não abre ligações ao XD.

As suites de integração incluem as fontes comuns de `backend/Tests/Shared/Integration`. Não há referências entre projetos de testes. `AuthorizationQueryTests` mede consultas e revogação em PostgreSQL. `ControllerTests`, `RequestBoundarySweepTests` e `RequestBodyLimitKestrelTests` cobrem tipos JSON, limites de corpo e parsing, incluindo transferência chunked em Kestrel. Validação de campo pertence aos testes de cada área. Estes testes não medem carga nem incluem Caddy.

## Execução

Na raiz, escolher o comando da tarefa. O SDK vem de [global.json](../backend/global.json) e o CSharpier do manifesto em `backend/`.

```bash
(cd backend && dotnet tool restore && dotnet tool run csharpier check .)
dotnet build GabineteFlow.slnx -m:2 -v q
dotnet test backend/Tests/Domain.Tests --no-build --verbosity minimal
dotnet test backend/Tests/Application.Tests --filter FullyQualifiedName~EquipmentBoard --artifacts-path .local/application-tests
dotnet test backend/Tests/Infrastructure.Tests --artifacts-path .local/infrastructure-tests
```

Usar `--no-build` só após compilar a mesma configuração. Em paralelo, separar worktrees e pastas de artefactos.

A escrita de contactos no XD é testada num MariaDB descartável (`GABINETEFLOW_TEST_XD_MARIADB`, com o `root` desse servidor, nunca o XD real), com a conta limitada que o produto exige. O CI (`.github/workflows/ci.yml`) cria-o automaticamente; sem a variável, esses testes são ignorados.

Para o PostgreSQL local, `docker compose up -d` na raiz expõe `127.0.0.1:55432`. Para executar separadamente as integrações, configurar `GABINETEFLOW_TEST_POSTGRES` para um PostgreSQL de testes com permissão `CREATE DATABASE`:

```powershell
dotnet test backend/Tests/Admin.Tests --artifacts-path .local/admin-tests
dotnet test backend/Tests/Api.Integration.Tests --artifacts-path .local/api-integration-tests
dotnet test backend/Tests/Infrastructure.Integration.Tests --artifacts-path .local/infrastructure-integration-tests
```

A configuração comum também reconhece o PostgreSQL local a partir do `.env` da raiz; não usa connection strings de produção. Cada fixture cria e elimina apenas a sua base temporária. Sem configuração disponível, os casos `[PostgresFact]`/`[PostgresTheory]` ficam ignorados. O ensaio de volume tem ativação adicional própria.

As bases temporárias usam o prefixo `gabineteflow_test_` (uma por fixture) e `gabineteflow_test_template_` (o template migrado, um por processo de testes). Se o processo terminar abruptamente — falha, `dotnet test` abortado ou crash — podem ficar bases órfãs na base de testes. Para as listar e remover, executando apenas sobre bases com esse prefixo:

```sql
SELECT 'DROP DATABASE "' || datname || '" WITH (FORCE);'
FROM pg_database
WHERE datname LIKE 'gabineteflow\_test\_%';
```

O `WITH (FORCE)` termina ligações restantes. Confirmar sempre a lista antes de executar os `DROP` gerados; nunca remover bases fora do prefixo.

A validação integral corre automaticamente no GitHub Actions (`.github/workflows/ci.yml`) em cada push ou PR para `main` ou `dev`, incluindo auditoria de dependências (`scripts/Auditar-Dependencias.ps1`), CSharpier, build Release, todas as suites `.NET` contra PostgreSQL 18 e MariaDB 10.11 em RAM (`tmpfs`), Prettier, ESLint (`--max-warnings 0`), `lint:ui`, `lint:contrast`, build Angular, Vitest e os 5 testes VPS (`instalar`, `atualizar`, `publicar`, `backup-agent`, `gf-clientes`).

## Frontend: unitários, regressão visual e E2E

Usar Node 24. A partir da raiz, prefixar scripts com `npm --prefix frontend run`. Na pasta `frontend/` executar os comandos abaixo conforme a tarefa.

```bash
npx ng test --watch=false --include 'src/app/features/agenda/online-requests.spec.ts'
npm run format:check && npm run lint && npm run lint:ui && npm run lint:contrast
```

O [Playwright](../frontend/playwright.visual.config.ts) separa imagens por plataforma. Em Linux, `GF_VISUAL_WORKERS=2 npm run e2e:visual -- --ignore-snapshots` verifica os cenários funcionais sem comparar imagens. Preservar as referências de Windows.

- **Unitários (Vitest e Admin JS):** `npm test` corre Vitest e os testes JavaScript do Admin (`admin-js.test.mjs`); para filtrar um ficheiro Vitest, usar `npx ng test --watch=false --include <ficheiro>`.
- **Isolamento dos testes Angular:** os ficheiros de teste podem partilhar o ambiente do browser no mesmo processo. `frontend/src/test-cleanup.ts` (em `setupFiles`) repõe simulações e limpa `localStorage`/`sessionStorage` depois de cada teste. Também simula `showModal`/`close`, que o jsdom não implementa. Não simular métodos de ciclo de vida de componentes (por exemplo `Dialog.prototype.ngAfterViewInit`): o efeito pode sobreviver à reposição. Uma falha que depende da ordem indica estado partilhado: reproduzir com os dois ficheiros em sequência em vez de repetir até passar.
- **Regressão visual determinística (Playwright + Edge headless, sem contentores):** `npm run e2e:visual`. Corre sobre API simulada (`frontend/e2e/visual/mock-api.ts`), relógio/fuso fixos e viewports `390`, `1024` e `1440` (carregado, vazio, erro e carga), validando capturas, `axe-core`, ausência de scroll horizontal e alvos de toque. Para atualizar baselines após alterações visuais revistas e intencionais: `npm run e2e:visual:update`.
- **E2E funcionais em stack descartável (cria contentor PostgreSQL 18 descartável; requer autorização):**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/E2E-Local.ps1
```

O E2E usa uma base própria PostgreSQL 18, aplica migrations, provisiona no Admin, executa `frontend/e2e/*.spec.ts` e remove o contentor no fim. A compilação corre `npm run publish:api`, que apaga e substitui `backend/src/Hosts/GabineteFlow.Api/wwwroot` antes da compilação .NET. `-SkipBuild` reutiliza os artefactos quando todos existem.

Estado de aceitação em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
