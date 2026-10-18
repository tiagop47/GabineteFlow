# Contrato operacional de organizações e estabelecimentos

Estado: fronteira HTTP, ligação ao provider administrativo e seletor operacional implementados. Isolamento e migrations administrativas verificados em PostgreSQL descartável. A ativação em produção continua a exigir revisão do provisionamento, permissões de base de dados e dados legados.

## Organização, gabinetes e concorrência

Uma organização representa o cliente comercial e possui vários gabinetes. Cada gabinete possui os seus dados operacionais locais (agendas de profissionais, marcações locais e caixa), identificados por `ClinicId` (`EstablishmentId`). Conforme clarificação de arquitetura (2026-10-18), os pacientes/clientes pertencem à Organização (`OrganizationId`), sendo globais a todos os gabinetes da mesma empresa para partilha de ficha, histórico e unicidade de NIF. As consultas (`Appointments`) continuam associadas ao gabinete específico onde foram realizadas. Uma conta pode ter vários acessos, cada um com o seu papel; ser administrador num gabinete não dá acesso a outro.

A migração operacional `20261018121900_OrganizationPatients` implementa a propriedade do paciente por organização, com backfill exclusivamente de ClinicOrganizations e unicidade de NIF normalizado. Recusa correspondências em falta ou NIFs duplicados, sem fusões automáticas. Histórico partilhado respeita permissões por gabinete e não amplia os acessos do funcionário. Contrato e ativação em `PACIENTES-ORGANIZACAO-API.md`; migração verificada apenas em bases descartáveis, sem aplicação à base de utilização/VPS.

A autorização consulta exclusivamente o `UserId` autenticado. Não há herança de acessos do identificador literal `admin`. A base de dados impõe uma FK composta entre acesso e gabinete por `(OrganizationId, EstablishmentId)`, impedindo associações a organizações erradas. O índice `(UserId, Active)` suporta a descoberta de acessos sem percorrer os acessos de todos os clientes.

As migrations `EnforceEstablishmentOrganization` e `IndexMembershipDiscovery` devem ser aplicadas à base administrativa antes de publicar esta versão. A primeira recusa dados inconsistentes; não reassocia nem elimina acessos automaticamente. Se o script antigo já atribuiu acessos indevidos mas estruturalmente válidos, estes precisam de revisão e revogação explícitas: aplicar a migration não remove essas permissões. O backfill foi corrigido para usar apenas utilizadores do `ClinicId` original e nunca assumir o papel Admin.

Ligações XD só podem ser configuradas e associadas a gabinetes da mesma organização. A resolução operacional também verifica essa correspondência antes de carregar a ligação. O seletor identifica a organização em cada gabinete, incluindo quando o utilizador trabalha para mais de uma organização.

As exclusões PostgreSQL impedem sobreposições do mesmo paciente entre gabinetes da organização; a agenda do profissional continua local, com identidade de colaborador partilhada quando aplicável. Os intervalos são `[início, fim)`, pelo que consultas contíguas são permitidas. ETag/If-Match protege contra alterações simultâneas da mesma marcação. Marcações, idempotência e auditoria são gravadas atomicamente. Um bloqueio transacional PostgreSQL por gabinete/utilizador/chave serializa repetições da mesma intenção entre instâncias da API, evitando deadlocks entre a idempotência e as restrições de agenda. Chaves diferentes continuam a concorrer normalmente, com as restrições de base de dados a decidir o vencedor.

A identidade StaffMember partilhada entre gabinetes impede sobreposições do colaborador e aplica regras de deslocação. Contas/profissionais sem essa associação explícita não devem ser tratados como a mesma pessoa por suposição. Escalabilidade de capacidade ainda requer ensaios de carga; os testes atuais verificam correção concorrente, não uma capacidade comercial de utilizadores.

## Ativação e compatibilidade

`Tenancy:Enabled` / `Tenancy__Enabled` é false por omissão. Nesse modo continuam a aplicar-se Clinic:Id e os papéis existentes.

Quando true, a API não exige Clinic:Id, não faz inicialização automática de gabinete e rejeita `--bootstrap`/`--initialize`. A identidade continua a ser autenticada por Identity; autorização operacional passa a depender de memberships e subscrições atuais. Não são criadas contas, memberships ou organizações automaticamente nesta entrega.

Com `ConnectionStrings:Entitlements` / `ConnectionStrings__Entitlements` configurada, a API compõe `TenantEntitlementService` de Admin.Core com um contexto PostgreSQL próprio. Cada decisão abre uma transação `REPEATABLE READ, READ ONLY`, sem tracking/cache, para obter uma visão consistente dos acessos e da subscrição. Esta ligação aponta para a base que contém o schema administrativo, usando um utilizador dedicado de leitura. Não existe fallback para a ligação operacional nem referência ao executável Admin.Api. Sem configuração, os pedidos protegidos continuam a devolver 503.

O script `deploy/vps/entitlements-read-role.sql` define o grupo de permissões de leitura nas cinco tabelas necessárias. Não contém passwords e não foi executado automaticamente. O utilizador de LOGIN deve ser criado separadamente e não pode ser proprietário das tabelas, superuser, nem herdar permissões mais amplas. A transação só de leitura é uma proteção adicional, não substitui os privilégios PostgreSQL.

## Pedidos HTTP

Mantêm-se cookies e CSRF. Nas rotas com política Clinic/Admin, um utilizador autenticado pode enviar `X-Establishment-Id: <UUID>`. O ID é uma seleção, não uma autorização. Não é aceite OrganizationId fornecido pelo cliente para resolver o âmbito.

O provider recebe o UserId autenticado e o ID selecionado, ou null quando não existe cabeçalho. Só pode selecionar automaticamente quando há exatamente um estabelecimento ativo autorizado. Deve validar organização, estabelecimento, conta, membership, subscrição e módulos do âmbito selecionado. Deve verificar datas e tolerância usando hora do servidor. IDs inexistentes e não autorizados têm a mesma resposta.

| Situação | HTTP | `code` em ProblemDetails |
|---|---|---|
| Cabeçalho inválido, vazio, repetido ou UUID vazio | 400 | InvalidEstablishmentId |
| Mais de um estabelecimento e falta seleção | 400 | EstablishmentSelectionRequired |
| Sem acesso, acesso revogado ou resposta incoerente do provider | 403 | EstablishmentAccessDenied |
| Subscrição restringe a operação | 403 | SubscriptionRestricted |
| Sem módulo Core no âmbito | 403 | ModuleNotLicensed |
| Provider ausente ou indisponível | 503 | TenantAuthorizationUnavailable |

Sem autenticação continuam a aplicar-se as políticas normais (401). As rotas de login, CSRF e logout não exigem licença nem seleção de estabelecimento. Logout mantém autenticação e CSRF. `/api/auth/me` exige contexto autorizado e apresenta o papel atual do estabelecimento.

`GET /api/auth/establishments` exige sessão autenticada, mas não seleção nem subscrição ativa. Devolve apenas estabelecimentos ativos de organizações ativas aos quais o utilizador atual tem acesso ativo, com `{ id, organizationId, organizationName, name }`. Não aceita UserId indicado pelo cliente e não devolve dados operacionais. No modo antigo devolve o gabinete da sessão depois de aplicar a política Clinic existente. Falha de consulta/configuração devolve 503.

Na interface, `/estabelecimentos` permite escolher e trocar de unidade. A seleção fica em sessionStorage por separador; apenas o ID é guardado. Ao trocar, as vistas operacionais são desmontadas e a identidade/papéis locais são limpos; `/api/auth/me` valida o novo contexto antes de abrir a agenda. O interceptor adiciona o ID apenas a pedidos relativos à API, sem o enviar a fornecedores externos nem às rotas de descoberta/login/logout/CSRF. Uma suspensão ou revogação encaminha para a seleção, sem repetir a operação falhada.

O middleware coloca `TenantExecutionContext` nas features do pedido e deriva ClinicContext desse estabelecimento. Substitui papéis e clinic_id apenas no principal deste pedido; nunca grava estes papéis no cookie. Não mantém cache de direitos: a decisão é pedida novamente em cada acesso protegido.

Na primeira fatia, Core protege todas as rotas operacionais, incluindo leituras. A suspensão não concede automaticamente acesso de leitura a pacientes a um gestor. Recuperação comercial deve ocorrer nos endpoints administrativos próprios. Este middleware não protege chamadas diretas de processos em segundo plano: futuros workers devem resolver direitos antes de executar cada ação.

## Isolamento de dados entre organizações

O isolamento já não depende de cada consulta lembrar-se do `Where`. Existem duas barreiras com o mesmo âmbito (a organização do pedido):

1. **Filtros globais EF** (`ApplicationDbContext.ApplyTenantFilters`, filtro nomeado `Tenant`). Tabelas com `OrganizationId` filtram por esse valor; tabelas só com `ClinicId` filtram pelos gabinetes da organização em `ClinicOrganizations`. Uma consulta nova sem filtro manual continua limitada à organização atual.
2. **Row-level security PostgreSQL** (migration `TenantRowLevelSecurity`). `TenantSessionInterceptor` publica `app.organization_id`/`app.tenant_bypass` em cada ligação. As políticas protegem também SQL manual e `IgnoreQueryFilters`. `ClinicOrganizations` fica sem RLS: contém só identificadores e é escrita pelo provisionamento administrativo.

`TenantDataScope` decide o âmbito: `TenantExecutionContext` (modo multi-tenant) ou `LegacyTenantScope` (modo gabinete único, resolvido por `LegacyTenantScopeMiddleware`). Um pedido HTTP sem tenant resolvido não vê linhas de tenant (fail-closed). Código fora de pedidos HTTP (CLI, arranque, testes) corre como sistema. Exceções explícitas usam `BeginSystem()` (recuperação de conta anónima); futuros workers devem usar `BeginOrganization(id)` antes de cada ação.

**Ativação do RLS:** proprietários de tabelas e superusers ignoram RLS. A instalação VPS (`deploy/vps`) já liga a API com `gabineteflow_app` através de `permissoes-runtime.sh`, por isso as duas barreiras estão ativas. Em desenvolvimento, no Windows e em `docker-compose.prod.yml`/`deploy/local` a API continua com o proprietário: só os filtros EF estão ativos. Noutros ambientes, para ativar a segunda barreira, executar `deploy/vps/app-runtime-role.sql` como administrador após as migrations, criar um LOGIN dedicado no grupo `gabineteflow_runtime` e usá-lo em `ConnectionStrings:Clinic`; as migrations continuam com o proprietário. `ConnectionStrings:Admin` não deve usar este papel.

**Entidades novas:** qualquer tabela com `ClinicId`/`OrganizationId` tem de ser registada em `ApplyTenantFilters` e ter política RLS na sua migration. `TenantIsolationTests` falha se faltar um dos dois, e inclui um varrimento de todos os endpoints `/api` de uma organização contra os identificadores de outra.

## XD e integração administrativa

No modo multi-tenant a configuração XD global é deliberadamente desativada, incluindo sincronização implícita durante pesquisas/criação de pacientes. Um adaptador futuro terá de resolver ligações autorizadas por organização/estabelecimento antes de reativar estas operações.

O provider administrativo deve devolver o contrato de Application, evitando interfaces homónimas incompatíveis. Duas APIs não partilham automaticamente cache ou eventos em memória. A primeira implementação deve consultar os direitos atuais, sem cache local de 60s. Permissões PostgreSQL de leitura administrativa e de operação precisam de configuração explícita; não se presume isolamento só pela existência de schemas.

## Validação

`TenantAccessTests` usa a pipeline HTTP real com autenticação simulada. Inclui cenários com provider simulado e um cenário com o serviço administrativo real sobre repositório simulado, verificando suspensão/reativação, módulo e revogação. `TenantDatabaseTests` aplica as migrations administrativas e verifica o provider real em PostgreSQL, a FK composta, múltiplos gabinetes com papéis diferentes, revogação e suspensão. `BackfillIsolationTests` executa o script legado duas vezes e verifica que não concede acessos entre organizações. `ApiTests` usa Identity e PostgreSQL reais, incluindo 12 criações simultâneas com a mesma chave, reagendamentos concorrentes e alterações com versões obsoletas. Exigem `GABINETEFLOW_TEST_POSTGRES` com permissão CREATE DATABASE e usam apenas bases descartáveis geradas pelos testes.

Executar dentro de backend:

```powershell
dotnet test Tests/Application.Tests/Application.Tests.csproj --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~TenantAccessTests|FullyQualifiedName~TenantDatabaseTests|FullyQualifiedName~ControllerTests' --verbosity minimal
```

Validação desta alteração: suite backend com PostgreSQL real — 175 testes passaram, sem ignorados (34 Admin, 106 Application, 35 Domain). O teste de 12 criações idempotentes foi também executado com dois hosts HTTP independentes e passou. Os três testes Angular do seletor passaram; TypeScript, templates Angular, ESLint e formatação dos ficheiros verificados passaram. Não foram executados testes de carga, validação visual ou publicação em produção.
