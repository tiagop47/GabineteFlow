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

Na raiz do repositório, executar uma suite unitária sem servidor de base de dados:

```powershell
dotnet test backend/Tests/Application.Tests --artifacts-path .local/application-tests
dotnet test backend/Tests/Infrastructure.Tests --artifacts-path .local/infrastructure-tests
```

A escrita de contactos no XD é testada num MariaDB descartável (`GABINETEFLOW_TEST_XD_MARIADB`, com o `root` desse servidor, nunca o XD real), com a conta limitada que o produto exige. `Validar.ps1` cria-o; sem a variável, esses testes são ignorados.

Para executar separadamente as integrações, configurar `GABINETEFLOW_TEST_POSTGRES` para um PostgreSQL de testes com permissão `CREATE DATABASE`:

```powershell
dotnet test backend/Tests/Api.Integration.Tests --artifacts-path .local/api-integration-tests
dotnet test backend/Tests/Infrastructure.Integration.Tests --artifacts-path .local/infrastructure-integration-tests
```

A configuração comum também reconhece o PostgreSQL local a partir do `.env` da raiz; não usa connection strings de produção. Cada fixture cria e elimina apenas a sua base temporária. Sem configuração disponível, os casos `[PostgresFact]`/`[PostgresTheory]` ficam ignorados. O ensaio de volume tem ativação adicional própria.

O gate fornece PostgreSQL e MariaDB descartáveis, compila para artefactos separados e inclui todos os projetos. Aplica-se a regra de autorização de contentores do [AGENTS.md](../AGENTS.md#comandos).

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1
```

`npm run test:api:check`, na raiz, valida a coleção Postman, asserções e cobertura de operações. Ver [pendência de cobertura](ESTADO-PRODUTO.md#outras-pendências).

## Frontend: unitários, regressão visual e E2E

Na pasta `frontend/` (ou com `npm --prefix frontend`):

- **Unitários (Vitest):** `npm test` (ou filtrado com `npx ng test --watch=false --include <ficheiro>`).
- **Regressão visual determinística (Playwright + Edge headless, sem contentores):** `npm run e2e:visual`. Corre sobre API simulada (`frontend/e2e/visual/mock-api.ts`), relógio/fuso fixos e viewports `390`, `1024` e `1440` (carregado, vazio, erro e carga), validando capturas, `axe-core`, ausência de scroll horizontal e alvos de toque. Para atualizar baselines após alterações visuais revistas e intencionais: `npm run e2e:visual:update`.
- **E2E funcionais em stack descartável (cria contentor PostgreSQL 18 descartável; requer autorização):**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/E2E-Local.ps1
```

O E2E usa uma base própria PostgreSQL 18, aplica migrations, provisiona no Admin, executa `frontend/e2e/*.spec.ts` e remove o contentor no fim. A compilação corre `npm run publish:api`, que apaga e substitui `backend/src/GabineteFlow.Api/wwwroot` antes da compilação .NET. `-SkipBuild` reutiliza os artefactos quando todos existem.

Estado de aceitação em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
