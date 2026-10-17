# Contrato operacional de organizações e estabelecimentos

Estado: fronteira HTTP, ligação ao provider administrativo e seletor operacional implementados. Migração, segurança completa da API Admin, UI administrativa e validação com PostgreSQL ainda pendentes. Não está pronto para ativar em produção.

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

## XD e integração administrativa

No modo multi-tenant a configuração XD global é deliberadamente desativada, incluindo sincronização implícita durante pesquisas/criação de pacientes. Um adaptador futuro terá de resolver ligações autorizadas por organização/estabelecimento antes de reativar estas operações.

O provider administrativo deve devolver o contrato de Application, evitando interfaces homónimas incompatíveis. Duas APIs não partilham automaticamente cache ou eventos em memória. A primeira implementação deve consultar os direitos atuais, sem cache local de 60s. Permissões PostgreSQL de leitura administrativa e de operação precisam de configuração explícita; não se presume isolamento só pela existência de schemas.

## Validação

`TenantAccessTests` usa a pipeline HTTP real com autenticação simulada. Inclui cenários com provider simulado e um cenário com o serviço administrativo real sobre repositório simulado, verificando suspensão/reativação, módulo e revogação. Não prova persistência nem autenticação Identity real. `TenantDatabaseTests` verifica o provider e diretório reais em PostgreSQL, com base descartável e contextos independentes. Exige `GABINETEFLOW_TEST_POSTGRES` e permissão CREATE DATABASE; sem essa variável é explicitamente ignorado. Usa EnsureCreated, portanto não substitui um teste das migrations comerciais.

Executar dentro de backend:

```powershell
dotnet test Tests/Application.Tests/Application.Tests.csproj --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~TenantAccessTests|FullyQualifiedName~TenantDatabaseTests|FullyQualifiedName~ControllerTests' --verbosity minimal
```

Resultado em 2026-10-17: 37 testes passaram, 1 PostgreSQL ignorado por falta de configuração. Frontend: TypeScript (`tsc --noEmit`), templates Angular (`ngc --noEmit`) e ESLint dos ficheiros alterados passaram. Os testes Angular não executaram: esbuild falhou ao criar processo com `spawn EPERM`. Não foi feita validação visual nem publicação.
