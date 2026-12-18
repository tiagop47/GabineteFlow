# Guia de UI do frontend (Angular)

## 1. Âmbito

Todo o ecrã novo/alterado segue este guia; decidir aqui casos novos antes de implementar. Percursos consistentes para receção, portátil e telemóvel.

## 2. Tailwind CSS v4 e componentes partilhados

Tailwind v4 (`frontend/.postcssrc.json`), tokens de `src/tokens.css` e primitivas de `src/app/shared/ui/`. Diálogos `<dialog>` nativos, gaveta `<aside>` com fundo sobreposto. Sem outra biblioteca visual ou variantes locais de controlos repetidos.

`styles.css`/`tailwind.css`: ordem `theme`, `base`, `legacy`, `components`, `utilities`, com preflight. `legacy` conserva elementos nativos, impressão, acessibilidade e tabelas móveis; restantes estilos em primitivas/utilitários. Rever percursos visuais antes de mudar camadas. Inter local via `@fontsource`, sem Google Fonts.

## 3. Tokens (`src/tokens.css`)

[tokens.css](../frontend/src/tokens.css) é a fonte de `@theme static` (cor, raio, sombra, tipografia pública, movimento). Preferir nomes semânticos; escala de marca só em casos específicos. Movimento usa `--duration-micro`, `--duration-panel`, `--ease-motion`.

- Raios internos: sm=6px, md=10px, lg=14px; `--shadow-card`. Públicos: xl=20px (serviços/equipa/novidades), 2xl=28px (hero/equipamentos/estabelecimentos/painéis), `--shadow-card-hover` (cartões clicáveis/capa), `--shadow-bar` (barras fixas/flutuantes), `--shadow-public-pill` (etiquetas sobre fotos). Ações principais/estados: `rounded-full`; com `gfButton`, `rounded-full!`. Cinco paletas `public-tone-*` combinam cores/superfícies semânticas para ilustrações sem foto.
- Tipografia interna: `text-xs` 12px (mínimo, legendas), sm 14 (tabelas/ajuda), base 16 (corpo/campos), lg 18 (cartão), xl 20, 2xl 24 (título móvel), 3xl 30 (página). Pública: também `text-4xl`/`text-5xl`, `text-public-display` (`clamp(2.125rem, 3.8vw, 3.375rem)`, H1 hero) e `text-public-headline` (`clamp(1.625rem, 2.4vw, 2.25rem)`, H2). Sem eyebrows decorativos em maiúsculas. Pesos 400 texto, 500 rótulos/botões, 600 títulos; uma família; números/horas/totais com `tabular-nums`.
- Público (`/g/:slug`, `/lojas`, `/marcar/:slug`): linguagem neutra, nome do estabelecimento, ação «Marcar». «Pedido sujeito a confirmação.» uma vez nas secções aplicáveis; equipamentos com uma nota «Horários estimados, sujeitos a confirmação.». Alvos ≥44px (`min-h-11`/`min-h-12`). Ordem `/g/:slug`: Hero → (Os meus pedidos) → Serviços → Equipamentos → Equipa → Sobre/Novidades → Contactos/localização → Rodapé; com equipamentos publicados e ≤2 serviços, Equipamentos antes de Serviços.
- Espaçamento: escala Tailwind de 4px; cartões `p-6` desktop/`p-4` móvel, secções `gap-6`, campos `gap-4`.
- Proibidos nas features: hex, `font-size` em px, valores arbitrários, `font-family`, sombras próprias. Valores novos exigem justificação neste guia.

## 4. Layout

**Shell**

**POS** (`/vendas`, `Finance.Read`) a um clique no topo da barra lateral, botão com contorno suave (só o destino atual fica preenchido); verde sólido reservado à ação principal da página. Menu conforme capacidades: Hoje, Agenda/«A minha agenda», Máquinas, Clientes, Caixa. Após separador, grupos inicialmente fechados, abertos automaticamente na sua rota: **Negócio** (Relatórios, Comunicações, Agenda Inteligente, Marcação online); **Catálogo e equipa** (Artigos, Máquinas, Funcionários, Horários); **Definições** (Gabinetes, Configuração, Módulos, O meu gabinete). Preservar condições de visibilidade. `/vendas` e `/vendas/historico` destacam POS.

- ≥1024px: lateral fixa 256px, conta no rodapé; cabeçalho com gabinete à esquerda, papel/fuso à direita.
- <1024px: barra superior com botão menu/gabinete; logótipo/destinos na gaveta, itens ≥48px e destino ativo em pílula. Abrir por botão ou gesto à direita iniciado nele; fechar por gesto à esquerda dentro, «Fechar menu», toque fora, Escape ou navegação. Conteúdo abaixo da barra. Gaveta, rodapé, ações POS e notificações respeitam área segura inferior.
- **Precisa de ajuda?** No rodapé lateral acima da conta, só com `supportContact` e líder/responsável, sem botão flutuante. `gf-dialog` com nome, horário e canais configurados: WhatsApp (`https://wa.me/<dígitos>?text=`; «Olá, preciso de ajuda com o GabineteFlow.», sem dados de clientes/IDs), «Ligar» (`tel:`), «Email» (`mailto:`). Fecha se contacto desaparecer da sessão. Em compacto, a gaveta permanece visível mas perde `role="dialog"`/`aria-modal` para existir um só modal. Dados na sessão; sem contacto válido, omitir entrada; sem carga/erro próprios.
- Conteúdo `max-w-7xl`, `px-4 md:px-8`, `py-6 md:py-8`.
- Entrada **Hoje** (`/hoje`, `GET /api/today`), agenda a um clique. Ordem: A seguir → Precisa de si → totais → packs. Dia vazio: gestores de equipa/configuração veem «Primeiros passos» se faltar serviço/profissional ativo; falha de leitura omite cartão, horários opcionais. Navegação foca `#main` e anuncia título (`aria-live="polite"`).

**Atualidade de Hoje:** manual e a cada 60s visíveis, sem sobrepor pedidos ou repor esqueletos. A seguir/A decorrer: instante do servidor + tempo monotónico, nunca relógio civil do browser. Contagens da última leitura, hora no fuso («Atualizado às HH:mm») e data se outro dia. Falha transitória conserva dados identificados como antigos; mudança de dia avisa sem os apresentar como marcações de hoje. 401/403/404 limpam resumo. Destruição/troca de sessão ou gabinete cancela leituras/rejeita respostas antigas; página oculta suspende atualização. Sem push.

**Atualização da aplicação:** produção grava `DEPLOY_REVISION` em `gf-revision`. Comparar com `/health/live` sem cache ao abrir, recuperar foco/visibilidade e cada 5 minutos visíveis, sem sobreposição. Diferença: «Nova versão disponível — Atualizar»; falha de rede conserva aviso confirmado. Antes de atualizar, guardar/descartar formulários, cestos, contagens de outros dias e movimentos/vendas por resolver; aguardar escritas em curso. `development` sem revisão e páginas públicas não consultam. Aceitação exige deploy HTTPS.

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

`ToastService.show(mensagem, { tone, actionLabel, action, duration })` em `toast.ts`, único `<gf-toast-outlet />` no shell: confirmação não bloqueante, 8s por omissão, `role="status"`, ação opcional para anular. Erros que exigem decisão ficam em `gf-alert` junto ao controlo.

Compor primitivas; novas variantes visuais só aqui/tokens. Campos preservam ReactiveForms e validação de domínio; tabelas mantêm semântica HTML sem roles substitutos; badges têm texto.

`gfButton`: ícone/texto em linha; `quiet` sem espaçamento horizontal quando à largura do conteúdo, alinhado ao texto adjacente; alvo ≥44×44px e foco visível. Cartões com vários campos usam `layout="stack"`: vertical, alinhado à esquerda, quebra normal; limitar largura e quebrar nomes/IDs sem espaços.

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

- WCAG AA: texto ≥4,5:1; texto grande/ícones ≥3:1. Medir cores novas. `npm run lint:contrast` (`contrast-audit.mjs`) recalcula pares de `tokens.css`, verifica no gate. Pares medidos: muted 5,1–5,8; estados/fundo suave 4,6–5,8; branco/brand-700 8,5.
- Letra ≥12px; campos 16px para evitar zoom iOS. Script rejeita `font-size` <12px em `frontend/src`; única exceção documentada: `thermal-ticket.ts` em papel 80mm, 10–11px.
- Foco em todos os interativos: `focus-visible:outline-2 outline-offset-2 outline-brand-700`, primitivas/legados; ≥3:1 em surface/canvas/subtle, verificado por lint.
- Alvos ≥44px (`min-h-11`/`size-11`), acima do mínimo WCAG 2.2 AA 2.5.8.
- Associar label/erro ao campo; ícones com `aria-label`; estados com texto.
- Teclado completo; diálogos restauram foco no invocador; rota foca `#main` e anuncia título.
- `npm run e2e:visual` verifica axe, transbordo e alvos antes de entregar alterações visuais; não corre no gate.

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
