# Arquitetura do backend

A solução [GabineteFlow.slnx](../GabineteFlow.slnx) lista os projetos .NET em `backend/src/` e as suites em `backend/Tests/`. A interface Angular está em `frontend/`.

## Responsabilidades

- **SmartScheduling** contém o motor da Agenda Inteligente no assembly Scheduling. Ver [licença e fluxo de aprovação](MODULOS.md).

- **Domain** não referencia projetos nem pacotes externos. As entidades têm setters privados, construtores validados e métodos de alteração que preservam invariantes. Construtores privados sem parâmetros permitem materialização pelo EF. `DomainException` identifica entradas inválidas; as restantes exceções permitem distinguir ausência, conflito, versão obsoleta e indisponibilidade da integração.
- **Scheduling** referencia apenas Domain. Coordena criação, reagendamento, estados e consultas de agenda através de `IAppointmentRepository`, e contém as regras semanais de disponibilidade e ausências. Não contém infraestrutura nem integrações XD. Contratos e garantias em [SCHEDULING.md](SCHEDULING.md).
- **Application** referencia Domain e Scheduling. `ClinicApplication` coordena os casos de uso através de `IClinicRepository` e `IXdIntegrationService`, delega a coordenação de marcações em Scheduling, recebe o relógio por injeção e devolve records imutáveis. `ClinicMappers` contém conversões explícitas. As validações que dependem apenas do pedido são executadas antes do acesso ao repositório.
- **Infrastructure** referencia Application e Domain. `ClinicRepository` mantém transações, auditoria, idempotência, isolamento por gabinete e controlo de concorrência. Cada entidade tem uma classe `IEntityTypeConfiguration`; o contexto aplica-as pelo assembly. `AddInfrastructureServices` regista o contexto, repositório, adaptador XD, autenticação e relógio. A autenticação operacional usa Identity e a integração XD usa MySqlConnector nesta camada.
- **Api** contém controllers que delegam nos serviços. A interpretação de cabeçalhos HTTP, ETags, localização de recursos e políticas de autorização fica nos controllers. `ExceptionMiddleware` converte exceções em Problem Details: 400, 403, 404, 409, 412, 413, 503 ou 500, sem expor detalhes internos em falhas inesperadas. `Program.cs` configura DI, segurança, arranque, health checks e pipeline.

- **Communications** contém planeamento, outbox, entrega, reconciliação e retenção de SMS/email. API e Infrastructure fornecem composição e adaptadores. Ver [Comunicações](COMUNICACOES.md).
- **Admin.Domain** contém entidades e regras comerciais e de provisionamento. **Admin.Core** implementa casos de uso, persistência e serviços de integração do Admin. **Admin.Api** serve o painel Razor, endpoints administrativos e comandos de operação.

Controllers e middleware delegam através dos contratos de aplicação. Os testes de arquitetura verificam essa fronteira. A referência da API a Infrastructure é usada na composição. Os repositórios conservam atomicidade de marcações, referências, idempotência e auditoria. Ver [consultas e projeções](API-TIPOS-E-CONSULTAS.md).

## Conservação e auditoria

Contas, funcionários, pacientes, gabinetes, consultas, caixa, registos clínicos e entidades comerciais não são apagados nos fluxos normais. Desativar/revogar/suspender preserva IDs e histórico. `SaveChanges` síncrono/assíncrono rejeita hard delete de negócio e alterações à auditoria; a auditoria só admite inserção.

Anonimização é a exceção explícita para dados identificadores e vínculos XD; conservar o histórico e impedir reidentificação. Integrações são arquivadas (`Status=Archived`), conservando associações/auditoria; não editar uma ligação arquivada. Estas garantias da aplicação não tornam a base imutável perante SQL administrativo. Purgas técnicas (idempotência, outbox, erros) não são purgas de negócio.

Para o isolamento e o âmbito explícito das consultas, seguir o [contrato da instalação](INSTALACAO-EMPRESA-UNICA.md#âmbito-dos-dados).

## Validação

API e Admin preparam no arranque os metadados de validação MVC, incluindo records aninhados, antes de aceitar pedidos; sem isto, pedidos concorrentes no arranque a frio falhavam (`MvcValidationWarmup`, testes `MvcValidationWarmupTests` e `MvcValidationColdStartTests`).


[Suites e execução](TESTES.md) · [Aceitação pendente](ESTADO-PRODUTO.md).
