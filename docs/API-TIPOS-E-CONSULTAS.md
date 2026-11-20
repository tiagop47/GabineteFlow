# Tipos, JSON e consultas da API

Os pedidos e respostas usam DTOs com tipos CLR: `Guid`, `DateOnly`, `DateTimeOffset`, `decimal`, `int`, `bool` e enums conforme o campo. As entidades EF não são respostas HTTP. As ações que devolvem dados declaram `ActionResult<T>`; ações sem corpo mantêm `IActionResult`. Alguns DTOs recebem datas como texto validado pelo serviço, por exemplo `AddWaitlistEntry` usa `string` para `earliestStart` e `latestEnd`.

A configuração central de `Api/DependencyInjection.cs`, chamada pelo arranque em `Program.cs`, aplica o mesmo contrato a MVC e HTTP JSON:

- O corpo de qualquer pedido está limitado a **256 KiB** (`RequestBodyLimitMiddleware`), verificado antes de autenticação, CSRF e leitura do JSON: acima disso a resposta é **413**. Um endpoint pode baixar o limite com `[RequestSizeLimit]` (o webhook do Mailgun usa 64 KiB); aumentá-lo exige decisão registada aqui. O PNG público tem um limite próprio de 160 KiB, conforme o [contrato de fotografia](MARCACAO-ONLINE.md#cartões-de-disponibilidade-e-fotografias).
- Campos desconhecidos num pedido devolvem **400**, antes do serviço de negócio. Por exemplo, `organizationId` não pode ser enviado na criação de um paciente: a empresa vem da sessão.
- Enums usam nomes JSON, por exemplo `"Income"` e `"Cash"`. Valores numéricos, incluindo `"0"`, são recusados.
- Campos numéricos aceitam tokens numéricos ou strings numéricas à entrada. Por exemplo, `price: 25.50` e `price: "25.50"` são válidos; o retorno continua a conter um número JSON.
- Identificadores e datas são representados por strings JSON, mantendo os tipos próprios dentro do programa. Não há conversão geral de propriedades para `string`.

Os limites fixos definidos em `Api/DependencyInjection.cs` rejeitam excesso com 429 e sem fila. Agenda Inteligente e Comunicações usam utilizador com fallback para IP. As restantes políticas usam IP.

| Política | Limite |
| --- | --- |
| `smart-scheduling` | 60/min |
| `communications` | 30/min |
| `public-booking` | 60/min |
| `public-booking-request` | 5/10 min |
| `login` | 10/min |
| `patient-portal-link` | 5/min |
| `patient-portal-redeem` | 10/min |

Na agenda, respostas completas e respostas pessoais têm DTOs distintos. A serialização mantém as formas existentes, sem discriminador adicional. O DTO pessoal omite preços e notas administrativas; o detalhe pessoal também omite pagamentos e enriquecimento XD. A autorização continua a ser decidida no backend.

## Leituras da base de dados

**Regra para código novo:** as entidades declaram propriedades de navegação para as tabelas relacionadas, e as leituras usam essas navegações num `Select` com só os campos que a API devolve, em vez de `join` manuais. Exemplo: `SalesRepository` (`x.Patient.Name`, `x.Lines`). O código existente muda quando for tocado, sem migração em massa. Não se aplica às tabelas do XD, que continuam isoladas no adaptador.

Não há lazy loading. Não usar `Include`: leituras projetam navegações com `Select`, só com os campos necessários, `AsNoTracking`, limites/paginação e cancelamento. Um DTO criado depois de carregar entidades não reduz, por si só, o SQL executado.

A autorização projeta empresa, acessos ativos, estado operacional da subscrição e módulos ativos. Usa quatro SELECTs, independentemente de haver um ou dez gabinetes. O histórico pede todos os contextos autorizados em lote. A decisão usa uma ligação de leitura com snapshot consistente e não tem cache entre pedidos: suspensões e revogações são reavaliadas.

## Escritas, versões e registos clínicos

Falhas HTTP 5xx capturadas por `ExcecoesMiddleware` registam uma descrição técnica (cadeia de tipos e SQLSTATE quando disponível), tipo principal, stack e traceId, sem mensagens livres das exceções ou das exceções internas. O serviço de erros mantém a sanitização adicional dos campos. A revisão de outros chamadores, metadados e registos antigos está nas [pendências](ESTADO-PRODUTO.md#segurança-e-privacidade).

No Kestrel, a transferência chunked conta também bytes de enquadramento para o limite. Ver [testes HTTP](TESTES.md).

Mutações exigem sessão/autorização e CSRF; não repetir automaticamente. Usar ETag/If-Match ou a versão no DTO conforme o endpoint. Conflitos preservam os dados atuais e o formulário local. Erros comuns: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 fora do âmbito, 409 conflito e 412 versão obsoleta. Os contratos de [pacientes](PACIENTES-ORGANIZACAO-API.md), [catálogo](SCHEDULING.md#serviços-e-tipos-de-catálogo) e [aprovação online](MARCACAO-ONLINE.md#aprovação-expiração-e-repetição) documentam os casos com 409 ou 428.

Registos clínicos devolvem `version` desde a criação; o PUT exige a versão lida. Versão ausente/inválida/obsoleta devolve 412. Limites: título 150, notas 4000, diagnóstico 250 e prescrição 1000 caracteres. O cliente conserva a nova versão após guardar.

## Primitivas PostgreSQL

Consultas e alterações de conjuntos usam LINQ, navegações, `ExecuteUpdate`/`ExecuteDelete`, sem SQL manual quando EF tem equivalente. Não remover atomicidade para obter LINQ. `pg_advisory_xact_lock`, read-only transacional, lock timeout, `FOR UPDATE`/`SKIP LOCKED` e reclamações `UPDATE … RETURNING` podem exigir SQL, concentrado em auxiliares que expliquem o propósito. `PostgresLocks` fornece as primitivas e operadores `ForUpdate()`/`ForUpdateSkipLocked()`. O adaptador XD por MySqlConnector é a exceção técnica.
