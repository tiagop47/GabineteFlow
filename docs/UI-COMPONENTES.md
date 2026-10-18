# Componentes partilhados

Implementação em `frontend/src/app/shared/ui/primitives.ts`, exportação `UI_PRIMITIVES` para componentes standalone. Usa exclusivamente tokens de `src/tokens.css` e Tailwind v4; sem biblioteca, pedidos externos ou CSS por feature. Controlos mantêm semântica HTML nativa. Fonte mínima 12px; foco visível nos controlos.

| Primitiva | Utilização |
| --- | --- |
| Botão/link | `<button gfButton variant="primary">Guardar</button>`; primary, secondary, quiet, danger; type=button por omissão, type=submit explícito em formulários |
| Campo | `<label>Nome<input gfField required /></label>`; também select/textarea; validação e disabled nativos; fornecer label e aria-invalid/aria-describedby quando aplicável |
| Cartão | `<section gfCard class="p-4">...</section>`; conteúdo e espaçamento compostos com utilitários |
| Badge | `<gf-badge tone="success">Ativa</gf-badge>`; neutral, success, warning, danger, info; `gf-status` compõe esta primitiva |
| Vazio | `<gf-empty-state title="Sem registos" description="Escolha outra data." />` |
| Alerta | `<gf-alert tone="danger">Falha ao guardar</gf-alert>`; danger anuncia alert, restantes status |
| Tabela | `<table gfTable>` com caption, thead, th scope, tbody; colocar em contentor overflow-x-auto |
| Grelha | `<div gfGrid class="grid-cols-2 gap-3">...</div>`; linhas/colunas de calendários dinâmicos podem ser vinculadas pelo template |

Não inventar variantes locais de cor, tamanho ou sombra. Novas features compõem estas primitivas; alterações de linguagem visual fazem-se aqui e nos tokens. Campos não substituem ReactiveForms/validação de domínio. Tabelas não acrescentam roles ARIA que substituam a semântica nativa. As badges incluem texto para não depender apenas da cor.

`gfButton` dispõe ícone/texto em linha por omissão. Para cartões de ação com vários campos, usar `layout="stack"`: disposição vertical, alinhamento à esquerda e quebra normal, sem competir com as classes de layout do host. O conteúdo continua a precisar de largura limitada/quebra de palavras quando pode conter identificadores ou nomes sem espaços.

Agenda é a primeira migração completa: calendário primeiro, tabela de receção abaixo, estatísticas no fim; colunas por funcionário e 24 horas; CSS visual anterior removido. Comunicações/Relatórios/Configuração permanecem para lotes próprios e não foram reescritos nesta fase.

`npm run lint:ui`: referência Fase 0 de 443; após esta migração 344 (menos 99, ~22%). A Agenda não tem cores/tamanhos/fontes fora dos tokens. A dívida existente fica registada por ficheiro/regra em `scripts/ui-lint-baseline.json`: qualquer aumento ou violação num ficheiro novo falha já o comando, sem esperar pela migração global. `--strict` rejeita também a dívida antiga; `--write-baseline` é uma atualização explícita para revisão, não uma ação automática do build.
