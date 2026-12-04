# Artigos e caixa de vendas

Catálogo e POS funcionam com ou sem importação do XD.

## Decisões do utilizador

- **«Finalizar» regista a venda e imprime um talão.** O talão indica que não é fatura. A fatura é emitida à parte (XD ou Portal das Finanças), sem acompanhamento no POS. A GabineteFlow não é software de faturação certificado. A clínica deve confirmar o procedimento com o contabilista. Com o módulo `Invoicing`, segue-se a [faturação certificada](FATURACAO-MOLONI.md).
- **XD:** artigos, famílias e vendas são só de leitura. O POS não lê nem escreve quantidades em stock.
- **Dia fechado.** Um dia de caixa fechado nunca recebe movimentos. Pagamentos de consultas e movimentos manuais recebidos após o fecho entram na caixa do dia seguinte no fuso do gabinete e o aviso indica a data efetiva em PT-PT (por exemplo «Caixa de hoje já fechada: pagamento registado na caixa de amanhã, 21/11.»). Vendas e anulações do POS recebem 409 até um Admin reabrir o dia.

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
- Cancelar uma marcação liquidada com pack devolve uma sessão ao saldo, limpa o indicador de pagamento registado da marcação e grava um movimento `Restore` no histórico da ficha, com a marcação, o autor e o motivo, na mesma transação. Se o paciente já estiver anonimizado, a marcação cancela normalmente sem devolver a sessão ao pack (para não reativar saldo numa ficha anonimizada). A falta mantém a sessão gasta. Repor uma marcação cancelada não volta a consumir automaticamente. A devolução de uma sessão não gera um movimento de caixa.
- Permissões: vender e consultar para Admin e Receção; profissionais ficam bloqueados por omissão. Gerir artigos e anular só para Admin.
- RGPD: a exportação inclui vendas associadas ao paciente. Após anonimização, o nome projetado a partir da ficha é «Paciente anonimizado».

## API

Ver [tipos e JSON da API](API-TIPOS-E-CONSULTAS.md).

| Operação | Endpoint | Acesso |
| --- | --- | --- |
| Listar artigos / famílias | `GET /api/articles`, `GET /api/articles/families` | Admin, Receção |
| Criar / editar artigo | `POST /api/articles`, `PUT /api/articles/{id}` | Admin |
| Ativar ou desativar | `PUT /api/articles/{id}/active` | Admin |
| Criar / editar / desativar família | `POST /api/articles/families`, `PUT/DELETE /api/articles/families/{id}` | Admin |
| Vender (header `Idempotency-Key`) | `POST /api/sales` | Admin, Receção |
| Listar por dia / consultar | `GET /api/sales?date=AAAA-MM-DD`, `GET /api/sales/{id}` | Admin, Receção |
| Consultar pela chave da venda | `GET /api/sales/by-key/{key}` | Admin, Receção |
| Anular | `POST /api/sales/{id}/void` | Admin |
| Movimentos e leituras da caixa | `POST /api/cash-register/movements`, `GET /api/cash-register/summary`, `GET /api/cash-register/reconciliation` | Admin, Receção |
| Abertura | `GET/POST /api/cash-register/opening` | Admin, Receção |
| Fecho e consulta | `POST /api/reports/blind-close`, `GET /api/reports/blind-close/{date}` | Admin, Receção |
| Reabrir fecho | `POST /api/reports/blind-close/{date}/reopen` | Admin |
| Resumo do dia | `GET /api/reports/daily-summary?date=AAAA-MM-DD` | Admin |

### Resumo do dia

`GET /api/reports/daily-summary` responde `no-store` e devolve o dia de caixa pedido (`date` em `AAAA-MM-DD`, ou hoje sem o parâmetro) para o líder: `revenue` separa o dinheiro efetivamente movimentado nesse dia em `articles` (linhas de venda que não são packs), `sessions` (pagamentos de consultas e linhas de venda de packs) e `other` (movimentos avulsos), com `total` sempre igual ao `totalIncome` do resumo de caixa do mesmo dia; `sessions` conta consultas pagas avulso (`individual`) e o saldo diário de sessões de pack (`pack`); `byClient` agrupa os mesmos movimentos por cliente, com um último grupo «Sem cliente» para vendas anónimas. Anulações de venda aparecem como linhas negativas coerentes com o resumo de caixa.

O resumo soma uma sessão por `Consume` e subtrai uma por `Restore` na data de cada movimento, no fuso do gabinete. Um cancelamento no mesmo dia resulta em zero. Se a devolução ocorrer noutro dia, o dia do consumo conserva a sessão e o dia da devolução desconta uma, pelo que a contagem de sessões pode ser negativa. O consumo registado para cancelamentos anteriores à atualização continua a constar no dia original. O valor monetário continua a coincidir com a caixa.

O catálogo e a listagem de vendas têm tetos de 5000 e 1000, respetivamente. `POST /api/sales` devolve 201 na criação, 200 com `Idempotency-Replayed` para repetição da mesma intenção e 409 se a chave for reutilizada com outro cesto.

`GET /api/sales/by-key/{key}` é só de leitura, responde `no-store`, valida a chave como `Idempotency-Key` (1 a 64 caracteres) e devolve 404 quando não existe venda com essa chave no gabinete da sessão. Nunca cria, altera ou anula uma venda, e um 404 não cancela a intenção do cliente.

### Resultado desconhecido

Em timeout ou falha de rede, o estado da venda pode ser desconhecido. Antes de enviar, o POS grava em `sessionStorage`, por utilizador e gabinete, a chave, o método, o ID do cliente e os IDs/quantidades dos artigos. Sem nomes, contactos, notas ou preços. Se não conseguir gravar, não envia.

Enquanto a intenção persistir, o POS bloqueia alterações ao cesto, cliente e método. O utilizador pode **verificar** por chave ou **repetir** com a mesma chave e corpo. Uma venda encontrada fecha a intenção e mostra o talão. Um 404 mantém a intenção. Uma rejeição definitiva da primeira tentativa liberta o cesto para correção. Inclui o `409 SalesCashDayClosed`, devolvido antes de gravar a venda de um dia fechado. Uma recusa numa repetição conserva a intenção anterior até reconciliação.

O POS guarda a referência separadamente do corpo. Se o corpo ficar ilegível, pode verificar a referência recuperada. Só encontrar a venda no gabinete da sessão liberta o POS. Sem referência recuperável, o operador tem de recorrer ao suporte e o POS mantém o bloqueio.

## Importação do XD

Só leitura, em transação `READ ONLY`, sem linhas no log. Ação do Admin: `POST /api/articles/import-xd`, com auditoria e contagens no retorno. Sem XD configurado, o erro é o já usado para XD indisponível, e o resto da caixa continua a funcionar.

Mapeamento XD:

- O catálogo aceita `items.ItemType = 0`. Usa `KeyId`, `Description`, `GroupId`, `RetailPrice1` com IVA e `Tax1` para obter `xconfigtaxes.Tax`. `Discontinued` nulo vale falso. Ignora `NetPrice1`, `TaxInclude`, `AskingPrice` e `StockControl`.
- `itemsgroups` fornece a hierarquia (`Id`, `IdParent`, `ParentOrder`), o nome e a atividade. `IdParent = 0` identifica a raiz. A raiz «Serviços» classifica o artigo como serviço, apenas para o catálogo.

- Idempotente: repetir não duplica nem escreve nada se não houver alterações (`SyncFromXd` devolve se mudou). Usar `Article.FromXd`, `ArticleFamily.FromXd` e `ArticleFamily.MoveTo`.
- Arredondar o preço a 2 casas. Um artigo inválido (sem nome, sem taxa conhecida, preço fora do limite) é ignorado e contado, sem falhar a importação inteira.
- Um artigo que desaparece do XD não é apagado. Fica marcado como descontinuado, para não voltar a ser vendido.
- A leitura usa um snapshot READ ONLY com famílias e artigos; a persistência local é atómica e auditada. Chaves de artigos presentes mas com dados inválidos são preservadas para não serem confundidas com desaparecimentos. Uma descontinuação explícita continua a retirar da venda um artigo já importado, mesmo quando os dados comerciais atuais são inválidos. Tipos XD não suportados ficam fora do catálogo importável.
- Os nomes de artigos não são dados pessoais, mas as mensagens de erro do adaptador seguem as regras já existentes.

## Histórico e clientes

`/vendas/historico` mostra as vendas do dia, permite reimprimir e, ao Admin, anular com motivo. O total do dia não conta as anuladas. No POS, o cliente procura-se ou cria-se sem sair da venda; sem cliente, a venda fica como «Cliente final». A ficha do paciente tem o separador Compras (`GET /api/sales/by-patient/{id}`), com as compras do gabinete atual. A ligação de ficha ao XD segue a [revisão de contactos](XD-VALIDACAO.md#primeira-ligação-e-leitura-de-contactos).

## Fora desta versão

Stock, descontos, alterar o preço na venda, pagamento repartido, emissão de faturas e acompanhamento de faturação.

## Movimentos e abertura de caixa

O resumo usa a data no fuso do gabinete; uma data fornecida inválida devolve 400. Numerário esperado inclui apenas fundos/entradas/despesas/sangrias em Cash; despesas eletrónicas não retiram dinheiro da gaveta. A comparação XD carrega separadamente e uma falha é indisponibilidade, não zero faturado.

Em Relatórios, o dia inicial do fecho, o intervalo inicial de atividade, os atalhos Hoje/Semana/Mês e a hora de impressão usam o mesmo fuso do gabinete, não a data UTC nem o fuso do navegador. Semana começa à segunda-feira e mês no primeiro dia civil local; as transições de horário de verão não deslocam essas datas.

O relatório de atividade apresenta e imprime apenas o resultado carregado para o período selecionado. Ao mudar as datas sem atualizar, a impressão fica indisponível até haver um resultado para esse período. Respostas de pesquisas anteriores são ignoradas.

A abertura sugere o valor contado no último fecho não reaberto. A receção confirma o valor e a data apresentada. O POST exige essa data e devolve `409 CashOpeningDateChanged` se o dia civil do gabinete entretanto mudou. Após falha, `GET /api/cash-register/opening?date=AAAA-MM-DD` consulta o dia confirmado e indica também o dia atual. Mudar de dia limpa o valor e exige nova confirmação. A diferença para a sugestão fica visível. Há uma abertura por gabinete e dia. O fundo manual conta como abertura e um dia fechado recusa a abertura. A abertura é opcional.

Um erro após repetir um movimento cujo resultado era incerto conserva a chave e o corpo da primeira tentativa, incluindo após voltar à página.

O fecho calcula os valores esperados sob o mesmo lock que protege as vendas, os pagamentos de consultas e os movimentos manuais. Nenhum movimento pode ser adicionado a um dia de caixa já fechado: vendas e anulações recebem 409 até à reabertura. Já pagamentos de consultas e movimentos manuais recebidos depois de fechar a caixa de hoje não são recusados nem alteram o dia fechado: são registados na caixa do dia civil seguinte no fuso do gabinete (`CashDate = dia seguinte`), sob `CashDayLock` por ordem crescente de data (se o dia seguinte também estiver fechado, devolvem 409), mantendo a consulta paga e devolvendo um aviso claro em PT-PT (ex.: «Caixa de hoje já fechada: pagamento registado na caixa de amanhã, DD/MM.»). Uma gravação concorrente com o fecho entra nos totais de hoje se concluir primeiro, ou passa para a caixa de amanhã se o fecho concluir primeiro. O pedido repetido com a mesma `Idempotency-Key` e os mesmos dados recupera exatamente o movimento existente, a sua data de caixa e o aviso. A comparação com o XD é feita depois da gravação.

Há um fecho ativo por gabinete/dia. As diferenças só são apresentadas depois de guardar; reabrir exige Admin, motivo e auditoria, conservando a contagem anterior. Os totais eletrónicos são líquidos e podem ser negativos; numerário contado não é negativo.

O fecho recusa uma data posterior ao dia civil atual do gabinete no fuso do gabinete (à hora do fecho, incluindo viradas de dia e mudanças de horário de verão) com 400, antes de gravar fecho ou auditoria: um dia futuro bloquearia as vendas desse dia e, depois de hoje fechado, também os recebimentos e movimentos de hoje. Dias atuais e passados continuam a fechar. A leitura de um dia futuro e a reabertura de um fecho de data futura já gravado mantêm-se, para recuperar de um erro antigo.

O formulário de fecho começa com os três montantes em branco. O operador introduz cada total, incluindo zero quando for o valor contado.

A impressão segue o [contrato dos talões](IMPRESSAO-TALOES.md). Erros de movimentos, vendas e artigos aparecem no diálogo com os valores preservados para correção, sem repetição automática.
