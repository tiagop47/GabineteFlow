# Tipos, JSON e consultas da API

Os pedidos e respostas usam DTOs com tipos CLR: `Guid`, `DateOnly`, `DateTimeOffset`, `decimal`, `int`, `bool` e enums conforme o campo. As entidades EF não são respostas HTTP. As ações que devolvem dados declaram `ActionResult<T>`; ações sem corpo mantêm `IActionResult`.

A configuração central de `Api/DependencyInjection.cs`, chamada pelo arranque em `Program.cs`, aplica o mesmo contrato a MVC e HTTP JSON:

- O corpo de qualquer pedido está limitado a **256 KB** (`RequestBodyLimitMiddleware`), verificado antes de autenticação, CSRF e leitura do JSON: acima disso a resposta é **413**. Um endpoint pode baixar o limite com `[RequestSizeLimit]` (o webhook do Mailgun usa 64 KB); aumentá-lo exige decisão registada aqui.
- Campos desconhecidos num pedido devolvem **400**, antes do serviço de negócio. Por exemplo, `organizationId` não pode ser enviado na criação de um paciente: a empresa vem da sessão.
- Enums usam nomes JSON, por exemplo `"Income"` e `"Cash"`. Valores numéricos, incluindo `"0"`, são recusados.
- Campos numéricos aceitam tokens numéricos ou strings numéricas à entrada. Por exemplo, `price: 25.50` e `price: "25.50"` são válidos; o retorno continua a conter um número JSON.
- Identificadores e datas são representados por strings JSON, mantendo os tipos próprios dentro do programa. Não há conversão geral de propriedades para `string`.

Na agenda, respostas completas e respostas pessoais têm DTOs distintos. A serialização mantém as formas existentes, sem discriminador adicional. O DTO pessoal omite preços e notas administrativas; o detalhe pessoal também omite pagamentos e enriquecimento XD. A autorização continua a ser decidida no backend.

## Leituras da base de dados

Os controllers tratam HTTP e chamam serviços ou contratos de Application; não recebem repositórios, contextos EF ou implementações de Infrastructure. Filtros de empresa/gabinete e projeções para DTO são executados no repositório, antes da materialização. A montagem das implementações fica na composição de arranque (`DependencyInjection.cs` e `DevelopmentStartup.cs`); a referência do executável a Infrastructure serve essa composição. Os adaptadores XD/SMS, resolução administrativa, Equipa e classificação de falhas de persistência estão em Infrastructure. Readiness e autorização de funcionários usam portos de Application. Os testes de arquitetura verificam estas fronteiras.

**Regra para código novo (utilizador, 01/11/2026):** as entidades declaram propriedades de navegação para as tabelas relacionadas, e as leituras usam essas navegações num `Select` com só os campos que a API devolve, em vez de `join` manuais. Exemplo: `SalesRepository` (`x.Patient.Name`, `x.Lines`). O código existente muda quando for tocado, sem migração em massa. Não se aplica às tabelas do XD, que continuam isoladas no adaptador.

Não há lazy loading. Não usar `Include`: leituras projetam navegações com `Select`, só com os campos necessários, `AsNoTracking`, limites/paginação e cancelamento. Um DTO criado depois de carregar entidades não reduz, por si só, o SQL executado.

A autorização projeta empresa, acessos ativos, estado operacional da subscrição e módulos ativos. Usa quatro SELECTs, independentemente de haver um ou dez gabinetes. O histórico pede todos os contextos autorizados em lote. A decisão usa uma ligação de leitura com snapshot consistente e não tem cache entre pedidos: suspensões e revogações são reavaliadas.

O planeador de aniversários lê pacientes e ligações por lotes de 200, com projeções tipadas, e procura as chaves anuais existentes numa consulta por lote. A restrição única da outbox continua a resolver concorrência entre execuções; os agendamentos continuam a ser persistidos antes de qualquer envio.

Os testes `AuthorizationQueryTests` contam comandos SQL reais em PostgreSQL descartável e verificam revogação imediata. Os testes HTTP de `ControllerTests` verificam campos desconhecidos, enums numéricos, números recebidos como string e os tipos JSON devolvidos. `RequestBoundarySweepTests` percorre todos os endpoints de escrita que a API mapeia (sem lista manual): corpo acima do limite devolve 413 e, nos que têm corpo, JSON truncado, de tipo errado, com campo desconhecido ou aninhamento excessivo devolve 400 sem chamar o repositório. O varrimento não cobre regras de campo (comprimentos, formatos), que continuam em `Rules` e nos testes de cada área, nem o corte de corpos sem `Content-Length`, que só o Kestrel aplica. Estas verificações não constituem um ensaio de carga nem garantem latência para todos os endpoints.

## Escritas, versões e registos clínicos

As respostas ProblemDetails da API e do Admin incluem `traceId`, com o mesmo valor no cabeçalho `X-Correlation-Id`. A validação MVC automática devolve instruções em português e omite os valores, caminhos e mensagens internas do binding. As mensagens de regras de negócio escritas pela aplicação (`DomainException`, `ConflictException` e exceções de domínio do Admin) chegam ao cliente com o código `DomainRule`; exceções técnicas, de infraestrutura ou de fornecedores são sempre mascaradas. O frontend apresenta as mensagens de `DomainRule` e traduz os restantes códigos de erro conhecidos, incluindo a referência para diagnóstico. A expiração da sessão bloqueia o ecrã até à reautenticação com a mesma conta e acesso ao mesmo gabinete (com saída explícita para descartar alterações e voltar a `/entrar`). Os formulários permanecem em memória e os pedidos de escrita exigem uma nova ação do utilizador.

Os handlers HTTP registam novos 5xx com a cadeia de tipos, SQLSTATE quando disponível, stack sanitizada, modelo da rota, identificadores técnicos e `traceId`. O serviço de erros aplica uma segunda sanitização. A revisão e eventual limpeza de registos históricos requerem uma operação de dados própria.

`RequestBodyLimitKestrelTests` verifica o limite de 256 KiB num Kestrel loopback sem base de dados, com leitura direta do corpo e model binding MVC: pedidos acima do limite recebem 413 com comprimento declarado ou transferência chunked. No chunked, o Kestrel conta também os bytes de enquadramento dos chunks; o conteúdo útil aceite pode ser ligeiramente inferior a 256 KiB. Não constitui validação do proxy Caddy nem ensaio de carga.

Mutações exigem sessão/autorização e CSRF; não repetir automaticamente. Usar ETag/If-Match ou a versão no DTO conforme o endpoint. Conflitos preservam os dados atuais e o formulário local. Erros comuns: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 fora do âmbito, 409 conflito e 412 versão obsoleta.

Registos clínicos devolvem `version` desde a criação; o PUT exige a versão lida. Versão ausente/inválida/obsoleta devolve 412. Limites: título 150, notas 4000, diagnóstico 250 e prescrição 1000 caracteres. O cliente conserva a nova versão após guardar.

## Primitivas PostgreSQL

Consultas e alterações de conjuntos usam LINQ, navegações, `ExecuteUpdate`/`ExecuteDelete`, sem SQL manual quando EF tem equivalente. Não remover atomicidade para obter LINQ. `pg_advisory_xact_lock`, read-only transacional, lock timeout, `FOR UPDATE`/`SKIP LOCKED` e reclamações `UPDATE … RETURNING` podem exigir SQL, concentrado em auxiliares que expliquem o propósito. `PostgresLocks` fornece as primitivas e operadores `ForUpdate()`/`ForUpdateSkipLocked()`. O adaptador XD por MySqlConnector é a exceção técnica.
