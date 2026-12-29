# Arquitetura do backend

A solução [GabineteFlow.slnx](../GabineteFlow.slnx) lista os projetos .NET em `backend/src/` e as suites em `backend/Tests/`. A interface Angular está em `frontend/`.

## Responsabilidades

Monólito modular em `backend/src/`. Os nomes abaixo omitem o prefixo `GabineteFlow.`. Para verificar referências diretas, use `rg 'ProjectReference' backend/src -g '*.csproj'`.

| Local | Responsabilidade e pontos de entrada |
| --- | --- |
| `Core/Domain` | Entidades, invariantes e exceções. Sem referências externas. |
| `Core/Application` | Casos de uso, contratos em `Abstractions/`, serviços em `Services/`, projeções em `Mappers/`. Depende de Domain e Scheduling. |
| `Modules/Scheduling` | [Marcações e disponibilidade](SCHEDULING.md), `IAppointmentRepository`, `ISlotRepository` e [Agenda Inteligente](MODULOS.md). Só referencia Domain. |
| `Modules/Communications` | [Planeamento, outbox, entrega, reconciliação e retenção](COMUNICACOES.md). Só referencia Domain entre projetos da solução. |
| `Modules/Invoicing` | [Faturação](FATURACAO-MOLONI.md). Depende de Domain e Persistence.Postgres. |
| `Modules/Admin` | Admin.Domain guarda regras comerciais. Admin.Core implementa casos de uso e persistência. Referencia Admin.Domain, Application, Communications, Hosting e Persistence.Postgres. |
| `Core/Infrastructure` | `DependencyInjection.cs`, EF, Identity, XD e `Repositories/`. Referencia Application, Domain, Admin.Core, Communications, Invoicing e Persistence.Postgres. |
| `Core/Persistence.Postgres` | Bloqueios PostgreSQL partilhados em `PostgresLocks.cs`. |
| `Hosts/Api` | Controllers, autorização, ETags, localização de recursos e `ExceptionMiddleware`. Compõe os adaptadores. |
| `Hosts/Admin.Api` e `Hosts/Hosting` | Painel Razor e comandos administrativos no primeiro. Configuração e telemetria comuns no segundo. |

Validar entradas antes de consultar a base. Entidades protegem alterações com métodos de domínio. Injetar o relógio nos serviços. Os controllers delegam nos contratos de aplicação. Os repositórios mantêm a atomicidade de marcações, referências, idempotência e auditoria. Consultar [contratos e projeções](API-TIPOS-E-CONSULTAS.md).

## Conservação e auditoria

Contas, funcionários, pacientes, gabinetes, consultas, caixa, registos clínicos e entidades comerciais não são apagados nos fluxos normais. Desativar/revogar/suspender preserva IDs e histórico. `SaveChanges` síncrono/assíncrono rejeita hard delete de negócio e alterações à auditoria; a auditoria só admite inserção.

Anonimização é a exceção explícita para dados identificadores e vínculos XD; conservar o histórico e impedir reidentificação. Integrações são arquivadas (`Status=Archived`), conservando associações/auditoria; não editar uma ligação arquivada. Estas garantias da aplicação não tornam a base imutável perante SQL administrativo. Purgas técnicas (idempotência, outbox, erros) não são purgas de negócio.

Para o isolamento e o âmbito explícito das consultas, seguir o [contrato da instalação](INSTALACAO-EMPRESA-UNICA.md#âmbito-dos-dados).

## Validação e guardas em CI

API e Admin preparam no arranque os metadados de validação MVC, incluindo records aninhados, antes de aceitar pedidos; sem isto, pedidos concorrentes no arranque a frio falhavam (`MvcValidationWarmup`, testes `MvcValidationWarmupTests` e `MvcValidationColdStartTests`).

`ApiArchitectureTests` e `AdminControllerArchitectureTests` reforçam fronteiras em CI:
- `Domain`, `Scheduling` e `Application` não referenciam EF Core, ASP.NET Core, Npgsql nem Resend (`Domain` sem referências `GabineteFlow.*`; `Scheduling` só `Domain`; `Application` só `Domain` e `Scheduling`).
- `Infrastructure` isola `Microsoft.AspNetCore.Http` / `IHttpContextAccessor` apenas em `Identity/AuthenticationService.cs`, proíbe `IClinicApplicationService` e confina `IClinicRepository` a `DependencyInjection.cs` e `Repositories/ClinicRepository.cs`.
- Controllers da API dependem apenas de contratos segregados (sem `IClinicApplicationService`, `IClinicRepository`, `IDocumentSigningService`, `ITeamAdministrationService` nem `RequestServices.Get*Service`). A composição DI mantém aliases de `IOnlineBookingRepository` no mesmo âmbito scoped e `OnlineBookingService` expõe apenas o construtor de composição.
- `AdminDependencyInjection.AddAdminDatabase` devolve uma única connection string resolvida e reutilizada em `AdminDbContext` e `AddCommunications`, sem password hardcoded de fallback.


[Suites e execução](TESTES.md) · [Aceitação pendente](ESTADO-PRODUTO.md).
