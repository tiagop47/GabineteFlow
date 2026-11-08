# Talões por gabinete

Configuração → dados do gabinete contém Formato do talão: 80 mm, 58 mm ou largura personalizada inteira entre 40 e 210 mm. A preferência pertence a `Clinic.TicketWidthMm`, não à organização inteira nem à estação de trabalho; cada gabinete pode usar uma impressora diferente.

`GET /api/workspace` acrescenta `ticketWidthMm`. `PUT /api/workspace` aceita `ticketWidthMm` e `originalTicketWidthMm` para detetar gravações concorrentes mesmo que nome/fuso não mudem. Omissão da nova largura preserva o valor existente, mantendo clientes antigos. A edição mantém a autorização Admin do gabinete e auditoria `Workspace.Updated`; largura inválida devolve 400 e alteração concorrente 409. A constraint PostgreSQL valida o mesmo intervalo. Migration operacional: `20261018171530_ClinicTicketPrinting`, com backfill/default de 80 mm, sem alterar o nome, fuso ou marcações.

O componente partilhado `ThermalTicket` lê o formato atual do gabinete antes de permitir imprimir. Aplica-o a talões de recebimento, resumos de caixa e fechos persistentes de Relatórios. O resumo da Caixa não regista nem substitui um fecho e explicita essa distinção no documento; Relatórios conserva o título de fecho para o resultado já gravado. A altura é medida a partir do conteúdo com a largura, tipografia e margens de impressão, após carregar as fontes; `@page thermal-ticket` recebe largura e altura explícitas em milímetros. O antigo `size: auto` herdava o papel A4 do navegador. Apenas o talão entra na impressão; a configuração temporária de página é removida ao fechar o componente.

Fechar (ou o botão de fechar do diálogo) descarta a pré-visualização sem chamar `window.print`. Não há impressão automática ao abrir. Se não for possível carregar o formato, Fechar continua disponível e Imprimir fica bloqueado para evitar usar um tamanho incorreto.

A impressora/driver deve estar configurada para o rolo correspondente, sem redimensionamento imposto pelo diálogo de impressão. A aplicação define as dimensões do documento; a seleção de impressora, a área física imprimível e o corte automático dependem do equipamento. O talão é comprovativo operacional, não substitui a fatura fiscal.

Verificação: testes de componentes cobrem 58/80/personalizado, altura calculada, erro de configuração e fecho sem impressão. Testes PostgreSQL cobrem persistência, isolamento por gabinete, validação, concorrência e preservação em pedidos antigos. O E2E configura 76 mm pela UI, recarrega, fecha sem imprimir e verifica as dimensões reais do PDF gerado pelo navegador.
