# Guia de UI do frontend (Angular)

Fonte única de verdade para o aspeto e o comportamento da interface. Qualquer ecrã novo ou alterado segue este guia; quando o guia não cobre um caso, decide-se aqui primeiro e só depois no código.

Objetivo de produto: um gabinete deve sentir que o GabineteFlow é **calmo, claro e fiável**. A receção trabalha depressa, com interrupções, muitas vezes num portátil pequeno ou no telemóvel. Consistência não é estética: é a pessoa saber onde está o botão principal em qualquer ecrã.

## 1. Diagnóstico (auditoria de 18/10/2026)

Capturas de todas as rotas em 1440×900 e 390×844 com dados locais. Problemas observados, por ordem de impacto:

| Problema | Evidência | Efeito |
|---|---|---|
| Três linguagens visuais diferentes | Agenda/Pacientes/Configuração usam o tema verde "papel"; Comunicações e Relatórios usam paleta slate e títulos pesados; cartões da Agenda e Login usam `Georgia, serif` | Parece software de equipas diferentes; reduz confiança na venda |
| Cores e tamanhos soltos | 8 tokens em `styles.css`, mas `#64748b`, `#0f172a`, `#e2e8f0`… repetidos dezenas de vezes nos CSS das features; mais de 20 tamanhos de letra distintos (`9px` a `0.95rem`) | Cada ecrã evolui sozinho; mudanças de marca impossíveis |
| Letra demasiado pequena | `font-size: 9px/10px/11px` em 69 regras | Falha de legibilidade/acessibilidade, sobretudo em ecrãs de receção |
| Fonte não carregada | `Inter` declarada mas não incluída; cai em Segoe UI/Arial conforme o sistema | Aspeto diferente em cada computador |
| Números em formato inglês | `\| number` sem `LOCALE_ID` → `0.00 €`, `89.7%` | Erro visível para qualquer cliente português |
| Navegação móvel | Em 390px o menu completo (10 entradas) aparece antes do conteúdo | A agenda fica abaixo da dobra no telemóvel |
| Barra lateral curta | Fundo da sidebar termina aos 900px em páginas longas | Defeito visual evidente |
| Estados vazios repetidos | Agenda vazia mostra três mensagens diferentes ao mesmo tempo | Ruído; parece improvisado |
| Linguagem inconsistente | "Templates & Live Mockup", "Anti-No-Show", "Módulo de Relatórios" vs "A sua agenda" | Mistura PT/EN e tons diferentes |
| Ações em sítios diferentes | "Guardar espaço de trabalho" acima dos campos; "Adicionar tipo" sozinho entre secções | O utilizador procura o botão |
| Promessas não verdadeiras | Comunicações mostra "Módulo ativo" e "Enviar teste agora" com envios bloqueados | Risco comercial e de confiança (ver COORDENACAO-AGENTES.md) |

## 2. Decisão técnica: Tailwind CSS v4 + componentes partilhados

**Decisão:** adotar **Tailwind CSS v4** com os tokens deste guia em `@theme`, e um conjunto pequeno de componentes Angular em `src/app/shared/ui/` que todas as páginas usam. Diálogos, menus e foco usam **Angular CDK** (overlay, a11y), sem biblioteca visual.

Porquê:
- **Custo baixo e previsível:** sem licenças nem tema de terceiros para lutar contra; o CSS gerado contém só as classes usadas.
- **Coesão por construção:** com tokens no `@theme`, só existem as cores, tamanhos e espaçamentos aprovados. Uma classe fora da escala nota-se na revisão.
- **Coerente com o resto do produto:** o painel Admin já usa Tailwind; ambos passam a partilhar a mesma paleta.
- **Angular 21 suporta Tailwind v4 oficialmente** (PostCSS), sem alterações ao build.

O que Tailwind **não** resolve sozinho: consistência de comportamento. Por isso a regra é **utilitários para layout dentro da página, componentes para tudo o que se repete** (botão, campo, cartão, tabela, estado vazio). Uma página não reescreve um botão com 15 classes.

Rejeitado:
- **Angular Material / PrimeNG:** aspeto genérico, temas pesados de personalizar, mais peso no bundle; não diferencia o produto.
- **Continuar com CSS por componente sem tokens:** é o que produziu o diagnóstico acima.

### Instalação (fase 0)

```bash
npm install -D tailwindcss @tailwindcss/postcss postcss @fontsource-variable/inter prettier-plugin-tailwindcss
```

`frontend/.postcssrc.json`:

```json
{ "plugins": { "@tailwindcss/postcss": {} } }
```

**Atenção ao preflight:** o reset do Tailwind altera margens de títulos, botões e listas. Enquanto houver CSS antigo, importar sem preflight e ativá-lo quando a última página migrar:

```css
/* src/styles.css — durante a migração */
@layer theme, base, components, utilities;
@import 'tailwindcss/theme.css' layer(theme);
@import 'tailwindcss/utilities.css' layer(utilities);
@import '@fontsource-variable/inter';
@import './tokens.css';
/* No fim da migração: substituir as duas linhas tailwindcss por @import 'tailwindcss'; */
```

Fonte servida pelo próprio site (`@fontsource`), nunca Google Fonts: evita pedidos a terceiros com o IP dos utilizadores (RGPD) e garante o mesmo aspeto em todos os sistemas.

## 3. Tokens (`src/tokens.css`)

Únicos valores permitidos. Nomes semânticos primeiro; a escala de marca existe para casos raros.

```css
@theme {
  --font-sans: 'Inter Variable', 'Segoe UI', system-ui, sans-serif;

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
  --color-canvas: #f6f7f1;   /* fundo da aplicação */
  --color-surface: #fffefa;  /* cartões, painéis */
  --color-subtle: #eef1e8;   /* hover, cabeçalhos de tabela */
  --color-line: #e3e7dc;     /* bordas de cartões e separadores (decorativas) */
  --color-line-strong: #848f85; /* contorno de controlos: 3,3:1 (WCAG 1.4.11) */
  --color-ink: #243b32;      /* texto principal */
  --color-muted: #5b685d;    /* texto secundário (AA sobre surface) */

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
  --radius-md: 10px;  /* campos, botões */
  --radius-lg: 14px;  /* cartões */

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

**Cabeçalho de página** (componente `gf-page-header`, igual em todas as rotas):
- Título (`text-2xl md:text-3xl font-semibold`), uma linha de descrição opcional (`text-muted`), e **uma** ação principal à direita (no telemóvel, abaixo e em largura total).
- Sem "eyebrow" decorativo nem slogans. O título diz o que o ecrã é: "Agenda", "Pacientes", "Caixa", "Relatórios", "Comunicações", "Configuração".
- Separadores (tabs) logo abaixo do cabeçalho quando o ecrã tem secções.

**Grelhas:** formulários em 1 coluna no telemóvel, 2 em `md`; indicadores em 2 colunas no telemóvel, 4 em `lg`. Painéis laterais só em `xl` e sempre com conteúdo útil (não decorativo).

## 5. Componentes (`src/app/shared/ui/`)

Cada componente é standalone, `OnPush`, com inputs tipados e testes de acessibilidade básicos. Lista mínima e regras:

| Componente | Regras |
|---|---|
| `gf-button` | Variantes `primary` (fundo brand-700), `secondary` (contorno), `ghost`, `danger`. Tamanhos `md` (40px de altura) e `sm` (32px). **Uma ação primária por vista.** Estado `loading` com spinner e texto mantido; desativado só com motivo visível. Texto: verbo + objeto ("Guardar alterações", "Nova marcação"). |
| `gf-field` | Borda `line-strong` (a `line` tem 1,24:1 e não identifica o controlo); texto 16px. Rótulo sempre visível acima, ajuda abaixo em `text-sm text-muted`, erro abaixo em `text-danger` com `aria-describedby`. Placeholder é exemplo, nunca rótulo. Obrigatório marcado no rótulo. Envolve `input`, `select`, `textarea`, data e hora. |
| `gf-card` | `bg-surface border border-line rounded-lg shadow-card`; título opcional `text-lg font-semibold`; ações do cartão no rodapé, alinhadas à direita. |
| `gf-form-actions` | Rodapé de formulário: secundária à esquerda da primária, ambas à direita; no telemóvel em coluna, primária em cima. Nunca botões de guardar acima dos campos. |
| `gf-table` | Cabeçalho `text-xs font-medium uppercase text-muted bg-subtle`; linhas de 48px; números e datas alinhados à direita com `tabular-nums`; linha clicável com seta e foco por teclado. Em <768px passa a lista de cartões. Paginação sempre no fundo. |
| `gf-badge` / `gf-status` | Estados de marcação com cor **e** texto (nunca só cor): Agendada (info), Confirmada (brand), Concluída (success), Cancelada (muted), Falta (danger). |
| `gf-tabs` | Sublinhado brand-700 no ativo; rótulos curtos, sem ícones decorativos; acessível por setas (`role="tablist"`). |
| `gf-empty-state` | **Um** por área: ícone, frase curta do que falta e ação para resolver ("Ainda não há serviços. **Criar serviço**"). |
| `gf-skeleton` | Carregamento com a forma do conteúdo; texto "A carregar…" só para leitores de ecrã. Não mostrar "0 registos" enquanto carrega. |
| `gf-alert` | Mensagens na página: info/success/warning/danger com ícone; erros de servidor em linguagem humana com o que fazer a seguir. |
| `gf-toast` | Confirmações de ações concluídas (canto inferior direito, 4s, `aria-live="polite"`). |
| `gf-dialog` | CDK Dialog com foco preso, `Esc` fecha, título obrigatório, ações no rodapé; confirmação destrutiva repete o nome do que se apaga/arquiva. |
| `gf-stat` | Indicador: rótulo `text-sm text-muted`, valor `text-3xl font-semibold tabular-nums`, variação opcional. Sem ícones decorativos coloridos diferentes por cartão. |
| `gf-icon` | Ícones de traço 1.5px, 20px (16px em `sm`); já existe em `shared/icon.ts` — manter e acrescentar lá. |

## 6. Conteúdo e linguagem

- **Português de Portugal**, frases curtas, tratamento por "você" implícito ("Guarde", "Escolha"). Sem inglês: "Modelos de mensagem" (não "Templates"), "Lembretes de faltas" (não "Anti-No-Show"), "Pré-visualização" (não "Live Mockup").
- Títulos e botões com maiúscula só na primeira palavra ("Nova marcação", não "Nova Marcação").
- Números, moeda, percentagens e datas sempre via `pt-PT`: registar `LOCALE_ID` `pt-PT` e `registerLocaleData(localePt)` no `app.config.ts`; moeda com `currency:'EUR'` → `1 234,50 €`; percentagem `89,7 %`. Datas `18/10/2026`, horas `14:30`, sempre no fuso do gabinete (`core/clinic-time.ts`).
- Estados reais apenas: um módulo bloqueado ou não configurado diz isso e explica como ativar; nunca "ativo", "enviado" ou "sucesso" simulados.
- Erros: o que aconteceu + o que fazer ("Não foi possível guardar: o horário sobrepõe-se a outra marcação. Escolha outra hora.").

## 7. Acessibilidade (mínimo, verificado no E2E com axe)

- Contraste WCAG AA: texto normal ≥ 4.5:1, texto grande e ícones ≥ 3:1. Os pares texto/fundo dos tokens foram medidos (muted 5,1–5,8; estados sobre o fundo suave 4,6–5,8; branco sobre brand-700 8,5). Cores novas só com medição.
- Letra mínima 12px; corpo 16px nos campos (evita zoom automático no iOS).
- Foco visível em tudo o que é interativo (`focus-visible:ring-2 ring-brand-500 ring-offset-2`).
- Alvos de toque ≥ 40px no telemóvel.
- Todos os campos com rótulo associado; ícones-botão com `aria-label`; estado nunca só por cor.
- Navegação completa por teclado; diálogos devolvem o foco ao elemento que os abriu.

## 8. Responsivo

Breakpoints Tailwind: `sm` 640, `md` 768, `lg` 1024, `xl` 1280. Desenhar primeiro para 390px e 1440px; verificar 1024px (portátil de receção). Tabelas → cartões abaixo de `md`; agenda semanal → vista de dia abaixo de `md`; ação principal sempre visível sem scroll. Tabelas: classe `table-cards` e `data-label` em cada `td` (a célula sem etiqueta é o título da linha). `frontend/e2e/responsive.spec.ts` verifica transbordo e alvos de toque em todas as rotas: acrescentar lá as rotas novas.

## 9. Regras de código Angular

- Componentes standalone, `ChangeDetectionStrategy.OnPush`, signals para estado local; templates sem lógica de formatação (pipes/funções de `core`).
- Estilos de página em classes Tailwind no template; ficheiro `.css` da feature só para o que Tailwind não exprime (ex.: grelha da agenda, impressão térmica) e só com `var(--color-…)`/tokens.
- Ordem de classes automática com `prettier-plugin-tailwindcss` (já usamos Prettier no CI).
- Guarda no CI (script `npm run lint:ui`): falha se aparecer em `src/app/features/**` um hexadecimal, `font-size: …px`, `font-family` ou valor arbitrário Tailwind `-[`.
- Componentes novos em `shared/ui` exigem: teste unitário, exemplo de uso no topo do ficheiro e entrada na tabela da secção 5.

## 10. Plano de migração

Por fases, cada uma com capturas antes/depois em 390px e 1440px e o E2E verde. Nenhuma fase muda regras de negócio.

0. **Base:** Tailwind sem preflight, `tokens.css`, Inter local, `LOCALE_ID pt-PT`, guarda `lint:ui` (só avisos no início).
1. **Shell e cabeçalho de página:** sidebar de altura total, navegação móvel em gaveta, `gf-page-header` em todas as rotas. Maior ganho visual com menor risco.
2. **Componentes base:** `gf-button`, `gf-field`, `gf-card`, `gf-form-actions`, `gf-empty-state`, `gf-skeleton`, `gf-alert`, `gf-toast`.
3. **Ecrãs por ordem de uso diário:** Agenda → Pacientes/ficha → Caixa → Configuração/Serviços → Funcionários/Horários → Relatórios → Comunicações (esta por último e alinhada com o estado real dos envios).
4. **Fecho:** remover CSS antigo e variáveis duplicadas, ativar preflight, `lint:ui` passa a erro, alinhar o painel Admin à mesma paleta.

**Estado (2026-10-19): fase 4 concluída.**
- **Camadas:** o CSS antigo vive na camada `legacy` (`@layer theme, base, legacy, components, utilities`), abaixo das utilities e acima do reset. Por isso as utilities já não usam `!important` e o CSS de cada componente volta a ter precedência normal.
- **Preflight:** ativo. Em `legacy`, com especificidade zero (`:where`), ficam só o peso dos títulos (600) e o sublinhado dos links de texto, de que os ecrãs dependiam.
- **Tokens:** zero hexadecimais, `px` de letra ou `font-family` nas features. As variáveis antigas (`--green`, `--ink`, `--line`…) foram substituídas pelos tokens e removidas, e `lint:ui` corre em modo estrito.
- **Templates:** sem estilos inline estáticos (só ligações dinâmicas `[style.x]`).
- **Revisão visual:** com `GF_VISUAL_SWEEP=1 GF_SWEEP_LABEL=<nome> python scripts/testes_e2e.py` (capturas de todas as rotas em 1440 e 390 px em `.local/sweep/<nome>`) e `node scripts/compare-sweep.mjs <antes> <depois>` em `frontend/`.

**Coordenação:** o AGY é responsável pela UI; antes de cada fase registar em `COORDENACAO-AGENTES.md` os ficheiros reservados. Não migrar ficheiros reservados por outro agente (ex.: horários, marcação/reagendamento, definições e talão térmico em curso pelo Codex).

## 11. Checklist de revisão de UI (copiar para cada PR)

- [ ] Usa componentes de `shared/ui`; sem botões/campos/cartões recriados na página.
- [ ] Sem hex, px de letra, `font-family` ou valores arbitrários nas features.
- [ ] Uma ação primária por vista; ações de formulário no rodapé.
- [ ] Estados de carregamento, vazio, erro e sem permissão tratados.
- [ ] Textos em PT-PT, sem inglês; números/moeda/datas em `pt-PT`.
- [ ] Capturas 390px e 1440px anexadas; nada abaixo de 12px; foco visível.
- [ ] axe sem violações novas no E2E.
- [ ] Nenhum estado "ativo/enviado/sucesso" que não seja real.
