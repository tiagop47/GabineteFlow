# Aceitação com a receção — 30 minutos

Sessão prática com **duas rececionistas** numa **instalação de demonstração**, a cobrir um dia real de receção. Quem conduz cronometra e anota; **não ensina nem corrige enquanto a tarefa está a decorrer**. [Índice](README.md) · [Estado do produto](ESTADO-PRODUTO.md).

**Regras da sessão**

- Só dados sintéticos: nunca nomes, telemóveis ou emails de pacientes reais; os clientes de ensino são os «(demo)» do Popular-Demo.
- **Nunca SMS reais**: a sessão não envia mensagens a ninguém ([regras SMS](SMS-REGRAS-PRODUTO.md)). Com envio desligado, o aviso «Sem aviso automático: …» é um resultado esperado, não um erro.
- Um problema encontrado fica anotado para depois; não se corrige código nem configuração durante a sessão.
- Capturas de ecrã apenas com os dados fictícios.

## Preparação (antes, fora dos 30 min)

- [ ] Instalação de demonstração por HTTPS, sem dados reais, com [dados de demonstração](../README.md#dados-de-demonstração) (`scripts/Popular-Demo.ps1`): catálogo, artigos, «Pack 10 sessões», clientes «(demo)» e marcações.
- [ ] Contas prontas: uma de líder (provisionada no [Admin](AUTENTICACAO-ADMIN.md)) e **duas com papel Receção** criadas pelo líder em *Funcionários* ([papéis de gabinete](EQUIPA-E-AGENDA-API.md)); palavra-passe substituída no primeiro acesso ([reposição de conta](RECUPERACAO-CONTA.md)).
- [ ] Caixa do dia aberta: menu **Caixa** → «Abrir caixa».
- [ ] Existe uma marcação de hoje de **«Sessão de tratamento facial»** para **«Maria (demo)»** (o Popular-Demo cria marcações; se não existir esta combinação, criá-la aqui — é a que a tarefa 6 usa).
- [ ] Existe **um pedido online pendente**: enviar um pedido em `/marcar/:slug` com um email de teste que controlem e confirmar «Pedidos · 1» na Agenda. Exige email configurado ([marcação online](MARCACAO-ONLINE.md#experiência-do-cliente)); preparar este passo com antecedência.
- [ ] Cronómetro, esta folha e uma folha de resultados por rececionista.

## Tarefas (≈30 min, pela ordem)

**1 · Marcar — 4 min**
- **Partir de:** **Hoje** → «Abrir agenda».
- **Sucesso:** em Agenda, «Nova marcação» → cliente «Ana (demo)» (pesquisa «Nome, telemóvel ou NIF»), serviço **«Limpeza de pele profunda»**, profissional e «Data e hora» com uma hora ainda por decorrer de hoje → «Guardar marcação»; a marcação aparece na grelha com estado **Agendada**.
- **Observar:** se encontram «Nova marcação» sem ajuda; se percebem a pesquisa de cliente; perguntas sobre duração/preço; cliques em zonas que não fazem nada.

**2 · Reagendar — 3 min**
- **Partir de:** Agenda → clicar na marcação da tarefa 1 → diálogo «Detalhes da marcação».
- **Sucesso:** «Reagendar» → outra hora **de hoje** → «Guardar novo horário» (ou «Confirmar novo horário» se houver aviso de conflito); o detalhe mostra a nova data/hora e a marcação muda de sítio na Agenda.
- **Observar:** se descobrem «Reagendar»; se perguntam por troca de profissional; reação aos conflitos de sobreposição.

**3 · Cancelar com aviso — 3 min**
- **Partir de:** Agenda → outra marcação de **amanhã** de um cliente «(demo)» (não a da tarefa 1, que as tarefas 4 e 5 usam) → «Detalhes da marcação».
- **Sucesso:** «Mais ações» → «Cancelar marcação» → «Confirmar cancelamento»; o estado passa a **Cancelada** e o detalhe apresenta o aviso de notificação ao cliente («Aviso por SMS agendado.» ou, sem envio ativo, «Sem aviso automático: …» com «Ligar …»/«Abrir WhatsApp»).
- **Observar:** se leem o aviso de «O cancelamento não pode ser revertido.»; se entendem que têm de avisar o cliente à mão; hesitação antes de «Confirmar cancelamento».

**4 · Registar chegada — 2 min**
- **Partir de:** **Hoje** → cartão «A seguir» da marcação da tarefa 1.
- **Sucesso:** «Registar chegada»; o botão passa a «Iniciar atendimento» e aparece o distintivo **«Na receção · Chegou»**.
- **Observar:** se chegam ao detalhe a partir de Hoje sem ajuda; se procuram a mesma ação noutro sítio.

**5 · Cobrar na caixa — 4 min**
- **Partir de:** mesmo detalhe (chegada já registada).
- **Sucesso:** «Registar pagamento e emitir talão» → «Método de pagamento: Numerário» → confirmar; aparece **«Pagamento registado · … €»** e, em **Caixa** → «Movimentos do dia», a entrada correspondente.
- **Observar:** se confirmam método e valor antes de submeter; se procuram o talão impresso; perguntas sobre pagamentos parciais (não existem) e sobre o que fazer sem troco.

**6 · Vender pack e usar sessão — 5 min**
- **Partir de:** menu lateral → **POS** (`/vendas`).
- **Sucesso:** «Selecionar» → cliente «Maria (demo)» → artigo **«Pack 10 sessões»** ao cesto → «Finalizar» («Cobrar» na barra móvel) → método de pagamento → **«Confirmar venda»**; depois, na marcação de «Sessão de tratamento facial» da Maria, **«Liquidar com pack (10/10)»** → «Sessão descontada do pack — restam …».
- **Observar:** se percebem que o pack exige cliente antes de entrar no cesto; se encontram «Liquidar com pack» no detalhe; dúvidas sobre quando descontar a sessão.

**7 · Pesquisar cliente pelo telemóvel — 2 min**
- **Partir de:** menu lateral → **Clientes**.
- **Sucesso:** em «Nome, telemóvel ou NIF…» escrever `+351910000002` → resultado «João (demo)» → abrir a ficha do cliente.
- **Observar:** se escrevem só os dígitos e não encontram; se sabem que a pesquisa aceita NIF; velocidade de perceção dos filtros.

**8 · Aprovar pedido online — 3 min**
- **Partir de:** Agenda → botão **«Pedidos · 1»**.
- **Sucesso:** painel «Pedidos de marcação online» → ler o pedido → «Aceitar» → confirmação **«Pedido aceite.»**, painel passa a «Sem pedidos por tratar» e a marcação criada aparece na Agenda.
- **Observar:** se leem o aviso «Confirme o contacto antes de aceitar…»; se tentam telefonar ao cliente antes de aceitar; perplexidade com o prazo de 24 horas.

**9 · Fechar o dia — 3 min**
- **Partir de:** menu lateral → **Caixa** → «Fechar caixa» (abre **Relatórios**).
- **Sucesso:** indicar a data de hoje, preencher «Dinheiro físico contado», «Total líquido TPA / multibanco» e «Total líquido MB WAY» → «Conferir e gerar relatório de fecho» → fecho gerado com «Imprimir relatório de fecho (A4)», sem erros.
- **Observar:** se esperam fechar dentro da Caixa; se reparam no aviso «Isto fecha o dia; para corrigir é preciso o líder reabrir.»; contas erradas.

## Resultados (preencher)

| #  | Tarefa             | Sozinha | Com ajuda | Não conseguiu | Tempo | Notas (hesitação, cliques errados, perguntas) |
| -- | ------------------ | :-----: | :-------: | :-----------: | :---: | --------------------------------------------- |
| 1  | Marcar             |         |           |               |       |                                               |
| 2  | Reagendar          |         |           |               |       |                                               |
| 3  | Cancelar com aviso |         |           |               |       |                                               |
| 4  | Registar chegada   |         |           |               |       |                                               |
| 5  | Cobrar na caixa    |         |           |               |       |                                               |
| 6  | Pack e sessão      |         |           |               |       |                                               |
| 7  | Pesquisar cliente  |         |           |               |       |                                               |
| 8  | Aprovar pedido     |         |           |               |       |                                               |
| 9  | Fechar o dia       |         |           |               |       |                                               |

No fim: total de tarefas **sem ajuda**, dúvidas repetidas pelas duas pessoas e qualquer falha observada. Registar o resultado em [Estado do produto](ESTADO-PRODUTO.md) (aceitação da receção) e abrir correção para cada falha, com a captura e o minuto em que ocorreu. [Contrato visual](UI-GUIDELINES.md).
