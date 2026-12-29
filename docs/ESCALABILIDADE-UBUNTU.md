# Capacidade e escalabilidade no Ubuntu

Avaliação de 29 de dezembro de 2026 sobre `5dd6b1e9` com as correções da [retoma](RETOMA-BACKEND-UBUNTU.md). A decisão é manter o monólito modular e uma API por instalação. Há evidência de integridade sob concorrência e de funcionamento em PostgreSQL 18. A lotação por VPS, a disponibilidade após falha do host e a capacidade com réplicas ainda precisam de ensaios no ambiente de destino.

## Três formas de crescer

| Crescimento | O que já existe | Condição para avançar |
| --- | --- | --- |
| Mais trabalho num gabinete | Teste de 400 operações, paralelismo 32, criação, alteração e cancelamento com recursos partilhados entre dois gabinetes | Medir o pico de leituras e escritas com os limites reais da API, mantendo zero sobreposições e repetições indevidas |
| Mais empresas na VPS | Domínio, base, rede, papéis, chaves e limites por cliente. PostgreSQL, disco e host partilhados | Exercitar dois clientes em simultâneo, incluindo backup de um durante o pico do outro. Recalcular ligações antes do terceiro |
| Mais réplicas da mesma empresa | Concorrência otimista, idempotência e reserva de mensagens no PostgreSQL | Coordenar chaves, limites de pedidos, processos periódicos e pools. Testar alternância entre processos e interrupção durante uma entrega |

O [contrato da instalação](INSTALACAO-EMPRESA-UNICA.md) mantém uma empresa por instalação. O ensaio com muitas organizações na mesma base serve para testar a seletividade das consultas. Não modela o consumo de muitos processos de API. Ver [contrato multi-instância](PLATAFORMA-MULTI-INSTANCIA.md) e [aceitação pendente](ESTADO-PRODUTO.md).

## Limite de ligações

Os [valores do cliente](../deploy/vps/compose.cliente.yaml) e da [plataforma](../deploy/vps/compose.plataforma.yaml) dão um orçamento conservador de 36 ligações por cliente, incluindo Admin, segundo o [manual](../deploy/vps/README.md). A API usa até 3 × 8 para aplicação, comunicações e leituras administrativas, mais 4 para permissões. Reservar ainda 2 × 4 para Admin e cerca de 15 por plataforma para operação. Os pools abrem ligações conforme a procura.

| Clientes | Orçamento com margem | Saldo sobre 100 |
| ---: | ---: | ---: |
| 1 | 51 | 49 |
| 2 | 87 | 13 |
| 3 | 123 | −23 |

Mesmo para um cliente, duplicar a API permite pedir 48 ligações do papel de aplicação e 8 do de permissões. Os limites definidos em [apply_role_limits](../deploy/vps/gf-clientes) são 26 e 6. Pode haver recusa antes de esgotar o servidor. Confirmar no destino os limites efetivos dos papéis, ligações reservadas, sessões de operação e espera por pool. Validar o orçamento ao provisionar ou alterar o número de processos. Aumentar `max_connections` consome recursos adicionais, incluindo memória partilhada, como explica o [PostgreSQL 18](https://www.postgresql.org/docs/18/runtime-config-connection.html).

O papel proprietário merece uma verificação própria. O [Admin](../backend/src/Hosts/GabineteFlow.Admin.Api/AdminDependencyInjection.cs) usa EF e regista uma [fonte de dados para créditos](../backend/src/Modules/Communications/GabineteFlow.Communications/CommunicationsModule.cs). O limite do papel é `DB_POOL_ADMIN + DB_POOL_MIGRATE + 2`. Com os valores de fábrica, 11 cobre os dois pools de 4 usados pelo Admin sozinho. Se o operador aumentar apenas o pool de Admin para 8, o limite passa a 15 perante uma procura potencial de 16, mesmo sem migração. Confirmar no provisionamento que os dois pools cabem em simultâneo e avaliar separadamente a fase de migração. O [teste de operação](../deploy/vps/tests/gf-clientes-test.sh) verifica o valor 11. Acrescentar um caso com valores assimétricos antes de alterar a fórmula.

## Estado entre processos

- **Autenticação.** [DependencyInjection](../backend/src/Hosts/GabineteFlow.Api/DependencyInjection.cs) persiste chaves em ficheiro e valida o selo de segurança em cada pedido. Nas réplicas da mesma instalação, garantir acesso ao mesmo conjunto de chaves e certificado, mantendo isolamento entre clientes. Alternar login, CSRF, revogação e reinício entre processos. Manter a revogação imediata ao otimizar leituras. Ver [ASP.NET Core em vários servidores](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/web-farm?view=aspnetcore-10.0).
- **Pedidos públicos.** [HostingDefaults](../backend/src/Hosts/GabineteFlow.Hosting/HostingDefaults.cs) cria janelas locais. Duas réplicas podem admitir, em conjunto, até dez pedidos de marcação por chave em dez minutos perante um limite local de cinco. Definir o limite agregado onde exista a identidade adequada e testar o HTTP 429 entre réplicas. A cache pública em memória também é local. Verificar a atualização após mudança de disponibilidade.
- **Entregas.** [OutboxProcessor](../backend/src/Modules/Communications/GabineteFlow.Communications/Delivery/OutboxProcessor.cs) reserva uma mensagem de cada vez com `SKIP LOCKED`, processa até dez por ciclo e continua sem pausa quando há trabalho. Um fornecedor lento prolonga cada ciclo. Medir a idade da mensagem pendente mais antiga, entradas, saídas, falhas e reconciliações. Simular queda antes e depois da aceitação pelo fornecedor com um duplo de teste. Exigir ausência de cobranças e envios repetidos. Verificar separadamente aniversários, recuperação e retenção.
- **Interface.** [Angular](../frontend/angular.json) limita o pacote inicial a 700 kB e há rotas carregadas a pedido. [Hoje](../frontend/src/app/features/today/today.ts) atualiza o relógio por segundo e normalmente pede dados por minuto com a página visível. Cem ecrãs ativos representam cerca de 1,67 pedidos/s em média, com possível pico sincronizado. Medir arranque e interação num dispositivo real. Ao regressar ao separador, há uma atualização imediata se não existir pedido em curso e o acesso estiver permitido. Incluir regressos rápidos no ensaio e preservar a atualização após inatividade.

## Ensaio local de leituras concorrentes

O débito aproximou-se de um patamar aos oito pedidos simultâneos. Dobrar a concorrência para 16 acrescentou 5,4% de débito, com aumento de 36,5% no p95 da pesquisa e de 135% no histórico. Os 2 000 pedidos devolveram HTTP 200. O ensaio verifica códigos e tempos, sem validar o conteúdo de cada resposta.

| Pedidos em curso (máximo) | Pedidos/s | Agenda p95 | Pesquisa p95 | Histórico p95 | Caixa p95 |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 13,11 | 150,4 | 145,5 | 72,0 | 51,4 |
| 4 | 55,46 | 126,7 | 178,0 | 61,3 | 43,4 |
| 8 | 66,34 | 212,4 | 279,4 | 139,7 | 105,8 |
| 16 | 69,95 | 332,6 | 381,5 | 327,3 | 257,3 |
| 1 após carga | 18,19 | 87,4 | 119,3 | 51,7 | 47,5 |

Tempos em ms. No patamar de 16, os p99 foram 387,3 / 403,6 / 336,5 / 292,8 ms pela ordem da tabela. A diferença entre o primeiro e o último patamar indica sensibilidade ao aquecimento ou à carga concorrente.

**Método.** Variante temporária de [ProductionVolumeTests](../backend/Tests/Api.Integration.Tests/ProductionVolumeTests.cs) com o mesmo carregamento em PostgreSQL 18. 1 600 000 marcações, 250 000 pacientes, 1 000 000 registos de auditoria, 300 000 movimentos e 73 360 registos de idempotência. Uma sessão autenticada em TestServer, três aquecimentos por fluxo, 400 pedidos por patamar em ciclo fechado com `Parallel.ForEachAsync`, alternando agenda do dia, Silva na primeira página, histórico do mesmo paciente e caixa do dia. Cronómetro desde o início de cada chamada até receber a resposta. P95 e p99 são os valores nas posições 95 e 99 das 100 amostras ordenadas por fluxo.

**Limites.** Ligação de teste com `Maximum Pool Size=8`, servidor com 400 ligações e durabilidade reduzida como no CI. Ryzen 5 3500U, 9,1 GiB de RAM, sem limites de CPU do Compose. A preparação de dados do perf78 decorreu em paralelo num segundo PostgreSQL. Sem navegador, TLS, rede externa ou escritas concorrentes. Repetir com carga independente da latência, dados variados e medição da espera no pool antes de atribuir a causa ou alterar limites. Estes números não permitem converter pedidos/s em utilizadores ou clientes por VPS.

## Agenda diária após o agrupamento

A alteração `ad0ffeed` agrupa os serviços elegíveis no quadro e reutiliza as leituras de profissionais, fuso, horários, vínculos e ocupações. A consulta inclui a maior janela de limpeza necessária. O cálculo final verifica a máquina, a duração, a limpeza e a ocupação do profissional para cada serviço. A pesquisa termina na primeira vaga por profissional e desempata por ID. A pesquisa pública que devolve listas completas mantém a paginação de vagas e o limite de 200.

| Medição do fluxo de dois pedidos | Referência Ubuntu | Após agrupamento |
| --- | ---: | ---: |
| Comandos SQL com duas máquinas | 24 | 18 |
| Mediana HTTP | 179,08 ms | 85,74 ms |
| Mínimo a máximo HTTP | 158,6 a 242,3 ms | 65,6 a 142,1 ms |
| Soma das medianas dos planos SQL | 16,237 ms | 10,375 ms |

Duas execuções de aquecimento e nove amostras por versão na mesma máquina, com as mesmas contagens do [perf78](RETOMA-BACKEND-UBUNTU.md). A redução de 25% nos comandos elimina uma ronda de seis leituras. A mediana HTTP baixou 52,1% nesta comparação. Fluxos sem alteração também aceleraram, incluindo a caixa de 19,28 para 11,77 ms. A variação entre execuções impede atribuir toda a melhoria temporal ao código.

O [teste de regressão](../backend/Tests/Api.Integration.Tests/OnlineBookingTests.cs) verifica seis comandos para a pesquisa de vagas com 1, 2, 8 e 16 máquinas e compara com pesquisas individuais. O [teste de deslocação e limpeza](../backend/Tests/Api.Integration.Tests/BusinessRuleSecurityTests.TeamScheduling.cs) separa operação autónoma, atendimento com intervalo entre gabinetes e limpeza após ocupação. O número de leituras é constante para este lote. O trabalho em memória continua a depender do número de profissionais, máquinas e horários ocupados.

## Diagnóstico anterior ao agrupamento

O [perf78](RETOMA-BACKEND-UBUNTU.md) reproduz os pedidos com um utilizador autenticado e cronometra os planos separadamente. A comparação de duplicados abaixo exige SQL e parâmetros iguais. A ordem é a dos relatórios, a começar em 1.

1. **Agenda diária, 179,08 ms.** O fluxo mede dois pedidos em série, marcações e quadro de equipamentos. Dos 24 comandos, os pares 1/5, 2/6 e 3/7 pertencem a pedidos distintos e incluem validação de sessão. Preservar essa validação. Os pares 13/19, 14/20, 16/22 e 17/23 repetem profissionais, clínica, disponibilidade e vínculos. [EquipmentBoardService](../backend/src/Core/GabineteFlow.Application/Services/EquipmentBoardService.cs) chama `SearchManyAsync` por máquina elegível. A alteração acima agrupa estes dados por pedido. Testar agenda própria, equipa com acesso restrito, data diferente de hoje e mudança de hora. Medir também materialização e serialização antes de atribuir os 179 ms ao SQL.
2. **Pesquisa por Silva.** O plano da contagem usou o índice GIN `IX_Patients_Name_unaccent_trgm` para 3 032 linhas. O plano da página usou `IX_Patients_OrganizationId_Name`, descartou 2 420 linhas e devolveu 11. A contagem consumiu 63,57 ms de execução no plano mediano. Medir termos raros, nomes com acentos, pesquisa numérica e páginas profundas antes de criar índices. Preservar o total, a ordenação por nome e ID e o filtro de organização. O nome frequente também foi o fluxo mais lento sob carga.
3. **Hoje, 81,94 ms.** Os comandos 4 e 14 leem a mesma configuração de marcações. As duas leituras de [packs a expirar](../backend/src/Core/GabineteFlow.Infrastructure/Repositories/TodayQueries.cs) somaram apenas 0,245 ms no conjunto sintético, que não exercita muitos packs. Conservar a contagem exata e a lista dos cinco primeiros. A consulta principal de marcações consumiu 8,807 ms no plano mediano.
4. **Outbox.** A reserva isolada mediu 0,538 ms. Este valor exclui recuperação, fornecedor e confirmação. O [módulo](../backend/src/Modules/Communications/GabineteFlow.Communications/CommunicationsModule.cs) configura 30 s de timeout HTTP. A capacidade de entrega tem de ser medida com latência e falhas do fornecedor, separada do custo de reservar uma linha.

## Manutenção e operação

O [teste de arquitetura do Admin](../backend/Tests/Admin.Tests/Services/AdminControllerArchitectureTests.cs) passou de oito ficheiros selecionados para todos os ficheiros C# em `GabineteFlow.Admin.Core/Services`, incluindo subpastas. Sete dos vinte ficheiros atuais já referem EF ou o contexto do Admin. O teste exige que o conjunto dessas exceções continue explícito e proíbe MySQL em todos os serviços. Um novo ficheiro de prova com uma referência a EF fez o teste falhar no worktree isolado. A verificação é textual, pelo que não substitui a análise semântica de dependências transitivas.

A [sonda interna](../backend/src/Hosts/GabineteFlow.Api/Middleware/InternalReadiness.cs) responde em loopback e dá três segundos à verificação de ligação à base. Um resultado positivo não testa a latência externa, o avanço das filas ou a atualidade dos backups. Complementar com uma verificação externa sintética sem dados pessoais, alarmes de atraso da outbox e idade do último restauro confirmado.

## O que medir para aceitar uma VPS

O [teste de volume](../backend/Tests/Api.Integration.Tests/ProductionVolumeTests.cs) verifica 12 fluxos com dois aquecimentos e 15 medições em série. Usa a maior amostra como p95 e sinaliza valores acima de 500 ms e leituras sequenciais nas tabelas grandes monitorizadas. Passou em 8 min 19 s nesta máquina, sem leituras sequenciais detetadas nessas tabelas. Uma medição lenta basta para o disparar. O [teste de concorrência](../backend/Tests/Api.Integration.Tests/AppointmentStressTests.cs) procura inconsistências sob disputa, sem medir uma taxa sustentada de pedidos.

A proposta de aceitação seguinte deve ser calibrada com o pico real de cada cliente. Os cinco minutos de aquecimento, trinta minutos por patamar e pico de 2× são parâmetros de ensaio propostos.

1. Preparar dois clientes sintéticos no Compose da plataforma. Confirmar papéis, isolamento, chaves e separação da rede. Respeitar os limites de 1 CPU e 1 GiB por API. Gerar tráfego de fora da VPS através de Caddy e TLS, com sessões independentes e dados distintos.
2. Aquecer cinco minutos, manter a carga prevista trinta minutos, duplicá-la e regressar ao ponto inicial. Misturar navegação, marcações, alterações com versões antigas, repetição com a mesma chave e consultas públicas. Repetir com backup e com um fornecedor simulado lento. Contabilizar em separado 409/412 previstos e 429.
3. Medir por fluxo p50/p95/p99, pedidos/s, erros inesperados e saturação, seguindo os [quatro sinais do Google SRE](https://sre.google/sre-book/monitoring-distributed-systems/). Registar CPU limitada pelo contentor, memória, pausas de GC, I/O, espera por pool, bloqueios, filas e tempo de recuperação. Usar nomes de rotas e códigos, sem identificadores de pacientes, parâmetros ou segredos. [PlatformTelemetry](../backend/src/Hosts/GabineteFlow.Hosting/PlatformTelemetry.cs) oferece instrumentação. Verificar no destino se há recolha e alertas.
4. Exigir zero acessos cruzados, duplicados, sobreposições e perda de operações confirmadas. Usar provisoriamente p95 de 500 ms para fluxos interativos no pico normal, erro 5xx inferior a 0,1% e filas a regressar à base após o pico. Acordar metas de recuperação e perda máxima de dados antes de declarar disponibilidade.
5. Ensaiar restauro numa VPS isolada com as chaves preservadas e entregas suspensas. Medir do início da falha à primeira operação validada e a idade da última transação recuperada. Verificar também uma atualização interrompida e o regresso à versão compatível. Backup verificado e redundância em tempo real cobrem falhas diferentes.

A lotação operacional é o menor limite entre ligações, CPU, memória, disco, latência e recuperação. Se o limite for de um cliente isolado, medir primeiro a transferência desse cliente para outra VPS. Separar um serviço só quando a medição justificar a operação e a nova fronteira transacional.
