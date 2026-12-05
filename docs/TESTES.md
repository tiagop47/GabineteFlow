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

As bases temporárias usam o prefixo `gabineteflow_test_` (uma por fixture) e `gabineteflow_test_template_` (o template migrado, um por processo de testes). Se o processo terminar abruptamente — falha, `dotnet test` abortado ou crash — podem ficar bases órfãs na base de testes. Para as listar e remover, executando apenas sobre bases com esse prefixo:

```sql
SELECT 'DROP DATABASE "' || datname || '" WITH (FORCE);'
FROM pg_database
WHERE datname LIKE 'gabineteflow\_test\_%';
```

O `WITH (FORCE)` termina ligações restantes. Confirmar sempre a lista antes de executar os `DROP` gerados; nunca remover bases fora do prefixo.

A validação integral fornece PostgreSQL e MariaDB descartáveis próprios (arrancados em segundo plano **após** a auditoria de dependências), omite `npm ci` apenas quando `frontend/package.json`, `frontend/package-lock.json` e `frontend/node_modules/.package-lock.json` coincidem com o marcador em `frontend/node_modules/.validar-lock.sha256` (rejeitando junções/symlinks em `node_modules`), corre `scripts/tests/Auditar-Dependencias.Tests.ps1` e `scripts/tests/Validar.Tests.ps1` apenas quando há alterações em `scripts/`, executa fases independentes em paralelo com logs agrupados, corre `npm run test` isolado antes da fase paralela do build/test .NET (sob carga, o Vitest atinge o limite de 5 s e as asserções de navegação oscilam), inclui sempre os 5 testes VPS (`instalar`, `atualizar`, `publicar`, `backup-agent`, `gf-clientes`) e imprime tempos por passo no final. **Cria/arranca contentores:** só executar quando essa operação estiver autorizada. Se não estiver, executar os checks disponíveis e registar explicitamente o que ficou por validar; não apresentar isso como suite integral aprovada:

```powershell
# Modo automatico (usado pelo hook pre-push com -RequireClean): escolhe -Rapido ou escala para gate integral
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -Auto

# Gate integral (corre sempre todas as verificacoes, incluindo os 5 testes VPS)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1

# Pre-visualizar o plano sem executar comandos nem arrancar contentores
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -Auto -DryRun
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -DryRun
```

`npm run test:api:check`, na raiz, valida a coleção Postman, asserções e cobertura de operações. Ver [pendência de cobertura](ESTADO-PRODUTO.md#outras-pendências).

**Regra do modo automático (`-Auto`, usado por `.githooks/pre-push`):** compara os ficheiros alterados face a `@{upstream}` ou `merge-base` com `main`/`origin/main` (ou `-BaseRef <ref>`). Quando **todos** os ficheiros pertencem ao conjunto ligeiro (`frontend/src/app/features/**/*.{html,css,scss}`, componentes `.ts` em `frontend/src/app/features/` que não importem de `core/`/`api`/`auth`/`guards`/`interceptors` nem pertençam a SMS/caixa/agenda, `frontend/e2e/visual/**`, snapshots `*.png`, `docs/**` e `*.md`), `-Rapido` é suficiente para push e deploy. Qualquer outro caminho (`backend/**`, migrations, `deploy/**`, `scripts/**`, `.githooks/**`, `frontend/src/app/core/**`, `package.json`/`package-lock.json`, `appsettings*`, SMS/caixa/agenda, ou ausência de diff/base) escala automaticamente para o gate integral e imprime os ficheiros que causaram a escalada.

Cada execução concluída (sem `-DryRun`) grava o modo escolhido e a revisão `HEAD` em `.local/validar/last-<mode>.json` (`last-rapido.json` ou `last-completo.json`), permitindo que futuros controlos de publicação em `deploy/vps/atualizar.sh` exijam comprovativo de validação para a revisão a publicar.

Para trabalho iterativo do dia a dia sem contentores, `-Rapido` pode também ser invocado diretamente (sem `-RequireClean`): deteta as áreas alteradas face ao `merge-base` com `@{upstream}`/`main` (ou `-BaseRef <ref>`), valida formatação/lint, compila apenas os projetos afetados e filtra os testes unitários:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -Rapido
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -Rapido -BaseRef integ/lote1
```

As regressões offline do próprio `Validar.ps1` (com stubs PowerShell, sem rede nem contentores) correm em `scripts/tests/Validar.Tests.ps1`.

## Frontend: unitários, regressão visual e E2E

Na pasta `frontend/` (ou com `npm --prefix frontend`):

- **Unitários (Vitest):** `npm test` (ou filtrado com `npx ng test --watch=false --include <ficheiro>`).
- **Isolamento dos testes Angular:** os ficheiros de teste podem partilhar o ambiente do browser no mesmo processo. `frontend/src/test-cleanup.ts` (em `setupFiles`) repõe simulações e limpa `localStorage`/`sessionStorage` depois de cada teste. Também simula `showModal`/`close`, que o jsdom não implementa. Não simular métodos de ciclo de vida de componentes (por exemplo `Dialog.prototype.ngAfterViewInit`): o efeito pode sobreviver à reposição. Uma falha que depende da ordem indica estado partilhado: reproduzir com os dois ficheiros em sequência em vez de repetir até passar.
- **Regressão visual determinística (Playwright + Edge headless, sem contentores):** `npm run e2e:visual`. Corre sobre API simulada (`frontend/e2e/visual/mock-api.ts`), relógio/fuso fixos e viewports `390`, `1024` e `1440` (carregado, vazio, erro e carga), validando capturas, `axe-core`, ausência de scroll horizontal e alvos de toque. Para atualizar baselines após alterações visuais revistas e intencionais: `npm run e2e:visual:update`.
- **E2E funcionais em stack descartável (cria contentor PostgreSQL 18 descartável; requer autorização):**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/E2E-Local.ps1
```

O E2E usa uma base própria PostgreSQL 18, aplica migrations, provisiona no Admin, executa `frontend/e2e/*.spec.ts` e remove o contentor no fim. A compilação corre `npm run publish:api`, que apaga e substitui `backend/src/GabineteFlow.Api/wwwroot` antes da compilação .NET. `-SkipBuild` reutiliza os artefactos quando todos existem.

Estado de aceitação em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
