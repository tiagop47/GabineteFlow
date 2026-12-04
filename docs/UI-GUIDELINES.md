# Guia de UI do frontend (Angular)

## 1. Âmbito

Qualquer ecrã novo ou alterado segue este guia. Decidir aqui os casos novos antes de implementar. Manter percursos claros e consistentes para a receção, incluindo portátil e telemóvel.

## 2. Tailwind CSS v4 e componentes partilhados

Tailwind v4 usa os tokens de `src/tokens.css` e o plugin de `frontend/.postcssrc.json`. As páginas compõem as primitivas de `src/app/shared/ui/`; os diálogos usam `<dialog>` nativo e a gaveta usa um `<aside>` com fundo sobreposto. Não acrescentar outra biblioteca visual nem variantes locais para controlos repetidos.

`frontend/src/styles.css` e `tailwind.css` fixam a ordem `theme`, `base`, `legacy`, `components`, `utilities`. O preflight está integrado. A camada `legacy` conserva os estilos de elementos nativos, impressão, acessibilidade e a conversão de tabelas em cartões no telemóvel. Os templates usam primitivas e utilitários para os restantes estilos. Rever os percursos visuais antes de alterar a ordem das camadas.

A fonte Inter é servida localmente por `@fontsource`, sem pedidos ao Google Fonts.

## 3. Tokens (`src/tokens.css`)

[tokens.css](../frontend/src/tokens.css) é a fonte dos valores de `@theme static`, incluindo cor, raio, sombra, escala tipográfica pública e movimento. Usar primeiro nomes semânticos e reservar a escala de marca para casos específicos. Usar os tokens de duração e suavização de movimento, incluindo `--duration-micro`, `--duration-panel` e `--ease-motion`.

**Raios e sombras (páginas públicas Material 3):** além da escala interna (`--radius-sm` 6px, `--radius-md` 10px, `--radius-lg` 14px, `--shadow-card`), as páginas públicas usam `--radius-xl` (20px, cartões de serviços, equipa e novidades), `--radius-2xl` (28px, capa do hero, equipamentos, estabelecimentos e painéis principais), `--shadow-card-hover` (elevação subtil no hover de cartões clicáveis e capa) e `--shadow-bar` (barras fixas/flutuantes). Botões principais e etiquetas de estado usam `rounded-full`. Com `gfButton`, usar `rounded-full!` para prevalecer sobre o raio do botão base. As etiquetas sobre fotografias usam `--shadow-public-pill`. As cinco paletas `public-tone-*` das ilustrações sem fotografia combinam superfícies e cores semânticas existentes.

**Tipografia** — nas áreas internas, só estes tamanhos (classes Tailwind): `text-xs` 12px (legendas, nunca abaixo), `text-sm` 14px (tabelas, ajuda), `text-base` 16px (corpo, campos), `text-lg` 18px (títulos de cartão), `text-xl` 20px, `text-2xl` 24px (título de página no telemóvel), `text-3xl` 30px (título de página). Nas **páginas públicas**, acrescem os tokens fluidos `text-public-display` (`clamp(2.125rem, 3.8vw, 3.375rem)`, H1 do hero) e `text-public-headline` (`clamp(1.625rem, 2.4vw, 2.25rem)`, H2 de secção), além de `text-4xl`/`text-5xl`. Sem *eyebrows* decorativos em maiúsculas. Pesos: 400 texto, 500 rótulos/botões, 600 títulos. Uma só família; números de tabelas, horas e totais com `tabular-nums`.

**Páginas públicas (`/g/:slug`, `/lojas`, `/marcar/:slug`):** linguagem genérica e neutra. Referir o estabelecimento pelo nome e usar «Marcar» nas ações de marcação. Mostrar «Pedido sujeito a confirmação.» uma vez nas secções em que se aplica. A secção de equipamentos mostra uma única nota «Horários estimados, sujeitos a confirmação.». Alvos interativos ≥ 44 px (`min-h-11` / `min-h-12`). Ordem fixa das secções em `/g/:slug`: Hero → (Os meus pedidos) → Serviços → Equipamentos → Equipa → Sobre/Novidades → Contactos e localização → Rodapé; quando o estabelecimento publica equipamentos e tem poucos serviços (`≤ 2`), Equipamentos antecede Serviços.

**Espaçamento** — escala de 4px do Tailwind (`1`=4px … `8`=32px). Padding de cartão `p-6` (desktop) / `p-4` (telemóvel); espaço entre secções `gap-6`; entre campos `gap-4`.

**Proibido nas features:** cores hexadecimais, `font-size` em px, valores arbitrários (`text-[13px]`, `bg-[#64748b]`, `mt-[7px]`), `font-family`, sombras próprias. Se for preciso um valor novo, entra aqui com justificação.

## 4. Layout

**Shell**

Ação principal a um clique no topo da barra lateral: **POS** (`/vendas`, visível com `Finance.Read`), em tom suave para o verde sólido ficar reservado à ação principal de cada página. Menu principal: Hoje, Agenda (ou «A minha agenda»), Máquinas, Clientes e Caixa, conforme capacidades atuais. Abaixo de um separador, três grupos recolhíveis começam fechados e abrem automaticamente ao entrar numa das suas rotas: **Negócio** (Relatórios, Comunicações, Agenda Inteligente, Marcação online), **Catálogo e equipa** (Artigos, Máquinas e equipamentos, Funcionários, Horários) e **Definições** (Gabinetes, Configuração, Módulos, O meu gabinete). `/vendas` e `/vendas/historico` destacam **POS**, não Caixa. Os grupos conservam as condições de visibilidade de cada destino.

- Desktop (≥1024px): barra lateral fixa de 256px com navegação e conta no rodapé. No cabeçalho, o seletor de gabinete fica à esquerda e o papel e fuso ficam à direita.
- Tablet/telemóvel (<1024px): botão de menu e gabinete na barra superior. O logótipo e os destinos ficam na gaveta lateral, com itens de pelo menos 48 px e indicação em pílula do destino ativo. Tocar no botão ou deslizar para a direita a partir dele abre a gaveta. Deslizar para a esquerda dentro da gaveta, tocar em «Fechar menu», tocar fora, premir Escape ou navegar fecha-a. O conteúdo começa abaixo da barra superior. A gaveta, o rodapé, as ações do POS e as notificações respeitam a área segura inferior reportada pelo browser.
- **Precisa de ajuda?** Entrada discreta no rodapé da barra lateral, acima da conta, só com `supportContact` na sessão e papel de líder ou responsável de gabinete (sem botão flutuante). Abre um `gf-dialog` com nome, horário e as ações WhatsApp (`https://wa.me/<dígitos>?text=` com «Olá, preciso de ajuda com o GabineteFlow.», sem dados de clientes nem IDs), «Ligar» (`tel:`) e «Email» (`mailto:`), apenas para os canais configurados. Fecha sozinho quando o contacto deixa de existir na sessão. Aberto a partir da gaveta em ecrã compacto, a gaveta continua visível mas deixa de ser modal (sem `role="dialog"` nem `aria-modal`), para haver um só modal. Sem estados próprios de carregamento ou erro: os dados chegam com a sessão e, sem contacto válido, a entrada não aparece.
- Conteúdo com largura máxima `max-w-7xl`, padding `px-4 md:px-8`, `py-6 md:py-8`.
- A rota inicial é **Hoje** (`/hoje`), com a agenda a um clique; `GET /api/today` alimenta o resumo do dia. Ordem: A seguir, Precisa de si, totais e packs. Num dia sem marcações, quem gere a equipa e a configuração vê primeiro «Primeiros passos» enquanto faltar um serviço ou um profissional ativo; uma falha de leitura não mostra nada e os horários são apresentados como opcionais. Cada navegação coloca o foco em `#main` e anuncia o título da página numa região viva (`aria-live="polite"`).

**Atualidade de Hoje:** leitura manual por «Atualizar» e periódica a cada 60 segundos com a página visível, sem sobrepor pedidos nem substituir dados por esqueletos a cada atualização. «A seguir»/«A decorrer» usam o instante do servidor mais o tempo monotónico decorrido, não a hora civil do navegador. Contagens correspondem à última leitura do servidor, cuja hora no fuso do gabinete fica visível («Atualizado às HH:mm»); a data aparece quando a leitura é de outro dia. Uma falha transitória conserva o resumo identificado como antigo; mudança de dia avisa e deixa de apresentar a lista anterior como consultas de hoje. Respostas 401/403/404 removem o resumo. Destruição/mudança de sessão ou gabinete cancela leituras e impede respostas antigas; página oculta suspende atualização periódica. Isto não é atualização em tempo real por push.

**Atualização da aplicação:** o build de produção grava `DEPLOY_REVISION` no documento carregado (`gf-revision`). A aplicação compara essa revisão com `/health/live`, sem cache, ao abrir, ao recuperar foco/visibilidade e a cada cinco minutos visíveis, sem pedidos sobrepostos. Uma diferença apresenta «Nova versão disponível — Atualizar». Falhas de rede conservam o último aviso confirmado. Atualizar pede primeiro para guardar ou descartar formulários alterados, cestos, contagens de outros dias e movimentos/vendas por resolver, ou aguardar operações de escrita em curso. Builds sem revisão (`development`) e páginas públicas não consultam a revisão. Confirmar o percurso num deploy HTTPS antes da aceitação em produção.

**Cabeçalho de página** (componente `gf-page-header`, igual em todas as rotas):

- Título (`text-2xl md:text-3xl font-semibold`), uma linha de descrição opcional (`text-muted`), e **uma** ação principal à direita (no telemóvel, abaixo e em largura total).
- Sem "eyebrow" decorativo nem slogans. O título diz o que o ecrã é: "Agenda", "Pacientes", "Caixa", "Relatórios", "Comunicações", "Configuração".
- Separadores (tabs) logo abaixo do cabeçalho quando o ecrã tem secções.

**Grelhas:** formulários em 1 coluna no telemóvel, 2 em `md`; indicadores em 2 colunas no telemóvel, 4 em `lg`. Painéis laterais só em `xl` e sempre com conteúdo útil (não decorativo).

## 5. Componentes (`src/app/shared/ui/`)

Implementação em `frontend/src/app/shared/ui/primitives.ts`, exportação `UI_PRIMITIVES` para componentes standalone. Usa exclusivamente tokens de `src/tokens.css` e Tailwind v4; sem biblioteca, pedidos externos ou CSS por feature. Controlos mantêm semântica HTML nativa. Ver requisitos de [acessibilidade](#7-acessibilidade).

| Primitiva | Utilização |
| --- | --- |
| Botão/link | `<button gfButton variant="primary">Guardar</button>`; primary, secondary, quiet, danger; pílula (`rounded-full`, `min-h-11`) por omissão e cartão (`rounded-xl`) em `layout="stack"`; type=button por omissão, type=submit explícito em formulários |
| Campo | `<label>Nome<input gfField required /></label>`; também select/textarea (`rounded-md`, `min-h-11`); validação e disabled nativos; fornecer label e aria-invalid/aria-describedby quando aplicável |
| Palavra-passe | `<gf-password-field><input gfField type="password" /></gf-password-field>` em `password-field.ts`; botão 44×44 px (`aria-label="Mostrar palavra-passe"`, `aria-pressed`) |
| Cartão | `<section gfCard class="p-4">...</section>`; superfície `rounded-xl` composta com utilitários |
| Badge | `<gf-badge tone="success">Ativa</gf-badge>`; neutral, success, warning, danger, info; `gf-status` compõe esta primitiva |
| Vazio | `<gf-empty-state title="Sem registos" description="Escolha outra data." />` |
| Alerta | `<gf-alert tone="danger">Falha ao guardar</gf-alert>`; danger anuncia alert, restantes status |
| Paginação | `<gf-pagination />` em `shared/pagination.ts`: com uma só página mostra apenas o total; os botões aparecem quando há para onde navegar |
| Tabela | `<table gfTable>` com caption, thead, th scope, tbody; colocar em contentor overflow-x-auto |
| Grelha | `<div gfGrid class="grid-cols-2 gap-3">...</div>`; linhas/colunas de calendários dinâmicos podem ser vinculadas pelo template |
| Esqueleto | `<gf-skeleton width="half" />`; `shape` line/block/circle e `width` full/three-quarters/half/quarter; sempre `aria-hidden`, com o ecrã a fornecer `<p class="sr-only" role="status">A carregar.</p>` |
| Gráfico circular (donut) | `<gf-donut [slices]="..." [total]="..." valueFormat="currency" />` em `donut.ts`; SVG `aria-hidden` com cores dos tokens, total central `tabular-nums`, legenda `<dl>` com valor e `%` em `pt-PT` e anel neutro quando o total é 0 |
| Cabeçalho de página | `gf-page-header` em `page-header.ts`. Seguir a secção 4 |
| Aviso temporário | `ToastService` e `gf-toast-outlet` em `toast.ts` |

Avisos temporários vivem em `frontend/src/app/shared/ui/toast.ts`: `ToastService.show(mensagem, { tone, actionLabel, action, duration })` e um único `<gf-toast-outlet />` no shell. Confirmam uma ação sem bloquear o ecrã, duram 8 segundos por omissão e anunciam em `role="status"`; a ação opcional serve para anular. Não usar para erros que exigem decisão — esses ficam em `gf-alert` junto ao controlo.

Não inventar variantes locais de cor, tamanho ou sombra. Novas features compõem estas primitivas; alterações de linguagem visual fazem-se aqui e nos tokens. Campos não substituem ReactiveForms/validação de domínio. Tabelas não acrescentam roles ARIA que substituam a semântica nativa. As badges incluem texto para não depender apenas da cor.

`gfButton` dispõe ícone/texto em linha por omissão. A variante `quiet` em linha usa espaçamento horizontal zero por omissão para alinhar o seu texto com o conteúdo adjacente quando o botão tem a largura do conteúdo. Mantém um alvo de pelo menos 44 × 44 px e o contorno de foco. Para cartões de ação com vários campos, usar `layout="stack"` com disposição vertical, alinhamento à esquerda e quebra normal. O conteúdo continua a precisar de largura limitada e quebra de palavras quando pode conter identificadores ou nomes sem espaços.

## 6. Conteúdo e linguagem

- **Português de Portugal**, frases curtas, tratamento por "você" implícito ("Guarde", "Escolha"). Sem inglês: "Modelos de mensagem" (não "Templates"), "Lembretes de faltas" (não "Anti-No-Show"), "Pré-visualização" (não "Live Mockup").
- Diálogos sem rótulo acima do título. Texto dos campos com peso 400, independente do rótulo; cartões em `rounded-xl`, pílulas só em botões e etiquetas de uma linha, sem cartões dentro de cartões.
- Marca e entrada neutras para qualquer negócio: ícone de agenda, sem cruz nem frases ligadas à saúde. O painel de entrada só refere funções base (agenda, clientes e equipa, vendas e caixa).
- Títulos e botões com maiúscula só na primeira palavra ("Nova marcação", não "Nova Marcação").
- Terminologia genérica (a aplicação serve clínicas, solários e estética): nos textos visíveis, «paciente(s)» → «cliente(s)» e «consulta(s)» → «marcação(ões)» ("Consultas do dia" → "Marcações do dia", "Nova consulta" → "Nova marcação"), com concordância correta ("a consulta" → "a marcação"). Rotas (`/pacientes`), identificadores, nomes de variáveis de template SMS e comentários ficam como estão; o verbo «consultar» não muda. Registos clínicos, documentos de assinatura e comunicações SMS/email têm regras próprias.
- Números, moeda, percentagens e datas sempre via `pt-PT`: registar `LOCALE_ID` `pt-PT` e `registerLocaleData(localePt)` no `app.config.ts`; moeda com `currency:'EUR'` → `1 234,50 €`; percentagem `89,7 %`. Datas `18/10/2026`, horas `14:30`, sempre no fuso do gabinete (`core/clinic-time.ts`).
- Estados reais apenas: um módulo bloqueado ou não configurado diz isso e explica como ativar; nunca "ativo", "enviado" ou "sucesso" simulados.
- Erros: o que aconteceu + o que fazer ("Não foi possível guardar: o horário sobrepõe-se a outra marcação. Escolha outra hora.").

## 7. Acessibilidade

Mínimo obrigatório. `npm run lint:contrast` corre no gate. O `axe-core`, o transbordo e os alvos de toque são verificados pela regressão visual (`npm run e2e:visual`), que **não** corre no gate: executá-la antes de entregar alterações visuais.


- Contraste WCAG AA: texto normal ≥ 4.5:1, texto grande e ícones ≥ 3:1. Os pares texto/fundo dos tokens foram medidos (muted 5,1–5,8; estados sobre o fundo suave 4,6–5,8; branco sobre brand-700 8,5). Cores novas só com medição. Verificação automática com `npm run lint:contrast` (`frontend/scripts/contrast-audit.mjs`): recalcula estes pares a partir de `tokens.css` e falha abaixo do mínimo, correndo também no gate `scripts/Validar.ps1`.
- Letra mínima 12px; corpo 16px nos campos (evita zoom automático no iOS). O mesmo script falha qualquer `font-size` abaixo de 12px em `frontend/src`; exceção única e documentada: o talão térmico (`shared/thermal-ticket.ts`), impresso em papel de 80mm, onde 10–11px mantém o ticket dentro da rolagem.
- Foco visível em tudo o que é interativo (`focus-visible:outline-2 outline-offset-2 outline-brand-700`, igual nas primitivas e nos controlos legados; ≥3:1 sobre surface, canvas e subtle, verificado por `npm run lint:contrast`).
- Alvos de toque ≥ 44px (`min-h-11` / `size-11`; fasquia do produto acima do mínimo de 24×24 px da WCAG 2.2 AA 2.5.8).
- Associar rótulo e erro ao campo. Botões só com ícone precisam de `aria-label`. Mostrar estados com texto.
- Navegação completa por teclado; diálogos devolvem o foco ao elemento que os abriu e a mudança de rota coloca o foco no conteúdo principal (`#main`) e anuncia o título.

## 8. Responsivo

Breakpoints Tailwind: `sm` 640, `md` 768, `lg` 1024, `xl` 1280. Desenhar primeiro para 390px e 1440px; verificar 1024px (portátil de receção). Tabelas → cartões abaixo de `md`; agenda semanal → vista de dia abaixo de `md`; ação principal sempre visível sem scroll. Tabelas: classe `table-cards` e `data-label` em cada `td` (a célula sem etiqueta é o título da linha). `frontend/e2e/responsive.spec.ts` verifica transbordo e alvos de toque em todas as rotas: acrescentar lá as rotas novas.

## 9. Regras de código Angular

- Componentes standalone, `ChangeDetectionStrategy.OnPush`, signals para estado local; templates sem lógica de formatação (pipes/funções de `core`).
- Estilos de página em classes Tailwind no template; ficheiro `.css` da feature só para o que Tailwind não exprime (ex.: grelha da agenda, impressão térmica) e só com `var(--color-…)`/tokens.
- Ordem de classes automática com `prettier-plugin-tailwindcss` (verificado localmente por Prettier).
- `npm run lint:ui` verifica novas ocorrências de hex, `font-size` em píxeis, `font-family` e valores arbitrários em `src/app/{features,layout,shared}`, exceto testes. Verifica também cores hexadecimais em `src/*.css` fora de `tokens.css`. As exceções enumeradas no script são preto/branco de impressão e `#25d366` da ação WhatsApp.
- Componentes novos em `shared/ui` exigem: teste unitário, exemplo de uso no topo do ficheiro e entrada na tabela da secção 5.

## 10. Verificação

Executar as verificações locais de formatação, lint, contraste, build e testes. A [regressão visual e funcional](TESTES.md#frontend-unitários-regressão-visual-e-e2e) abrange rotas novas, estados de carregamento, vazio, erro e falta de permissão. Anexar capturas a 390 e 1440 px à revisão visual. Confirmar foco visível, formatação `pt-PT` (textos, datas e moeda) e ausência de estados «ativo/enviado/sucesso» sem confirmação real. Manter uma ação principal por vista e ações de formulário no rodapé. Conservar as verificações axe e nunca ampliar a baseline de lint para esconder violações.
