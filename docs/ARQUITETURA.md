# Arquitetura do backend

A raiz da solução .NET é `backend/`; o frontend Angular permanece em `frontend/`.

```text
backend/
  src/
    GabineteFlow.Domain/
      Entities/
      Enums/
      Exceptions/
      Rules.cs
    GabineteFlow.Scheduling/ # Coordenação de marcações e regras de disponibilidade
      SmartScheduling/ # Agenda Inteligente, módulo comercial opcional no mesmo projeto
    GabineteFlow.Application/
      Abstractions/
      Dtos/
      Mappers/
      Services/
    GabineteFlow.Infrastructure/
      Configuration/
      Repositories/
      Identity/
      Migrations/
      ApplicationDbContext.cs
      DependencyInjection.cs
      XdReadAdapter.cs
    GabineteFlow.Api/
      Controllers/
      Middleware/
      Program.cs
  Tests/
    Domain.Tests/
    Application.Tests/
      Unitarios/
    Infrastructure.Tests/
    Api.Integration.Tests/
    Infrastructure.Integration.Tests/
    Admin.Tests/
    Shared/
```

## Responsabilidades

- **SmartScheduling** é uma área dentro de Scheduling e contém o motor de correspondência de lista de espera da Agenda Inteligente. Partilha o assembly Scheduling; licença por organização e permissões individuais são verificadas separadamente. Inclui lista de espera persistente e fluxo de aprovação; consultar sugestões não envia mensagens nem reserva vagas. Fronteiras, contratos e critérios para novos projetos em [MODULOS.md](MODULOS.md).

- **Domain** não referencia projetos nem pacotes externos. As entidades têm setters privados, construtores validados e métodos de alteração que preservam invariantes. Construtores privados sem parâmetros permitem materialização pelo EF. `DomainException` identifica entradas inválidas; as restantes exceções permitem distinguir ausência, conflito, versão obsoleta e indisponibilidade da integração.
- **Scheduling** referencia apenas Domain. Coordena criação, reagendamento, estados e consultas de agenda através de `IAppointmentRepository`, e contém as regras semanais de disponibilidade e ausências. Não contém infraestrutura nem integrações XD. Contratos e garantias em [SCHEDULING.md](SCHEDULING.md).
- **Application** referencia Domain e Scheduling. `ClinicApplication` coordena os casos de uso através de `IClinicRepository` e `IXdIntegrationService`, delega a coordenação de marcações em Scheduling, recebe o relógio por injeção e devolve records imutáveis. `ClinicMappers` contém conversões explícitas. As validações que dependem apenas do pedido são executadas antes do acesso ao repositório.
- **Infrastructure** referencia Application e Domain. `ClinicRepository` mantém transações, auditoria, idempotência, isolamento por gabinete e controlo de concorrência. Cada entidade tem uma classe `IEntityTypeConfiguration`; o contexto aplica-as pelo assembly. `AddInfrastructureServices` regista o contexto, repositório, adaptador XD, autenticação e relógio. Identity e MySqlConnector ficam nesta camada.
- **Api** contém controllers que delegam nos serviços. A interpretação de cabeçalhos HTTP, ETags, localização de recursos e políticas de autorização fica nos controllers. `ExcecoesMiddleware` converte exceções em Problem Details: 400, 404, 409, 412, 503 ou 500, sem expor detalhes internos em falhas inesperadas. `Program.cs` configura DI, segurança, arranque, health checks e pipeline.

Controllers e middleware consomem contratos/DTOs de Application, sem contextos, repositórios ou implementações de Infrastructure. A referência do executável a Infrastructure fica limitada à composição (`DependencyInjection.cs`, `DevelopmentStartup.cs`). Gestão de equipa, adaptadores administrativos/XD/SMS e classificação de falhas do fornecedor residem em Infrastructure. O Admin usa serviços de aplicação em Admin.Core; filtros de empresa/gabinete e projeções são aplicados no repositório. Os testes de arquitetura impedem regressões destas fronteiras.

O repositório agrega operações do gabinete para conservar a atomicidade entre marcações, referências externas, idempotência e auditoria. Os contratos HTTP mantêm os caminhos e nomes de campos existentes. As migrações conservam os identificadores e as operações SQL; os metadados CLR acompanham os namespaces e o novo nome do contexto.

## Conservação e auditoria

Contas, funcionários, pacientes, gabinetes, consultas, caixa, registos clínicos e entidades comerciais não são apagados nos fluxos normais. Desativar/revogar/suspender preserva IDs e histórico. `SaveChanges` síncrono/assíncrono rejeita hard delete de negócio e alterações à auditoria; a auditoria só admite inserção.

Anonimização é a exceção explícita para dados identificadores e vínculos XD; conservar o histórico e impedir reidentificação. Integrações são arquivadas (`Status=Archived`), conservando associações/auditoria; não editar uma ligação arquivada. Estas garantias da aplicação não tornam a base imutável perante SQL administrativo. Purgas técnicas (idempotência, outbox, erros) não são purgas de negócio.

Uma empresa por instalação; não há filtros globais de empresa/RLS. Queries filtram explicitamente por empresa/gabinete. Controllers delegam nos serviços; queries usam navegações e projeções LINQ. Primitivas PostgreSQL sem equivalente ficam em auxiliares nomeados: [API-TIPOS-E-CONSULTAS.md](API-TIPOS-E-CONSULTAS.md).

## Validação

Suites, comandos, permissões de testes e limites: [TESTES.md](TESTES.md). Resultados vigentes e aceitação pendente: [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md). Compilar/testar para `--artifacts-path` para não bloquear a API em uso. Não há GitHub Actions; validação local e hook pre-push.
