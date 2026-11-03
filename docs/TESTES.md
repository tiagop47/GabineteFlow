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

As fixtures comuns em `Shared/Integration` são compiladas nos projetos de integração por inclusão de fontes. Não há referências entre projetos de testes. Os namespaces acompanham os projetos; `Application.Tests/Unitarios` conserva os testes unitários existentes.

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

A validação integral fornece PostgreSQL e MariaDB descartáveis próprios, compila para artefactos separados e inclui todos os projetos. **Cria/arranca contentores:** só executar quando essa operação estiver autorizada. Se não estiver, executar os checks disponíveis e registar explicitamente o que ficou por validar; não apresentar isso como suite integral aprovada:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1
```

O histórico de contagens antigas fica no Git. O estado de aceitação atual está em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
