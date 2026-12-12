# Aceitação em telemóvel — Android e iPhone

Checklist para **um Android e um iPhone reais**, sobre a mesma [instalação de demonstração](../README.md#dados-de-demonstração) (HTTPS, dados sintéticos). Cada item é executado nos dois aparelhos e assinalado **Passa/Falha** com nota de captura. A instalação da PWA é aceitação aparte ([estado](ESTADO-PRODUTO.md)). [Índice](README.md) · [Guia de UI](UI-GUIDELINES.md).

**Regras:** só dados sintéticos; **nunca SMS reais**; capturas apenas com dados fictícios; uma falha fica registada com captura e não se corrige durante a verificação.

## Checklist

| #  | Item              | Como testar (ecrãs reais)                                                                                                                                                        | Android | iPhone | Captura / nota |
| -- | ----------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :-----: | :----: | -------------- |
| 1  | **Entrar**        | Abrir `/entrar`: «Entrada da equipa» → «Utilizador» e «Palavra-passe» → «Entrar no gabinete». O teclado não cobre o botão e a sessão abre em **Hoje**.                          |         |        |                |
| 2  | **Menu / gaveta** | Barra superior (abaixo de 1024 px) → botão «Abrir menu»: gaveta com destinos (Hoje, Agenda, Clientes, Caixa e grupos *Negócio*, *Catálogo e equipa*, *Definições*), itens ≥48 px, destino ativo em pílula. Fechar por «Fechar menu», toque fora e gesto à esquerda **dentro** da gaveta; abrir por gesto à direita **iniciado no botão**. |         |        |                |
| 3  | **Agenda ≤640 px** | Em **Agenda**: abaixo de 768 px, vista de dia; a 640 px ou menos, barra com pesquisa recolhida (botão de pesquisa) e o resto das opções em **«Mais»**. Sem scroll horizontal; toque numa marcação abre «Detalhes da marcação». |         |        |                |
| 4  | **Marcação online de ponta a ponta** | Em `/marcar/:slug`: serviço (pesquisa «Procurar serviço»; abaixo de 640 px só três serviços e **«Ver todos»**) → «Escolher dia» → vaga («Escolher» → «Horário escolhido» → «Continuar»), com a barra fixa inferior a mostrar a seleção → identificação na Área de cliente por **link de email** (email de teste) → revisão «Rever o meu pedido» com consentimento → **«Enviar pedido de marcação»** → comprovativo «Aguarda confirmação» com referência e «Ver os meus pedidos». |         |        |                |
| 5  | **Área segura e gestos** | Gaveta, rodapé, ações do POS e notificações ficam **acima da barra do sistema** (nada tapado); alvos de toque ≥44 px; os gestos da gaveta não disparam navegação acidental; «Fechar menu» e Escape/toque fora fecham. |         |        |                |
| 6  | **Teclado a tapar campos** | Login, campos de contacto da marcação e escolha de vaga: campo focado sempre visível, ações alcançáveis; após escolher a vaga com teclado, a próxima paragem de Tab é **«Ir para Continuar»**; submeter com o teclado aberto. |         |        |                |
| 7  | **Orientação**    | Rodar para horizontal e voltar em `/marcar/:slug`, Agenda e Caixa: sem cortes, sem scroll horizontal e com ação principal visível; a gaveta continua utilizável.                  |         |        |                |
| 8  | **Rede lenta**    | Throttling lento (3G/4G lento): estados de carregamento visíveis, sem ecrã branco permanente; falha transitória mostra «Tentar novamente» e conserva a última leitura identificada como antiga; repetir a leitura recupera. |         |        |                |

## Resultados (preencher)

| #  | Item                     | Android | iPhone | Captura / nota |
| -- | ------------------------ | :-----: | :----: | -------------- |
| 1  | Entrar                   |         |        |                |
| 2  | Menu / gaveta            |         |        |                |
| 3  | Agenda ≤640 px           |         |        |                |
| 4  | Marcação online          |         |        |                |
| 5  | Área segura e gestos     |         |        |                |
| 6  | Teclado a tapar campos   |         |        |                |
| 7  | Orientação               |         |        |                |
| 8  | Rede lenta               |         |        |                |

No fim: lista de itens falhados por aparelho (com captura e passo exato), itens que exigiram ajuda e qualquer divergência entre Android e iPhone. Registar o resultado em [Estado do produto](ESTADO-PRODUTO.md) (aceitação em telemóvel físico) e abrir correção para cada falha. Percurso público detalhado em [Marcação online](MARCACAO-ONLINE.md#experiência-do-cliente).
