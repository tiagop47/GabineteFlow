# Guia de UI do frontend (Angular)

Fonte única de verdade para o aspeto e o comportamento da interface. Qualquer ecrã novo ou alterado segue este guia; quando o guia não cobre um caso, decide-se aqui primeiro e só depois no código.

Objetivo de produto: um gabinete deve sentir que o GabineteFlow é **calmo, claro e fiável**. A receção trabalha depressa, com interrupções, muitas vezes num portátil pequeno ou no telemóvel. Consistência não é estética: é a pessoa saber onde está o botão principal em qualquer ecrã.

## 1. Âmbito

As regras seguintes aplicam-se à interface atual. Tokens, componentes e validação vivem no repositório; não são um plano de migração pendente.

## 2. Tailwind CSS v4 e componentes partilhados

Tailwind v4 usa os tokens de `src/tokens.css` e o plugin de `frontend/.postcssrc.json`. As páginas compõem as primitivas de `src/app/shared/ui/`; diálogos, menus e foco usam Angular CDK. Não acrescentar outra biblioteca visual nem variantes locais para controlos repetidos.

`frontend/src/styles.css` e `tailwind.css` fixam a ordem `theme`, `base`, `legacy`, `components`, `utilities`. O preflight está integrado; o CSS global existente fica na camada `legacy`, abaixo dos utilitários. Não alterar a ordem nem apagar essa camada sem rever os percursos visuais.

A fonte Inter é servida localmente por `@fontsource`, sem pedidos ao Google Fonts.

## 3. Tokens (`src/tokens.css`)

Únicos valores permitidos. Nomes semânticos primeiro; a escala de marca existe para casos raros.

```css
@theme {
  --font-sans: "Inter Variable", "Segoe UI", system-ui, sans-serif;

  /* Marca: verde atual (#285548) como 700 */
  --color-brand-50: #f1f6f3;
  --color-brand-100: #dfeae4;
  --color-brand-200: #c0d6ca;
  --color-brand-500: #4a8371;
  --color-brand-600: #346a5a;
  --color-brand-700: #285548;
  --color-brand-800: #1e4339;
  --color-brand-900: #16322b;

  /* Neutros quentes (substituem slate e as variáveis antigas) */
  --color-canvas: #f6f7f1; /* fundo da aplicação */
  --color-surface: #fffefa; /* cartões, painéis */
  --color-subtle: #eef1e8; /* hover, cabeçalhos de tabela */
  --color-line: #e3e7dc; /* bordas de cartões e separadores (decorativas) */
  --color-line-strong: #848f85; /* contorno de controlos: 3,3:1 (WCAG 1.4.11) */
  --color-ink: #243b32; /* texto principal */
  --color-muted: #5b685d; /* texto secundário (AA sobre surface) */

  /* Estados */
  --color-success: #16735a;
  --color-success-soft: #e6f4ee;
  --color-warning: #9a6200;
  --color-warning-soft: #fdf3dc;
  --color-danger: #9e4339;
  --color-danger-soft: #f9e9e6;
  --color-info: #2f5f8a;
  --color-info-soft: #e8f0f7;

  --radius-sm: 6px;
  --radius-md: 10px; /* campos, botões */
  --radius-lg: 14px; /* cartões */

  --shadow-card: 0 1px 2px rgb(36 59 50 / 0.06);
  --shadow-overlay: 0 12px 32px rgb(36 59 50 / 0.18);
}
```

**Tipografia** — só estes tamanhos (classes Tailwind): `text-xs` 12px (legendas, nunca abaixo), `text-sm` 14px (tabelas, ajuda), `text-base` 16px (corpo, campos), `text-lg` 18px (títulos de cartão), `text-xl` 20px, `text-2xl` 24px (título de página no telemóvel), `text-3xl` 30px (título de página). Pesos: 400 texto, 500 rótulos/botões, 600 títulos. Uma só família; números de tabelas e totais com `tabular-nums`.

**Espaçamento** — escala de 4px do Tailwind (`1`=4px … `8`=32px). Padding de cartão `p-6` (desktop) / `p-4` (telemóvel); espaço entre secções `gap-6`; entre campos `gap-4`.

**Proibido nas features:** cores hexadecimais, `font-size` em px, valores arbitrários (`text-[13px]`, `bg-[#64748b]`, `mt-[7px]`), `font-family`, sombras próprias. Se for preciso um valor novo, entra aqui com justificação.

## 4. Layout

**Shell**

- Desktop (≥1024px): barra lateral fixa de 256px, altura total do ecrã, com scroll próprio; cabeçalho superior com seletor de gabinete à esquerda e utilizador à direita.
- Tablet/telemóvel (<1024px): barra superior com logótipo, gabinete e botão de menu; o menu abre como gaveta (CDK overlay) e fecha ao navegar. O conteúdo começa logo abaixo da barra.
- Conteúdo com largura máxima `max-w-7xl`, padding `px-4 md:px-8`, `py-6 md:py-8`.
- A rota inicial é **Hoje** (`/hoje`), com a agenda a um clique; `GET /api/today` alimenta o resumo do dia. Cada navegação coloca o foco em `#main` e anuncia o título da página numa região viva (`aria-live="polite"`).

**Atualidade de Hoje:** leitura manual por «Atualizar» e periódica a cada 60 segundos com a página visível, sem sobrepor pedidos nem substituir dados por esqueletos a cada atualização. «A seguir»/«A decorrer» usam o instante do servidor mais o tempo monotónico decorrido, não a hora civil do navegador. Contagens correspondem à última leitura do servidor, cuja data/hora no fuso do gabinete fica visível. Uma falha transitória conserva o resumo identificado como antigo; mudança de dia avisa e deixa de apresentar a lista anterior como consultas de hoje. Respostas 401/403/404 removem o resumo. Destruição/mudança de sessão ou gabinete cancela leituras e impede respostas antigas; página oculta suspende atualização periódica. Isto não é atualização em tempo real por push.

**Cabeçalho de página** (componente `gf-page-header`, igual em todas as rotas):

- Título (`text-2xl md:text-3xl font-semibold`), uma linha de descrição opcional (`text-muted`), e **uma** ação principal à direita (no telemóvel, abaixo e em largura total).
- Sem "eyebrow" decorativo nem slogans. O título diz o que o ecrã é: "Agenda", "Pacientes", "Caixa", "Relatórios", "Comunicações", "Configuração".
- Separadores (tabs) logo abaixo do cabeçalho quando o ecrã tem secções.

**Grelhas:** formulários em 1 coluna no telemóvel, 2 em `md`; indicadores em 2 colunas no telemóvel, 4 em `lg`. Painéis laterais só em `xl` e sempre com conteúdo útil (não decorativo).

## 5. Componentes (`src/app/shared/ui/`)

Implementação em `frontend/src/app/shared/ui/primitives.ts`, exportação `UI_PRIMITIVES` para componentes standalone. Usa exclusivamente tokens de `src/tokens.css` e Tailwind v4; sem biblioteca, pedidos externos ou CSS por feature. Controlos mantêm semântica HTML nativa. Fonte mínima 12px; foco visível nos controlos.

| Primitiva  | Utilização                                                                                                                                                                                           |
| ---------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Botão/link | `<button gfButton variant="primary">Guardar</button>`; primary, secondary, quiet, danger; type=button por omissão, type=submit explícito em formulários                                              |
| Campo      | `<label>Nome<input gfField required /></label>`; também select/textarea; validação e disabled nativos; fornecer label e aria-invalid/aria-describedby quando aplicável                               |
| Cartão     | `<section gfCard class="p-4">...</section>`; conteúdo e espaçamento compostos com utilitários                                                                                                        |
| Badge      | `<gf-badge tone="success">Ativa</gf-badge>`; neutral, success, warning, danger, info; `gf-status` compõe esta primitiva                                                                              |
| Vazio      | `<gf-empty-state title="Sem registos" description="Escolha outra data." />`                                                                                                                          |
| Alerta     | `<gf-alert tone="danger">Falha ao guardar</gf-alert>`; danger anuncia alert, restantes status                                                                                                        |
| Tabela     | `<table gfTable>` com caption, thead, th scope, tbody; colocar em contentor overflow-x-auto                                                                                                          |
| Grelha     | `<div gfGrid class="grid-cols-2 gap-3">...</div>`; linhas/colunas de calendários dinâmicos podem ser vinculadas pelo template                                                                        |
| Esqueleto  | `<gf-skeleton width="half" />`; `shape` line/block/circle e `width` full/three-quarters/half/quarter; sempre `aria-hidden`, com o ecrã a fornecer `<p class="sr-only" role="status">A carregar.</p>` |

Avisos temporários vivem em `frontend/src/app/shared/ui/toast.ts`: `ToastService.show(mensagem, { tone, actionLabel, action, duration })` e um único `<gf-toast-outlet />` no shell. Confirmam uma ação sem bloquear o ecrã, duram 8 segundos por omissão e anunciam em `role="status"`; a ação opcional serve para anular. Não usar para erros que exigem decisão — esses ficam em `gf-alert` junto ao controlo.

Não inventar variantes locais de cor, tamanho ou sombra. Novas features compõem estas primitivas; alterações de linguagem visual fazem-se aqui e nos tokens. Campos não substituem ReactiveForms/validação de domínio. Tabelas não acrescentam roles ARIA que substituam a semântica nativa. As badges incluem texto para não depender apenas da cor.

`gfButton` dispõe ícone/texto em linha por omissão. Para cartões de ação com vários campos, usar `layout="stack"`: disposição vertical, alinhamento à esquerda e quebra normal, sem competir com as classes de layout do host. O conteúdo continua a precisar de largura limitada/quebra de palavras quando pode conter identificadores ou nomes sem espaços.

## 6. Conteúdo e linguagem

- **Português de Portugal**, frases curtas, tratamento por "você" implícito ("Guarde", "Escolha"). Sem inglês: "Modelos de mensagem" (não "Templates"), "Lembretes de faltas" (não "Anti-No-Show"), "Pré-visualização" (não "Live Mockup").
- Títulos e botões com maiúscula só na primeira palavra ("Nova marcação", não "Nova Marcação").
- Números, moeda, percentagens e datas sempre via `pt-PT`: registar `LOCALE_ID` `pt-PT` e `registerLocaleData(localePt)` no `app.config.ts`; moeda com `currency:'EUR'` → `1 234,50 €`; percentagem `89,7 %`. Datas `18/10/2026`, horas `14:30`, sempre no fuso do gabinete (`core/clinic-time.ts`).
- Estados reais apenas: um módulo bloqueado ou não configurado diz isso e explica como ativar; nunca "ativo", "enviado" ou "sucesso" simulados.
- Erros: o que aconteceu + o que fazer ("Não foi possível guardar: o horário sobrepõe-se a outra marcação. Escolha outra hora.").

## 7. Acessibilidade (mínimo, verificado no E2E com axe)

- Contraste WCAG AA: texto normal ≥ 4.5:1, texto grande e ícones ≥ 3:1. Os pares texto/fundo dos tokens foram medidos (muted 5,1–5,8; estados sobre o fundo suave 4,6–5,8; branco sobre brand-700 8,5). Cores novas só com medição. Verificação automática com `npm run lint:contrast` (`frontend/scripts/contrast-audit.mjs`): recalcula estes pares a partir de `tokens.css` e falha abaixo do mínimo, correndo também no gate `scripts/Validar.ps1`.
- Letra mínima 12px; corpo 16px nos campos (evita zoom automático no iOS). O mesmo script falha qualquer `font-size` abaixo de 12px em `frontend/src`; exceção única e documentada: o talão térmico (`shared/thermal-ticket.ts`), impresso em papel de 80mm, onde 10–11px mantém o ticket dentro da rolagem.
- Foco visível em tudo o que é interativo (`focus-visible:outline-2 outline-offset-2 outline-brand-700`, igual nas primitivas e nos controlos legados; ≥3:1 sobre surface, canvas e subtle, verificado por `npm run lint:contrast`).
- Alvos de toque ≥ 40px no telemóvel.
- Todos os campos com rótulo associado; ícones-botão com `aria-label`; estado nunca só por cor.
- Navegação completa por teclado; diálogos devolvem o foco ao elemento que os abriu e a mudança de rota coloca o foco no conteúdo principal (`#main`) e anuncia o título.

## 8. Responsivo

Breakpoints Tailwind: `sm` 640, `md` 768, `lg` 1024, `xl` 1280. Desenhar primeiro para 390px e 1440px; verificar 1024px (portátil de receção). Tabelas → cartões abaixo de `md`; agenda semanal → vista de dia abaixo de `md`; ação principal sempre visível sem scroll. Tabelas: classe `table-cards` e `data-label` em cada `td` (a célula sem etiqueta é o título da linha). `frontend/e2e/responsive.spec.ts` verifica transbordo e alvos de toque em todas as rotas: acrescentar lá as rotas novas.

## 9. Regras de código Angular

- Componentes standalone, `ChangeDetectionStrategy.OnPush`, signals para estado local; templates sem lógica de formatação (pipes/funções de `core`).
- Estilos de página em classes Tailwind no template; ficheiro `.css` da feature só para o que Tailwind não exprime (ex.: grelha da agenda, impressão térmica) e só com `var(--color-…)`/tokens.
- Ordem de classes automática com `prettier-plugin-tailwindcss` (verificado localmente por Prettier).
- Guarda local (script `npm run lint:ui`): falha se aparecer em `src/app/features/**` um hexadecimal, `font-size: …px`, `font-family` ou valor arbitrário Tailwind `-[`.
- Componentes novos em `shared/ui` exigem: teste unitário, exemplo de uso no topo do ficheiro e entrada na tabela da secção 5.

## 10. Verificação

`npm run format:check`, `npm run lint`, `npm run lint:ui`, `npm run lint:contrast`, `npm run build` e `npm test` são validações locais. `lint:ui` é estrito; não atualizar a baseline para esconder violações. Não há GitHub Actions.

A proteção contra regressões visuais corre localmente sem contentores via `npm run e2e:visual` (`frontend/playwright.visual.config.ts`, API simulada, relógio/fuso fixos, `390`/`1024`/`1440`, estados carregado/vazio/erro/carga, `axe-core` e auditoria de overflow/alvos). Só atualizar baselines com `npm run e2e:visual:update` depois de confirmar que as diferenças são intencionais.

Para E2E funcionais ponta-a-ponta (incluindo `frontend/e2e/responsive.spec.ts`), usar `scripts/E2E-Local.ps1` com stack descartável autorizada; acrescentar rotas novas a `responsive.spec.ts` e à suite visual. Usar só dados sintéticos e ambiente de testes autorizado. Não criar contentores nem executar auxiliares de preparação sem confirmar o seu efeito.

Camadas de CSS (`theme`, `base`, `legacy`, `components`, `utilities`) e preflight seguem a implementação atual. O nome técnico da camada `legacy` não significa que o respetivo CSS possa ser apagado sem revisão visual.

## 11. Checklist de revisão de UI (copiar para cada PR)

- [ ] Usa componentes de `shared/ui`; sem botões/campos/cartões recriados na página.
- [ ] Sem hex, px de letra, `font-family` ou valores arbitrários nas features.
- [ ] Uma ação primária por vista; ações de formulário no rodapé.
- [ ] Estados de carregamento, vazio, erro e sem permissão tratados.
- [ ] Textos em PT-PT, sem inglês; números/moeda/datas em `pt-PT`.
- [ ] Capturas 390px e 1440px anexadas; nada abaixo de 12px; foco visível.
- [ ] axe sem violações novas no E2E.
- [ ] Nenhum estado "ativo/enviado/sucesso" que não seja real.
