# GabineteFlow: análise técnica e plano de produto

## Resumo de decisão

A base existente permite reaproveitar conhecimento real do XD: entidades, contactos, artigos, CRM, comunicações e instalação local. Já usa uma separação Domain/Application/Infrastructure/Api. A integração de dados observada é acesso direto a MySQL por EF Core, ADO.NET e Dapper; não foi encontrada uma API oficial de faturação implementada.

Recomendo uma aplicação independente, com quatro projetos .NET e frontend Angular, PostgreSQL próprio e um adaptador XD inicialmente de leitura. O produto anterior mantém a sua função. Reaproveitamos consultas verificadas e componentes úteis, sem tornar a nova agenda dependente das campanhas, licenciamento ou escrita no CRM antigo.

O MVP comercial inclui agenda, pacientes, serviços, profissionais, dashboard operacional, histórico, referências de faturação verificadas e email. A leitura de documentos/PDF do XD é uma dependência a investigar, não uma capacidade que o código atual prove. A primeira slice pode ser entregue antes dessa investigação; a promessa comercial de timeline fiscal completa depende dela.

## A. Análise do código existente

### Âmbito e evidência

Inventariados solução, projetos, dependências, modelos, interfaces, repositórios, arranque, segurança, notificações, jobs, frontend, scripts de instalação e testes. A análise distingue implementação observada de capacidades propostas. Não foi realizada ligação a uma instalação XD nem executada emissão, sincronização de clientes ou envio real. O conteúdo das DLLs proprietárias não constitui um contrato de integração validado.

Existem numerosas alterações e renomeações anteriores no working tree. Não foram revertidas nem incorporadas numa refatoração. Os caminhos seguintes são relativos ao repositório analisado.

### Estrutura e dependências

| Componente | Observado | Reutilização |
|---|---|---|
| `Plugin.slnx` | Quatro projetos backend e `Plugin.Tests`; plugins não incluídos na solução | Organização de referência |
| `backend/Directory.Build.props` | .NET 10, nullable, implicit usings, LangVersion latest | Manter plataforma; fixar SDK na nova solução |
| `Plugin.Domain` | Modelos XD com atributos Table/Column e registos próprios | Conhecimento do esquema; não importar estes modelos para o novo domínio |
| `Plugin.Application` | Referência a Domain; serviços por feature, contratos, templates, BackgroundService | Padrão pragmático de casos de uso; extrair regras úteis |
| `Plugin.Infrastructure` | Domain/Application; EF Core 9, Pomelo 9, MySqlConnector 2.6, Dapper 2.1; JSON local | Consultas XD e transportes, sujeitos a adaptação |
| `Plugin.Api` | Controllers, OpenAPI 10, Serilog 10, configuração/DI; EF/Pomelo no arranque | Tratamento de erros, logging e estrutura HTTP |
| `Plugin.Tests` | xUnit 2.9, EF InMemory, coverlet | Casos de segurança e normalização como referência |
| `frontend` | Angular 21.2, TypeScript 5.9, Bootstrap 5.3, RxJS, Vitest | Pesquisa, formulários, estilos e experiência da equipa |
| `Plugin.XDPlugin` | Cinco projetos .NET Framework 4.8/WinForms | Launcher opcional no XD, separado do backend moderno |

Os cinco plugins são `Plugin.Campanhas`, `Plugin.Contactos`, `Plugin.MenuDigital`, `Plugin.Pedidos` e `Plugin.Relatorios`. `Directory.Build.props` referencia `XDPeople.NET.dll` e `XDPeople.License.dll`. `XDFeatureEntryPoint` implementa `IEntryPoint`, deriva de `GCAddinEntryPoint` e usa `DelegateCommand<CommandParameter>` para abrir uma rota através de `LaunchHelper.Launch`. `PosHub.Execute(ScriptHost host)` é um script XRest compilado em runtime, fora dos projetos. Isto demonstra integração de lançamento/menu, não emissão fiscal.

### Ligação e armazenamento

`Plugin.Api/ApplicationStartup.cs` configura `AplicacaoDbContext` com `UseMySql`, lendo `ConnectionStrings:DefaultConnection` ou `DbConnectionString`. `DbServerVersion` evita autodeteção; sem valor, existe tentativa de autodeteção e fallback para MySQL 8. O contexto mapeia dados XD. Não é um contexto PostgreSQL da nossa plataforma.

`LocalJsonStore` guarda estado próprio em `C:\PluginXD\Data` no Windows, com ficheiro temporário e substituição, e um `SemaphoreSlim` por processo. Protege a escrita de um ficheiro, mas não oferece transações entre operações nem coordenação entre instâncias. Existem stores para automações, templates e listas. A importação de contactos cria tabelas próprias na mesma ligação MySQL do XD.

### Entidades e tabelas realmente mapeadas

| Modelo C# | Tabela XD | Campos/relação relevantes observados |
|---|---|---|
| `Entidade` | `entities` | `Id`; `ChaveEntidade` → `KeyId`; `TipoEntidade` → `EntityType`; `Nome` → `Name`; `NomeFiscal` → `BusinessName`; `Nif` → `Vat`; `Email` → `Email1`; `Telefone` → `Phone1`; `Telemovel` → `MobilePhone1`; `Inativo` → `Inactive`; `Saldo` → `Balance`; `SincronizadoEm` → `SyncStamp` |
| `MoradaEntidade` | `entityaddresses` | `ChaveEntidade` → `EntityKeyId`; relação 1:N pela chave alternativa `Entidade.ChaveEntidade`; AddressType, AddressLine1/2, país e localização |
| `Contacto` | `customerscontacts` | `CustomerKeyId`, nome, contactos, BirthDate, Obs, SyncStamp; contacto de entidade não equivale automaticamente a paciente |
| `CrmHistory` | `crm_history` | CustomerKeyId, Date, Task_Id, User, Obs, state_id, priority_id, Time e EndTime |
| `CrmTipoAtividade` | `crm_task` | Id, Name |
| `CrmEstado` | `crm_state` | id, state |
| `CrmPrioridade` | `crm_priority` | id, priority |
| `Utilizador` | `users` | Id, GroupId, Name, Email, Inactive; também campos Password/X64Password, que a nova aplicação não deve importar |
| `GrupoUtilizadores` | `usersgroups` | Id, Description |

Consultas adicionais sem entidades EF: `entitytypes`, `items` e `itemsgroups`. `MenuDigitalRepository` lê `items.Id`, `GroupId`, `Description`, `ExtraDescription`, `RetailPrice1` a `RetailPrice5`, `WarningMessage`, `PreparationMode` e `UnavailableUntil`; junta `itemsgroups.Id/Description`. Esta consulta foi construída para menu digital, não prova regras de preço/imposto de serviços clínicos.

Tabelas criadas pelo plugin, não identificadas como tabelas nativas XD: `contact_import_sessions` e `contact_import_staging`. Devem ficar fora da integração nova.

Não foram encontrados modelos/repositórios de cabeçalhos e linhas de faturas, recibos, séries fiscais, impostos ou PDF fiscal. Não atribuímos nomes imaginados às suas tabelas.

### Contratos e operações existentes

| Contrato existente | Operações verificadas | Aplicação ao produto |
|---|---|---|
| `IEntidadeRepository` | `ObterTodosAsync`, `ObterPorIdAsync`, `ObterEntidadeAtivaAsync`, `ObterTiposEntidadeAsync`, verificações de ID/chave/email, projeções vCard; `ObterParaAtualizarAsync` e `GuardarAsync` | Base de pesquisa/consulta; nova projeção paginada e mínima; excluir métodos de escrita |
| `IContactoRepository` | Listar, obter, verificar email, aniversariantes/incompletos, `GuardarAsync` | Contactos administrativos; sem converter automaticamente todos em pacientes |
| `IContactSyncRepository` | `ObterContactosXdAsync`, criar/listar/confirmar/descartar sessões de importação | Normalização e reconciliação como referência, não reutilizar importação para XD |
| `ICrmRepository` | `ObterAtividadesAsync`, catálogos, verificações, `CriarAsync`, `GuardarEObterAsync` | Histórico CRM opcional; sessões pertencem à plataforma |
| `IMenuDigitalRepository` | `ObterGruposAsync`, `ObterArtigosDosGruposAsync` | Consultas reais para seleção de artigo XD, adaptadas para serviços |
| `IRelatoriosRepository` | Consultas de entidades/saldos | Saldo indicativo; não confundir com dívida de uma consulta |
| `IMailgunSmtpClient` | `EnviarAsync(MailMessage)` | Transporte SMTP existente, encapsulado por `IEmailService` independente de MailMessage |
| `IUsenditSmsClient` | `EnviarAsync`, `EnviarNormalizadoAsync`, `ObterCreditosAsync` | Já existe fornecedor SMS real; preferir avaliá-lo antes de criar outro |
| `IAutomacaoComunicacaoRepository` / `IAutomacaoComunicacaoStore` | Destinatários e persistência de automações | Experiência útil; persistência/semântica diferentes para lembretes |
| `IEmpresaClienteResolver` | `ResolverAsync` lê licença/configuração | Não é descoberta da empresa na BD XD nem isolamento multi-tenant |

`EntidadeRepository.ObterTodosAsync` carrega listas sem paginação e projeta moradas e última atividade CRM. A nova pesquisa precisa de consulta reduzida, limite e cancelamento. `ObterPorIdAsync` exclui inativos: ausência nessa operação não prova eliminação.

### Fronteira de segurança XD

1. **Leitura direta candidata a reutilização:** entidades, contactos, catálogos, artigos e CRM. Usar credencial apenas SELECT, consultas parametrizadas, projeções mínimas, timeout e ensaio com a versão real. Leitura direta não é API oficial nem garantia de compatibilidade futura.
2. **Interface do SDK observada:** pontos de entrada dos plugins/menu. Não foi observado contrato oficial para criação de cliente/documento/PDF. Os [manuais de integração XD](https://www.xdsoftware.pt/component/weblinks/category/70-manuais-de-integracao) são um ponto de investigação, não prova de disponibilidade nesta instalação.
3. **Escritas diretas existentes:** `EntidadeRepository.GuardarAsync`, `ContactoRepository.GuardarAsync`, `CrmRepository.CriarAsync/GuardarEObterAsync` e `ComunicacaoManualRepository.CriarAtividadeAsync` usam EF/SaveChanges. `ContactSyncRepository.ConfirmImportSessionAsync` executa INSERT/UPDATE em `entities`; gera KeyId a partir de MAX, EntityGuid/SyncGuid, e contém `EntityType = 1`. `GarantirEsquemaAsync` executa CREATE TABLE. Nada disto certifica preservação das invariantes XD. Não reutilizar essas escritas no produto.

O catálogo `entitytypes` é lido dinamicamente porque os tipos variam entre instalações, enquanto a importação assume tipo 1. É dívida concreta. A nova ligação exige seleção explícita do tipo de cliente validado na instalação.

### Reutilizar e não duplicar

Reutilizar estrutura em camadas, Serilog, convenção ProblemDetails, conhecimento dos mapeamentos, queries mínimas, testes de normalização e transportes SMTP/uSendit. Adaptar componentes Angular adequados; a navegação atual de campanhas/menu/consumíveis não serve como UX de gabinete.

Continuam no XD: emissão fiscal, numeração/séries, impostos, certificação, retificações, recibos, saldos contabilísticos e documentos originais. O preço previsto de uma sessão não calcula nem substitui o total fiscal. Não copiar CRM indiscriminadamente, credenciais de utilizadores, artigos completos ou documentos fiscais para PostgreSQL.

### Dívida técnica e verificação

- Autenticação de backoffice própria, SHA-256 de password e fallback predefinido; `RequireLicenseAttribute` autoriza pela licença ativa sem exigir identidade em todos os pedidos. Licenciamento não equivale a autorização de acesso a pacientes.
- Configuração contém valores com formato de credenciais e proteção com segredo no código. Não foram reproduzidos neste documento. Verificar validade, substituir por configuração externa e rodar credenciais que tenham sido utilizadas; não copiar configuração real para o novo produto.
- Produção usa binding HTTP; `UseHttpsRedirection` por si só não instala certificado. Forwarded headers limpam listas de proxies conhecidos: configurar uma fronteira de confiança explícita na nova instalação.
- `AutomacaoComunicacaoBackgroundService` usa PeriodicTimer, intervalo configurável e licença. O registo de comunicações em CRM e o JSON local não são a fila durável pretendida.
- Caminhos de instalação fixos, dados locais e configuração por processo dificultam várias instalações. Scripts de publicação/install são específicos do produto anterior.
- EF InMemory não demonstra exclusão concorrente de horários, transações PostgreSQL ou compatibilidade MySQL real.

Validação realizada nesta análise: `dotnet build Plugin.slnx --no-restore --nologo -m:1 -v minimal` passou com **0 avisos e 0 erros**. Uma primeira tentativa paralela falhou sem diagnóstico; a execução com um worker passou. `dotnet test backend/tests/Plugin.Tests/Plugin.Tests.csproj --no-build --no-restore --nologo -v minimal`: **257 passaram, 4 falharam, 261 total**. As quatro falhas são `LocalJsonStoreTests`, por acesso negado a `C:\PluginXD\Data` neste ambiente restrito; não demonstram falha funcional do armazenamento. Não foram alterados testes para esconder a limitação. Frontend, plugins net48 e integração real não foram validados em execução nesta fase.

## B. Arquitetura proposta

Monólito modular pragmático, uma API e um frontend. Novo projeto independente em `C:\projects\GabineteFlow`, evitando acoplar a operação clínica ao deployment/licença/estado do produto anterior. A reutilização começa por consultas pequenas e verificadas, com proveniência documentada, não por referência a toda a Infrastructure antiga. Um pacote comum só se surgir manutenção partilhada real.

```text
Angular: Hoje | Agenda | Pacientes | Configuração
                    ↓ HTTPS / sessão autenticada
GabineteFlow.Api — endpoints, identidade, autorização, ProblemDetails
                    ↓
GabineteFlow.Application — casos de uso, DTOs, contratos
                    ↓
GabineteFlow.Domain — pacientes, marcações, estados e regras

GabineteFlow.Infrastructure → implementa contratos de Application
  ├─ EF Core / PostgreSQL próprio
  ├─ XdReadAdapter → SELECT MySQL XD (queries verificadas)
  ├─ SMTP / futuro SMS
  └─ BackgroundService → notificações persistidas no PostgreSQL

Application e Domain não dependem de Infrastructure.
Api compõe as implementações por DI.
```

Contratos propostos, ainda não existentes: `IXdIntegrationService` para pesquisa/consulta e capacidades suportadas; `IEmailService` para enviar uma mensagem independente de SMTP; `ISmsService` quando integrado; seleção de canal por um pequeno serviço de notificações. Os DTOs XD são definidos em Application; mapeamentos/nomes de tabelas ficam em Infrastructure. Funcionalidades indisponíveis retornam capacidade explícita, nunca listas vazias fingindo sucesso.

Separar `ClinicDbContext` e acesso XD, connection strings e credenciais. Migrations apenas no PostgreSQL. Começar com alojamento local do backend próximo do XD, PostgreSQL próprio e HTTPS. SaaS futuro pode exigir um conector local de saída autenticado; nunca expor MySQL XD à Internet. Não criar já um segundo serviço.

Escolha inicial de jobs: BackgroundService com fila durável PostgreSQL, porque existem poucos tipos de lembrete e um gabinete. O hosted service fornece o ciclo de execução; a durabilidade é responsabilidade da nossa tabela e protocolo de leases. [Documentação Microsoft](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/host/hosted-services?view=aspnetcore-10.0). Reavaliar Hangfire/Quartz quando a gestão de calendários, filas ou trabalhadores justificar a dependência.

## C. Domínio

| Entidade proposta | Papel e relações |
|---|---|
| Clinic | Identidade do gabinete, timezone e configurações; um registo inicial |
| Patient | Nome e contactos operacionais, notas administrativas, arquivo e preferências; 1:N Appointment |
| Service | Nome, duração/preço padrão, ativo; artigo XD opcional |
| Practitioner | Profissional ativo, apresentação e futura ligação a utilizador; 1:N Appointment |
| Appointment | Paciente, serviço, profissional, início/fim, preço previsto fixado, estado, observações, versão |
| XdConnection | Identidade lógica da empresa/instalação, referência a segredo externo e capacidades |
| ExternalCustomerReference | Paciente ↔ cliente XD validado; estado e data da última leitura |
| ExternalDocumentReference | Identidade do documento XD e snapshot mínimo; nunca as linhas fiscais |
| AppointmentDocumentLink | Associação verificada entre sessão e documento; permite recibo/fatura e documento com várias sessões |
| Notification / NotificationTemplate | Intenção durável de mensagem e template configurável/versionado |
| AuditEntry | Ator, operação, entidade e instante; não é event sourcing |

Não criar `Consultation` separado no MVP: uma Appointment concluída representa a sessão operacional. Um futuro processo clínico será outro módulo.

Estados: `Scheduled`, `Confirmed`, `Completed`, `Cancelled`, `NoShow`; rótulos portugueses na UI. Scheduled pode confirmar, concluir, cancelar ou marcar falta; Confirmed pode concluir, cancelar ou marcar falta. Completed/Cancelled/NoShow são terminais no fluxo normal. Concluir e marcar falta exigem que a sessão já tenha começado. Correções excecionais exigem autorização e motivo auditado. Reagendar uma marcação ativa mantém ID, guarda alteração na auditoria, incrementa versão e invalida lembretes anteriores; para marcação terminal cria-se outra ligada à origem.

Regras: duração positiva, preço não negativo, entidades pertencem ao gabinete e estão ativas. Intervalos `[início,fim)` permitem sessões contíguas. Rejeitar sobreposição de profissional e do próprio paciente; canceladas e faltas não reservam slot. Concluídas preservam ocupação histórica. Impedir conflitos no PostgreSQL, além da validação amigável na aplicação. Restrições de exclusão sobre ranges suportam essa garantia concorrente. [Documentação PostgreSQL](https://www.postgresql.org/docs/current/rangetypes.html).

Guardar instantes em UTC com `timestamptz`; timezone da clínica separado, inicialmente Europe/Lisbon. API exige offset; horários locais inexistentes/ambíguos na mudança da hora exigem resolução explícita. Dashboard calcula dia local convertido para intervalo UTC.

## D. Fluxos principais e UX

1. **Criar paciente:** pesquisar primeiro pacientes locais e clientes XD; selecionar resultado existente ou criar local com nome e contacto. NIF opcional; telefone/email partilhados não autorizam fusão automática. Importação exige leitura real do cliente e unicidade da referência. XD indisponível permite paciente local marcado «Ligação XD pendente», não criar cliente XD às cegas.
2. **Criar marcação:** clicar numa hora, selecionar paciente e serviço; profissional preselecionado; duração/preço vêm do serviço e ficam fixados na marcação. Validar e gravar com auditoria/idempotência. Conflito devolve 409 com mensagem útil. Gravar marcação e intenção de confirmação na mesma transação quando notificações estiverem disponíveis.
3. **Concluir consulta:** abrir marcação, Concluir; verificar estado/versão/data. A sessão aparece no histórico e na tarefa «Por associar à faturação». Conclusão não emite nem prova pagamento.
4. **Associar documento XD:** pesquisar documentos do cliente através de capacidade validada; selecionar, verificar cliente fiscal, instalação e identidade do documento; gravar referência e ligação. Total divergente pede revisão, não alteração fiscal. Anulação posterior no XD atualiza o estado observado. Sem contrato de consulta documental verificado, esta funcionalidade fica indisponível, sem inventar documentos.
5. **Enviar recibo/fatura:** confirmar destinatário e permissão; obter documento original pelo mecanismo XD validado, enviar por email através da fila e registar resultado. Sem PDF/acesso oficial, informar indisponibilidade. Não gerar PDF que imite documento fiscal a partir de valores locais. Reenvio deliberado é uma nova intenção auditada.
6. **Enviar lembrete:** job encontra marcações ativas dentro da janela, verifica preferência/contacto, cria intenção única por marcação/versão/canal/tipo. Antes de enviar, volta a verificar estado e consentimento/preferência atual. Cancelamento/reagendamento invalida pendentes. Mensagens atrasadas além da janela expiram.
7. **Sincronizar cliente:** utilizador pede atualizar ligação; ler cliente XD, comparar com snapshot/fingerprint anterior e campos locais; aplicar mudanças sem conflito e pedir resolução quando ambas as origens mudaram. Guardar checkpoint só após commit local. Escrita XD só entra numa iteração posterior com API validada e estratégia de reconciliação.

No primeiro MVP, paciente e cliente fiscal coincidem por associação explícita. Pagadores familiares/seguros exigem modelo posterior; não fundir crianças/pacientes por NIF do pagador.

### Ecrãs mínimos

**Hoje:** próxima consulta, lista de hoje, contadores de concluídas/cancelamentos/faltas, pacientes recentemente atendidos e tarefas concretas (sem ligação fiscal, envios falhados, conflitos de sincronização). Sem gráficos. «Total do dia» conta todas as marcações do dia local; estados aparecem separados; «Próxima» é a próxima ativa a iniciar, com sessão em curso destacada.

**Agenda:** dia e semana, navegação por data, filtro de profissional; clique num horário abre painel curto. Estados por texto/ícone e cor; teclado e mobile com lista diária. Depois de guardar, feedback imediato e marcação visível. Drag-and-drop e vista mensal não são necessários para a primeira versão.

**Paciente:** cabeçalho/contactos, próximas sessões e timeline única com origem identificada. Eventos de sessão e documentos obtidos no XD ordenados por data e ID estável; mostrar última atualização e indisponibilidade parcial. Documentos emitidos fora da aplicação aparecem através da pesquisa XD do cliente, sem exigir associação a uma consulta. Não inferir pagamento a partir de uma fatura.

### REST API proposta

| Caso de uso | Endpoint |
|---|---|
| Sessão e utilizador atual | POST /api/auth/login, POST /api/auth/logout, GET /api/auth/me |
| Operação de hoje | GET /api/dashboard?date=2026-10-02 |
| Pesquisar/criar paciente | GET /api/patients?query=…&cursor=…; POST /api/patients |
| Ficha/alterar dados administrativos | GET/PATCH /api/patients/{id} |
| Timeline e próximas | GET /api/patients/{id}/timeline; GET /api/appointments?patientId=…&from=…&to=… |
| Importar cliente verificado | POST /api/patients/import-from-xd |
| Associar/atualizar ligação | PUT /api/patients/{id}/xd-reference; POST /api/patients/{id}/xd-refresh |
| Listar/criar/editar marcação | GET/POST /api/appointments; GET/PATCH /api/appointments/{id} |
| Transições explícitas | POST /api/appointments/{id}/confirm, /complete, /cancel, /no-show, /reschedule |
| Configurar serviços/profissionais | GET/POST /api/services e /api/practitioners; PATCH /{id} |
| Descobrir capacidades/cliente/artigo XD | GET /api/integrations/xd/capabilities, /customers, /customers/{id}, /items |
| Documentos, quando comprovados | GET /api/patients/{id}/documents; POST /api/appointments/{id}/document-links |
| Abrir/enviar original | GET /api/documents/{id}/content; POST /api/documents/{id}/email |
| Falhas operacionais e repetição controlada | GET /api/notifications?status=failed; POST /api/notifications/{id}/retry |
| Configurar templates | GET /api/notification-templates; PATCH /api/notification-templates/{id} |

201 para criação com Location; 202 para trabalho enfileirado; 400 validação; 401/403 autenticação/autorização; 404 recurso não acessível; 409 conflito/idempotência; 412 versão obsoleta; 503 dependência temporariamente indisponível. ProblemDetails sem SQL/credenciais. Paginação e limites de datas obrigatórios. Idempotency-Key nos comandos repetíveis; mesma chave com payload diferente devolve conflito. ETag/If-Match nas alterações. ClinicId vem do contexto autorizado, nunca é aceite como autoridade no corpo.

## E. Dados próprios e sincronização

### Tabelas propostas (PostgreSQL)

Todas as entidades de negócio têm UUID, ClinicId, timestamps e versão quando editáveis. Chaves estrangeiras compostas com ClinicId impedem relações entre gabinetes. Começar com uma clínica e resolução fixa pelo servidor; não adicionar gestão multi-tenant complexa.

| Tabela proposta | Dados mínimos / restrições |
|---|---|
| clinics | nome, timezone, configurações operacionais |
| patients | nome, contactos, NIF opcional, notas administrativas curtas, arquivo, preferência de canal; nascimento omitido até existir uso concreto |
| patient_communication_preferences | finalidade/canal, permitido, origem/data e versão do aviso; revogação auditada |
| services | nome, duração, preço decimal/moeda, ativo, referência opcional à conexão/artigo XD |
| practitioners | nome, ativo; user_id opcional |
| appointments | FKs, início/fim UTC, estado, preço previsto, moeda, observações, versão, marcação de origem opcional |
| xd_connections | identidade de instalação/empresa, capacidades, segredo referenciado externamente |
| external_customer_references | paciente, conexão, Id e KeyId XD observados, estado, último sucesso, fingerprint e snapshot administrativo mínimo |
| external_document_references | conexão, ID externo opaco, tipo/número, estado observado, data/total/moeda se necessários e instante de leitura; definição do ID aguarda contrato XD |
| appointment_document_links | appointment_id, document_reference_id, ator/data; par único; sem cópia de linhas fiscais |
| notifications | tipo/canal, paciente/marcação/documento, template/versão, due_at, estado, tentativas, next_attempt_at, lease_until, provider_id, dedupe_key único |
| notification_templates | tipo/canal/idioma, assunto/corpo, variáveis permitidas, ativo e versão |
| sync_checkpoints | conexão/recurso, cursor validado, último sucesso; sem assumir semântica de SyncStamp |
| audit_entries | clinic, ator, ação, recurso, instante e correlation_id; campos alterados, sem corpo de notas/contactos |
| idempotency_records | clinic/ator/operação/chave, hash do pedido, ID/resultado mínimo, expiração |
| tabelas de identidade | utilizadores/roles/sessões sob mecanismo padrão, sem importar passwords XD |

Unicidade da referência externa por clínica/conexão/identidade XD; um paciente tem no máximo uma ligação ativa por conexão. NIF válido normalizado ajuda a sinalizar duplicados, mas nome/telefone/email nunca são chaves universais de pessoa. Confirmar escopo de KeyId na instalação antes de estabelecer restrição externa. O ID interno não depende do ID XD.

Índices: agenda por clinic/profissional/início; histórico por clinic/paciente/início; fila por estado/next_attempt_at; índices de pesquisa administrativa. Checks de fim > início e preço >= 0. Exclusão GiST com btree_gist para profissional e paciente, condicionada aos estados que reservam horário. Migrations versionadas e testadas em PostgreSQL real; não chamar EnsureCreated em produção.

### Fonte de verdade

| Informação | Autoridade |
|---|---|
| Agenda, estados da sessão, notas administrativas, preferências e consentimentos | Plataforma |
| Serviços operacionais, duração e preço previsto | Plataforma; artigo XD é referência |
| Identidade fiscal de cliente ligado, documento, total/impostos/pagamento | XD |
| Contacto operacional escolhido para lembrete | Plataforma; XD pode sugerir atualização |
| Identidade de cliente ainda não ligado | Plataforma, com estado pendente |

### Situações de sincronização

- **Cliente criado no XD:** descoberta paginada sob pedido; importação selecionada, não importar toda a carteira como pacientes.
- **Paciente criado localmente:** operar imediatamente; pesquisar e associar cliente existente; criação no XD continua manual até API suportada. Evitar prometer sincronização bidirecional nesta fase.
- **Dados diferentes:** comparação a três versões quando aplicável (último snapshot XD, XD atual, valor local). Campos fiscais refletem XD; contacto operacional local não é sobrescrito silenciosamente. Resolver conflitos explicitamente, por campo.
- **Cliente inativo/eliminado:** manter referência/histórico e marcar não disponível; não apagar paciente nem recriar cliente. Distinguir ausência, inatividade e falha de acesso.
- **XD indisponível:** agenda e dados locais continuam disponíveis; informação externa fica identificada como desatualizada. Operações que exigem validação externa falham de forma recuperável; não guardam referência não verificada.
- **Documento emitido externamente:** consultar documentos pelo cliente/intervalo e deduplicar pela identidade externa estável. Leitura periódica só depois de conhecer filtro/cursor suportado e impacto.
- **Reinício/falha parcial:** checkpoint e alterações locais na mesma transação; reprocessar páginas com upsert e índices únicos; nunca checkpoint antes do commit. Sem transação distribuída PostgreSQL/XD.

Leitura síncrona para pesquisa e associação explícita; atualização assíncrona das referências já utilizadas. Não tratar `SyncStamp` como change feed garantido: validar precisão, timezone, cobertura de alterações e eliminação. Sem garantias, reler conjunto limitado de referências e reconciliar periodicamente.

Retries limitados com backoff/jitter apenas para falhas transitórias; não repetir erro de validação/permissão. Timeout curto por chamada e isolamento para não bloquear a agenda. AuditEntry para associação, resolução, mudança de estado e reenvio; logs com IDs internos/operação/duração/resultado/correlation_id, sem NIF, email, telefone ou payload clínico.

### Entrega de mensagens

Notification funciona como outbox: criar junto da alteração de agenda na transação PostgreSQL. Worker reclama lote com lease e locking; outro worker não envia a mesma intenção enquanto lease válido. Revalidar versão/preferência antes do envio; mensagens de consulta cancelada ficam Cancelled/Superseded. Estado proposto: Pending, Processing, Sent, Failed, Unknown, Cancelled, Expired. `Sent` significa aceite pelo transporte; entrega ao destinatário só com comprovativo do fornecedor.

Falha entre envio e gravação do sucesso é ambígua. SMTP não garante exactly-once: marcar Unknown/reconciliar, em vez de reenviar automaticamente e prometer ausência absoluta de duplicados. Usar idempotência do fornecedor quando documentada. Worker deve funcionar com a aplicação fechada no browser; instalar backend como serviço sempre ativo. Não reutilizar logging de mensagens em `crm_history`.

## F. Backlog implementável e valor comercial

Cada linha constitui uma entrega verificável; avançar após demonstrar o resultado da anterior.

| ID | Prioridade | Trabalho | Critério de aceitação |
|---|---|---|---|
| 01 | P0 | Criar solução independente, configuração e PostgreSQL | build, health local e migrations separadas do XD |
| 02 | P0 | Autenticação, papéis e sessão HTTPS | anónimo sem acesso; receção/profissional/admin testados |
| 03 | P0 | Adaptador de leitura de cliente XD | pesquisa paginada, timeout, 404/inativo/indisponível distintos; SELECT-only real |
| 04 | P0 | Paciente local e importação/ligação XD | criação sem duplicar referência; sobrevivência a reinício |
| 05 | P0 | Serviços configuráveis e profissional | configurar sem hardcode; inativos indisponíveis para novas sessões |
| 06 | P0 | Criar e consultar marcação | persistência, preço/duração fixados, concorrência protegida |
| 07 | P0 | Reagendar e transições | regras de estado, versão e auditoria verificadas |
| 08 | P0 | UI agenda dia/semana | fluxo clicar → paciente → serviço → guardar, teclado e mobile |
| 09 | P0 | Dashboard Hoje | contagens verificadas no timezone e tarefas acionáveis |
| 10 | P0 | Ficha e timeline operacional | próximas/passadas/estados em ordem estável, pesquisa rápida |
| 11 | P0 | Investigar documentos/PDF no XD | contrato, versão, permissões, identificadores e sandbox comprovados |
| 12 | P0* | Consulta documental e associação | validar cliente/documento, deduplicar e mostrar anulação/indisponibilidade |
| 13 | P0 | Email e templates transacionais | configuração sem segredo no repo, preview, confirmação/alteração/cancelamento |
| 14 | P0 | Lembretes duráveis e gestão de falhas | reinício, cancelamento, retries e resultado ambíguo cobertos |
| 15 | P0* | Enviar original de fatura/recibo | documento original validado e envio auditado; sem PDF inventado |
| 16 | P0 | Operação segura | backup/restauro testado, retenção configurada, logs mínimos, instalação como serviço |
| 17 | P0 | Piloto com um gabinete | utilizador completa tarefas reais e mede tempo/dificuldades |
| 18 | P1 | SMS reutilizando uSendit se adequado | contrato verificado, controlo de custos, estado e consentimentos |
| 19 | P1 | Sincronização incremental/conflictos UI | checkpoint comprovado e reconciliação sem perda |
| 20 | P1 | Criar/atualizar cliente por API XD suportada | idempotência e falha ambígua validadas com fornecedor |
| 21 | P1 | Horários/ausências e recorrência | indisponibilidade explícita, sem conflitos |
| 22 | P1 | Indicadores de faltas/ocupação e vários profissionais | métricas com definições úteis e filtros operacionais |
| 23 | P2 | Emissão fiscal via interface autorizada | aceitação do XD, séries/permissões/idempotência comprovadas |
| 24 | P2 | Multi-gabinete/SaaS e conector local | isolamento, identidade e conectividade auditados |
| 25 | P2 | WhatsApp, autoagendamento e pagadores distintos | procura demonstrada e custos operacionais justificados |
| 26 | P2 | Módulo clínico separado | requisitos próprios antes de qualquer implementação |

P0* é necessário para vender a promessa de integração documental completa, mas depende de 11. Se não houver acesso suportado, entregar piloto de agenda/pacientes/email com faturação operada no XD e comunicar essa limitação comercial. Não declarar o MVP completo com botões fiscais sem funcionalidade.

**Base com valor diário:** agenda rápida, pesquisa/ficha de paciente, ligação cliente XD sem duplicação, estados e histórico, emails e visão de pendências. **Diferenciador:** timeline operacional/fiscal e reduzir procura manual entre sistemas. **Premium plausível:** SMS, automações configuráveis, coordenação de vários profissionais, métricas acionáveis e múltiplos gabinetes. O modelo de profissional existe desde o início; permissões/calendários avançados podem ser premium.

**Adiar por falta de valor comprovado:** dashboards genéricos, CRM de marketing completo, chatbot, inventário, pagamentos próprios, app móvel nativa e integração WhatsApp. WhatsApp exige avaliação de adesão dos pacientes, templates, suporte e custo do fornecedor; não acrescentar essa operação ao MVP. Sem estimativas de preços nesta fase.

Validar no piloto: tempo para marcar, tarefas administrativas pendentes ao fim do dia, percentagem de sessões ligadas a documento, sucesso de lembretes e consultas que exigem abrir XD. Não prometer redução de faltas sem medição.

## G. Riscos, segurança e decisões em aberto

| Risco | Evidência / impacto | Opção recomendada |
|---|---|---|
| Escrita direta XD | INSERT/UPDATE/SaveChanges reais; invariantes não comprovadas | bloquear escrita no adaptador novo e usar utilizador SELECT-only |
| Faturação/PDF desconhecidos | nenhum contrato observado | investigação com versão/módulo/SDK e ambiente de teste; capacidades desligadas até validar |
| Variação do esquema | entitytypes dinâmico; consultas de artigos orientadas a restauração | contrato de compatibilidade por instalação e testes de leitura |
| Deduplicação incorreta | contactos/NIF de familiares ou empresas | associação explícita, nunca fusão por telefone/nome |
| Indisponibilidade do PC/XD | launcher atual inicia processo a pedido | backend como serviço; PostgreSQL independente; monitorização e estado degradado |
| Dados sensíveis | nomes/contactos e contexto de atendimento | minimização, controlo de acesso e retenção; notas clínicas fora do MVP |
| Concorrência na agenda | duas rececionistas guardam mesmo horário | restrição PostgreSQL e resposta 409 |
| Mensagem duplicada após crash | operação externa e commit local separados | outbox/lease, dedupe e estado Unknown; não prometer exactly-once SMTP |
| Dependência do legado | caminhos fixos e licenciamento de módulos | deployment/configuração próprios; reutilização limitada |

Autenticação proposta: ASP.NET Core Identity com contas próprias e cookies HttpOnly/Secure, antiforgery para mutações e frontend/API na mesma origem; sem autorregisto público no MVP. Papéis Admin, Reception e Practitioner, com políticas testadas em cada endpoint. Profissional não obtém poderes de administração por ter licença. Rate limiting no login e expiração/revogação de sessão. Segredos de integração acessíveis apenas no servidor, nunca DTOs do browser.

HTTPS com certificado e proxy autorizado configurados no deployment. Backups PostgreSQL cifrados, fora do disco de produção, com ensaio de restauro e responsáveis definidos. Metas iniciais propostas para piloto: RPO 24h e RTO 4h, sujeitas à operação do gabinete; alertar se backup falhar. Backup próprio do XD continua a cargo do respetivo processo e deve ser coordenado, não alterado pela plataforma.

Retenção deve ser configurada antes de dados reais: proposta técnica inicial de logs 30 dias, idempotência 7 dias, conteúdo transitório de mensagem removido após processamento/janela de suporte; auditoria e histórico administrativo com prazo acordado por finalidade. Não assumir prazo legal único para pacientes/documentos. Fluxos de exportação/retificação/apagamento devem abranger PostgreSQL e fornecedor de mensagens; a aplicação não apaga documentos fiscais XD. Evitar persistir PDF; se inevitável para envio, armazenamento cifrado temporário com expiração. Esta é proposta técnica, não parecer jurídico.

Preparação SaaS: ClinicId em dados/índices/jobs/auditoria, configuração por conexão, relógio e timezone explícitos, segredos externos e nenhuma variável estática com estado de cliente. Filtragem e FKs verificadas em testes. Antes de partilhar BD entre clientes, rever autorização, isolamento de queries/background jobs, backups e eventual RLS; ClinicId isoladamente não constitui isolamento seguro.

Questões XD que o código não resolve: produto/edição/versão em produção; direitos de integração/leitura; existência e contrato do SDK para documentos/clientes; identificação única de documento entre empresas/séries/exercícios; acesso a PDF, recibos e estados; teste em cópia anonimizada; semântica de SyncStamp. Alternativas: leitura SQL autorizada e versionada, API/SDK suportado, ou fluxo manual no XD. Recomendo leitura controlada agora, API oficial para escrita depois. Nenhuma dessas questões impede agenda/paciente local.

## H. Primeira vertical slice

**Resultado:** utilizador autenticado cria paciente local ou importa cliente XD verificado, configura serviço/profissional, cria marcação no PostgreSQL e volta a consultá-la pela API. XD indisponível não impede ler a marcação local.

Entrega pequena: quatro projetos, migrations iniciais, login, um serviço de pacientes, um de agenda, adaptador XD read-only com consulta de cliente real e endpoints mínimos. Sem templates fictícios de fatura, provider mock em produção ou migração do legado. UI operacional completa vem depois; esta slice valida primeiro a API conforme solicitado.

Sequência de demonstração:

1. Aplicar migrations a PostgreSQL de desenvolvimento e criar conta inicial por procedimento de setup sem password embutida.
2. Autenticar; criar serviço e profissional configuráveis.
3. Criar paciente local; opcionalmente pesquisar/importar cliente XD de teste com credencial SELECT-only.
4. POST marcação com offset explícito e Idempotency-Key; obter 201/Location.
5. GET por ID e por intervalo; verificar nome, serviço, horário/preço e estado da ligação XD.
6. Reiniciar API; consultar o mesmo ID, provando persistência.
7. Criar simultaneamente outra marcação sobreposta: uma ganha, outra recebe 409; horários contíguos são aceites.
8. Tornar XD indisponível em teste: agenda continua; enriquecimento indica indisponibilidade sem apagar referência.

Testes relevantes: duração/valores inválidos, dados de gabinete errado, referência externa repetida, cliente inativo/inexistente, importação concorrente, horário concorrente em PostgreSQL real, repetição de Idempotency-Key, mesma chave com payload distinto, versão obsoleta e falha de acesso XD. Testes com doubles apenas para falhas determinísticas; ensaio de integração real obrigatório antes de declarar compatibilidade XD.

Critério de conclusão: build e testes novos passam, migrations aplicadas em PostgreSQL real, curl/HTTP de demonstração reproduzível e resultado do ensaio XD documentado. Se credenciais/instalação não estiverem disponíveis, reportar essa validação como pendente; não substituir acesso real por mock permanente. Depois mostrar a slice e avançar para estados/agenda visual numa entrega seguinte.

## Estado desta entrega

Concluídos o inventário técnico, verificação de build/testes existente e plano A–H. Não foi escrito código da aplicação nova, criado esquema de produção, enviado email/SMS ou alterada a BD XD. A separação entre esta entrega e a primeira slice cumpre o pedido de receber a análise e proposta antes da implementação.
