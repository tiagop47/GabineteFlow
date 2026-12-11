# Artigos e caixa de vendas

Catálogo e POS funcionam com ou sem importação do XD.

## Decisões do utilizador

- **«Finalizar» regista a venda e imprime um talão.** O talão indica que não é fatura. A fatura é emitida à parte (XD ou Portal das Finanças), sem acompanhamento no POS. A GabineteFlow não é software de faturação certificado. A clínica deve confirmar o procedimento com o contabilista. Com o módulo `Invoicing`, segue-se a [faturação certificada](FATURACAO-MOLONI.md).
- **XD:** artigos, famílias e vendas são só de leitura. O POS não lê nem escreve quantidades em stock.
- **Dia fechado.** Nunca recebe movimentos; POS/anulações só após reabertura Admin. Recebimentos/manuais após fechar hoje passam ao dia seguinte com aviso. [Locks, datas e repetição](#movimentos-e-abertura-de-caixa).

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
- Cancelar marcação paga por pack: devolver sessão, limpar pagamento e gravar Restore (marcação/ator/motivo) atomicamente; paciente anonimizado: cancelar sem devolver saldo. Falta mantém consumo; repor cancelada não consome automaticamente. Restore não movimenta caixa.
- A chave de liquidação por pack identifica a marcação e a escolha original de pack (automática ou explícita). Repetir devolve os totais do consumo original. Mudar a escolha ou a marcação devolve 409. Para consumos antigos sem estes dados, a repetição devolve os totais atuais do pack e recusa um ID explícito diferente do pack consumido.
- Permissões: vender e consultar para Admin e Receção; profissionais ficam bloqueados por omissão. Gerir artigos e anular só para Admin.
- Venda com pack de sessões: obtém o bloqueio do paciente usado pela anonimização e pelo ajuste de packs (depois do bloqueio do dia de caixa) e só então confirma que a ficha está ativa; uma anonimização concorrente nunca deixa saldo de pack ativo numa ficha anonimizada.
- RGPD: a exportação inclui todas as vendas do paciente nos gabinetes a que o utilizador tem acesso, sem o teto da listagem. Após anonimização, o nome projetado a partir da ficha é «Paciente anonimizado».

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

`GET /api/reports/daily-summary`: líder, no-store, date=AAAA-MM-DD ou hoje. revenue: articles (linhas sem packs), sessions (consultas/linhas de packs), other (avulsos), total=totalIncome do resumo de caixa. sessions: individual (avulso), pack (saldo diário). byClient agrupa os mesmos movimentos por cliente, «Sem cliente» no fim. Anulações: linhas negativas coerentes com caixa.

Sessões de pack: +1 Consume, −1 Restore na data local de cada movimento. Cancelar no mesmo dia dá zero; Restore posterior desconta nesse dia (pode ser negativo), preservando dia original. Cancelamentos anteriores conservam consumo original. Dinheiro continua igual à caixa.

O catálogo e a listagem de vendas têm tetos de 5000 e 1000, respetivamente. `GET /api/sales?date=` lê o dia civil do gabinete (limites à meia-noite local convertidos para UTC, incluindo dias de mudança de hora). `POST /api/sales` devolve 201 na criação, 200 com `Idempotency-Replayed` para repetição da mesma intenção e 409 se a chave for reutilizada com outro cesto.

O fecho de caixa só impede vendas novas. Uma repetição pode recuperar a venda original mesmo quando o fecho é gravado entre a primeira leitura da chave e a obtenção do bloqueio do dia.

`GET /api/sales/by-key/{key}`: leitura no-store, chave válida 1–64 caracteres como Idempotency-Key; 404 sem venda no gabinete da sessão. Nunca escreve; 404 não cancela intenção.

### Resultado desconhecido

Timeout/rede podem deixar venda incerta. Antes de enviar, gravar sessionStorage por utilizador/gabinete: chave, método, ID cliente e IDs/quantidades de artigos; sem nomes/contactos/notas/preços. Falha de gravação impede envio.

Intenção persistente bloqueia cesto/cliente/método. Verificar por chave ou repetir mesma chave/corpo. Encontrada: fechar intenção/mostrar talão; 404: manter. Rejeição definitiva da primeira tentativa liberta cesto (inclui 409 SalesCashDayClosed antes de gravar); recusa de repetição conserva intenção até reconciliar.

Referência guardada separadamente: corpo ilegível ainda permite verificar. Só encontrar venda no gabinete liberta POS; sem referência recuperável, suporte e bloqueio mantido.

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

`/vendas/historico`: vendas do dia/reimpressão, anulação Admin com motivo; total exclui anuladas. POS pesquisa/cria cliente sem sair; sem cliente: «Cliente final». Ficha → Compras (`GET /api/sales/by-patient/{id}`) só gabinete atual. [Vínculo XD](XD-VALIDACAO.md#primeira-ligação-e-leitura-de-contactos).

## Fora desta versão

Stock, descontos, alterar o preço na venda, pagamento repartido, emissão de faturas e acompanhamento de faturação.

## Movimentos e abertura de caixa

O resumo usa a data no fuso do gabinete; uma data fornecida inválida devolve 400. Numerário esperado inclui apenas fundos/entradas/despesas/sangrias em Cash; despesas eletrónicas não retiram dinheiro da gaveta. A comparação XD carrega separadamente e uma falha é indisponibilidade, não zero faturado.

Em Relatórios, o dia inicial do fecho, o intervalo inicial de atividade, os atalhos Hoje/Semana/Mês e a hora de impressão usam o mesmo fuso do gabinete, não a data UTC nem o fuso do navegador. Semana começa à segunda-feira e mês no primeiro dia civil local; as transições de horário de verão não deslocam essas datas.

Atividade apresenta/imprime só resultado do período selecionado. Mudar datas bloqueia impressão até carregar resultado correspondente; ignorar respostas antigas.

Abertura opcional, única por gabinete/dia; sugere contagem do último fecho não reaberto. Receção confirma data/valor. POST exige data; mudança de dia local: 409 CashOpeningDateChanged. Após falha, GET `/api/cash-register/opening?date=AAAA-MM-DD` consulta dia confirmado e indica atual. Trocar dia limpa valor/exige confirmação; mostrar diferença da sugestão. Fundo manual conta como abertura; dia fechado recusa.

Um erro após repetir um movimento cujo resultado era incerto conserva a chave e o corpo da primeira tentativa, incluindo após voltar à página.

Fecho calcula esperado sob o mesmo lock de vendas/pagamentos/manuais. POS/anulações em dia fechado: 409 até reabrir. Recebimentos/manuais após fechar hoje: CashDate=amanhã no fuso, locks CashDayLock por data crescente; se amanhã fechado, 409. Consulta fica paga e resposta avisa «Caixa de hoje já fechada: pagamento registado na caixa de amanhã, DD/MM.». Concorrência com fecho: entra hoje se gravar primeiro, amanhã se fecho primeiro. Mesma Idempotency-Key/dados recupera movimento/data/aviso exatos. Comparação XD após gravar.

Há um fecho ativo por gabinete/dia. As diferenças só são apresentadas depois de guardar; reabrir exige Admin, motivo e auditoria, conservando a contagem anterior. Os totais eletrónicos são líquidos e podem ser negativos; numerário contado não é negativo.

Fecho futuro: 400 antes de fecho/auditoria, comparando dia civil atual do gabinete (inclui viradas/mudança de hora); impedir bloqueio futuro de vendas/recebimentos. Hoje/passado permitidos. Leitura e reabertura de fecho futuro legado mantidas para recuperação.

O formulário de fecho começa com os três montantes em branco. O operador introduz cada total, incluindo zero quando for o valor contado.

A impressão segue o [contrato dos talões](IMPRESSAO-TALOES.md). Erros de movimentos, vendas e artigos aparecem no diálogo com os valores preservados para correção, sem repetição automática.
