# Artigos e caixa de vendas

Catálogo e POS funcionam com ou sem importação do XD.

## Decisões do utilizador

- **«Finalizar» regista a venda e imprime um talão.** O talão indica que não é fatura. A fatura é emitida à parte (XD ou Portal das Finanças), sem acompanhamento no POS. A GabineteFlow não é software de faturação certificado. A clínica deve confirmar o procedimento com o contabilista.
- **XD:** artigos, famílias e vendas são só de leitura. O POS não lê nem escreve quantidades em stock.

## Regras de negócio (no Domain)

- `Article`: nome, preço **com IVA**, taxa de IVA (0 a 100), produto ou serviço, família e código opcionais. Artigos desativam-se, nunca se apagam.
- Preço 0 significa «sem preço», não «grátis»: o artigo existe, mas não se vende.
- `ArticleFamily`: até 5 níveis, sem ciclos. Só se desativa sem artigos nem subfamílias ativos.
- Criar, mover ou desativar famílias e importar o catálogo XD partilham um bloqueio transacional por gabinete. A árvore é lida e validada depois de obter esse bloqueio, já com as alterações anteriores confirmadas.
- Um artigo ou família vindo do XD só muda pelo XD. A clínica só escolhe se o oferece: importar não reativa um artigo que ela desativou.
- `Sale`: o preço vem sempre do artigo, nunca do pedido. Linhas guardam uma cópia do nome, preço e IVA. Entre 1 e 100 artigos, quantidade de 1 a 999, total até 999 999,99 €.
- A venda, o movimento de caixa e a auditoria gravam-se juntos. Repetir o pedido com a mesma `Idempotency-Key` devolve a venda original, sem novo movimento.
- Anular exige Admin e motivo, uma só vez, e devolve o dinheiro com um movimento próprio. No resumo da caixa e no fecho, esse movimento reduz o recebido nesse método.
- O fecho usa totais líquidos de cartão e MB WAY (recebimentos menos reembolsos), que podem ser negativos quando se devolvem vendas de dias anteriores. Numerário contado continua não negativo; os limites de valor existentes mantêm-se nos dois sentidos para os totais eletrónicos.
- Com o fecho de caixa de hoje feito, não se vende nem anula até um Admin o reabrir.
- Permissões: vender e consultar para Admin e Receção; profissionais ficam bloqueados por omissão. Gerir artigos e anular só para Admin.
- RGPD: as vendas associadas a um paciente entram na exportação. Na anonimização, a venda fica sem nome, porque este vem da ficha.

## API

Corpos e parâmetros usam tipos próprios (`docs/API-TIPOS-E-CONSULTAS.md`): o JSON converte enums, `Guid`, `DateOnly` e números antes da rota.

| Operação                           | Endpoint                                                | Acesso         |
| ---------------------------------- | ------------------------------------------------------- | -------------- |
| Listar artigos / famílias          | `GET /api/articles`, `GET /api/articles/families`       | Admin, Receção |
| Criar / editar artigo              | `POST /api/articles`, `PUT /api/articles/{id}`          | Admin          |
| Ativar ou desativar                | `PUT /api/articles/{id}/active`                         | Admin          |
| Criar / editar / desativar família | `POST`, `PUT`, `DELETE /api/articles/families/{id}`     | Admin          |
| Vender (header `Idempotency-Key`)  | `POST /api/sales`                                       | Admin, Receção |
| Listar por dia / consultar         | `GET /api/sales?date=AAAA-MM-DD`, `GET /api/sales/{id}` | Admin, Receção |
| Consultar pela chave da venda      | `GET /api/sales/by-key/{key}`                           | Admin, Receção |
| Anular                             | `POST /api/sales/{id}/void`                             | Admin          |

`GET /api/sales/by-key/{key}` é só de leitura, responde `no-store`, valida a chave como `Idempotency-Key` (1 a 64 caracteres) e devolve 404 quando não existe venda com essa chave no gabinete da sessão. Nunca cria, altera ou anula uma venda, e um 404 não cancela a intenção do cliente.

### Resultado desconhecido

Em timeout ou falha de rede, o estado da venda pode ser desconhecido. Antes de enviar, o POS grava em `sessionStorage`, por utilizador e gabinete, a chave, o método, o ID do cliente e os IDs/quantidades dos artigos. Sem nomes, contactos, notas ou preços. Se não conseguir gravar, não envia.

Enquanto a intenção persistir, bloquear alterações a carrinho, cliente e método. O utilizador pode **verificar** por chave, **repetir** com a mesma chave e corpo ou **descartar** explicitamente. Uma venda encontrada fecha a intenção e mostra o talão. Um 404 na verificação mantém a intenção e informa o utilizador. Uma rejeição 4xx conhecida do envio, exceto 409, liberta a intenção para corrigir. Sem reenvio automático ou chave nova. Uma entrada ilegível mantém o bloqueio até descarte explícito. O servidor garante idempotência.

## Importação do XD

Só leitura, em transação `READ ONLY`, sem linhas no log. Ação do Admin: `POST /api/articles/import-xd`, com auditoria e contagens no retorno. Sem XD configurado, o erro é o já usado para XD indisponível, e o resto da caixa continua a funcionar.

Esquema confirmado na base de demonstração (versão real do cliente por confirmar):

| Tabela         | Coluna                          | Tipo                        | Uso                                             |
| -------------- | ------------------------------- | --------------------------- | ----------------------------------------------- |
| `items`        | `KeyId`                         | `varchar(25)`               | Chave estável → `Article.XdItemKey`             |
| `items`        | `Description`                   | `varchar(200)`              | Nome                                            |
| `items`        | `GroupId`                       | `int`                       | → `itemsgroups.Id`                              |
| `items`        | `RetailPrice1`                  | `decimal(18,6)`             | Preço com IVA                                   |
| `items`        | `NetPrice1`                     | `decimal(18,6)`             | Sem IVA; não usar                               |
| `items`        | `Tax1`                          | `int`                       | → `xconfigtaxes.Id`                             |
| `items`        | `Discontinued`                  | `tinyint(1)`                | Pode ser `NULL`: tratar como falso              |
| `items`        | `ItemType`                      | `int`                       | Tipo 15 excluído                                |
| `itemsgroups`  | `Id`, `IdParent`, `ParentOrder` | `int`                       | Árvore; `IdParent = 0` é a raiz                 |
| `itemsgroups`  | `Description`                   | `varchar(30)`               | Nome da família                                 |
| `itemsgroups`  | `Inactive`                      | `tinyint(1)`                | Família inativa                                 |
| `xconfigtaxes` | `Id`, `Tax`, `TaxCode`          | `int`, `decimal`, `varchar` | `Tax` é a taxa: 23 em `NOR`, 0 em `ISE`         |

Observações que afetam o mapeamento:

- Usar `RetailPrice1` com IVA, independentemente de `TaxInclude`.
- `ItemType = 15` não tem grupo nem preço e não se sabe o que representa: fica de fora até se confirmar.
- O XD não tem campo próprio de produto ou serviço. Serviço é o artigo cuja família raiz se chama «Serviços»; o resto é produto. Usar a classificação só no catálogo.
- Ignorar `AskingPrice` e `StockControl`.

Regras:

- Idempotente: repetir não duplica nem escreve nada se não houver alterações (`SyncFromXd` devolve se mudou). Usar `Article.FromXd`, `ArticleFamily.FromXd` e `ArticleFamily.MoveTo`.
- Arredondar o preço a 2 casas. Um artigo inválido (sem nome, sem taxa conhecida, preço fora do limite) é ignorado e contado, sem falhar a importação inteira.
- Um artigo que desaparece do XD não é apagado. Fica marcado como descontinuado, para não voltar a ser vendido.
- A leitura usa um snapshot READ ONLY com famílias e artigos; a persistência local é atómica e auditada. Chaves de artigos presentes mas com dados inválidos são preservadas para não serem confundidas com desaparecimentos. Uma descontinuação explícita continua a retirar da venda um artigo já importado, mesmo quando os dados comerciais atuais são inválidos. Tipos XD não suportados ficam fora do catálogo importável.
- Os nomes de artigos não são dados pessoais, mas as mensagens de erro do adaptador seguem as regras já existentes.

## Histórico e clientes

`/vendas/historico` mostra as vendas do dia, permite reimprimir e, ao Admin, anular com motivo. O total do dia não conta as anuladas. No POS, o cliente procura-se ou cria-se sem sair da venda; sem cliente, a venda fica como «Cliente final». A ficha do paciente tem o separador Compras (`GET /api/sales/by-patient/{id}`), com as compras do gabinete atual. A app não cria clientes no XD: com NIF, a importação liga a ficha quando o cliente existir lá; sem NIF, um telefone igual fica por rever.

## Fora desta versão

Stock, descontos, alterar o preço na venda, pagamento repartido, emissão de faturas e acompanhamento de faturação.

## Movimentos e abertura de caixa

O resumo usa a data no fuso do gabinete; uma data fornecida inválida devolve 400. Numerário esperado inclui apenas fundos/entradas/despesas/sangrias em Cash; despesas eletrónicas não retiram dinheiro da gaveta. A comparação XD carrega separadamente e uma falha é indisponibilidade, não zero faturado.

Em Relatórios, o dia inicial do fecho, o intervalo inicial de atividade, os atalhos Hoje/Semana/Mês e a hora de impressão usam o mesmo fuso do gabinete, não a data UTC nem o fuso do navegador. Semana começa à segunda-feira e mês no primeiro dia civil local; as transições de horário de verão não deslocam essas datas.

O relatório de atividade apresenta e imprime apenas o resultado carregado para o período selecionado. Ao mudar as datas sem atualizar, a impressão fica indisponível até haver um resultado para esse período. Respostas de pesquisas anteriores são ignoradas.

A abertura sugere o valor contado no último fecho não reaberto. A receção confirma/corrige; a diferença é guardada e visível. Uma abertura por gabinete/dia; fundo manual conta como abertura para não duplicar. Não abrir dia fechado. Abertura é opcional e não bloqueia vendas/movimentos.

O fecho calcula os valores esperados sob o mesmo lock que protege as vendas, os pagamentos de consultas e os movimentos manuais. Nenhum movimento pode ser adicionado a um dia de caixa já fechado: vendas e anulações recebem 409 até à reabertura. Já pagamentos de consultas e movimentos manuais recebidos depois de fechar a caixa de hoje não são recusados nem alteram o dia fechado: são registados na caixa do dia civil seguinte no fuso do gabinete (`CashDate = dia seguinte`), sob `CashDayLock` por ordem crescente de data (se o dia seguinte também estiver fechado, devolvem 409), mantendo a consulta paga e devolvendo um aviso claro em PT-PT (ex.: «Caixa de hoje já fechada: pagamento registado na caixa de amanhã, DD/MM.»). Uma gravação concorrente com o fecho entra nos totais de hoje se concluir primeiro, ou passa para a caixa de amanhã se o fecho concluir primeiro. O pedido repetido com a mesma `Idempotency-Key` e os mesmos dados recupera exatamente o movimento existente, a sua data de caixa e o aviso. A comparação com o XD é feita depois da gravação.

Há um fecho ativo por gabinete/dia. As diferenças só são apresentadas depois de guardar; reabrir exige Admin, motivo e auditoria, conservando a contagem anterior. Os totais eletrónicos são líquidos e podem ser negativos; numerário contado não é negativo.

O formulário de fecho começa com os três montantes em branco. O operador introduz cada total, incluindo zero quando for o valor contado.

Na Caixa, «Imprimir resumo do dia» abre apenas a pré-visualização dos movimentos e valores esperados: não grava nem substitui o fecho persistente de Relatórios. O documento identifica-se como «Resumo de caixa» e explicita essa distinção. A disponibilidade do fecho continua sujeita às permissões e ao módulo existentes. Erros ao registar movimentos ou vendas e ao guardar artigos aparecem dentro do diálogo da operação, conservando os valores para correção; não implicam repetição automática do pedido.
