# Coordenação dos agentes

## Protocolo

1. Antes de começar e de editar ficheiros partilhados, ler o diff e as reservas relevantes: `rg -n "^### .*(em curso|por assumir)" docs/COORDENACAO-AGENTES.md`.
2. Reservar no topo com `### AAAA-MM-DD — <Agente> — <tema> (em curso)`: dono, âmbito, ficheiros/métodos, dependências, prova e exclusões. Pedidos usam `<Origem> → <Destino>` e `(por assumir)`; o destinatário responde `<Destino> → <Origem>` e reserva antes de editar.
3. Sobreposição exige passagem explícita. Delimitar métodos, sem reformatação por arrasto. Migration e snapshot têm um dono de cada vez. Reler antes de escrever e preservar mudanças concorrentes.
4. Não presumir libertação por idade. Confirmar trabalho ativo antes de retirar reservas; levar pendências duradouras ao [estado do produto](ESTADO-PRODUTO.md). Janela de validação, commit ou push exige árvore estável.
5. Se alterações alheias impedirem compilação, usar uma `git worktree` isolada. Antes de reescrever dados de dev, confirmar que ninguém os usa.
6. Fechar com `(concluído)`, ficheiros, comandos/resultados, limites, reservas libertadas e responsável/revisão da validação conjunta. Distinguir revisão, teste local, fornecedor simulado e prova real. Mudanças depois da validação exigem nova passagem antes da entrega.
7. Commit, push, publicação, mensagens e operações sobre dados exigem autorização aplicável. Contentores só com pedido explícito.
8. Entradas até cerca de oito linhas. Logs em `.local/`, detalhes no Git. Retirar entradas fechadas após registar provas e pendências na fonte respetiva.

## Reservas e pedidos

### 2026-12-03 — Codex — Lote E, CSS legado e botões discretos (concluído, aceitação pendente)

Na worktree `ux/lote-e-css`, templates migrados para primitivas e utilitários, `gfButton` discreto alinhado e 11 usos de `table-cards` conservados. Excluídos os ficheiros `online-booking/patient-portal*`. Prova local com 1 501 testes Angular, linters, Prettier, build e 134 testes visuais em Edge. Capturas e inventário em `.local/lote-e/`. Reserva libertada. Aceitação e integração pelo orquestrador.

### 2026-12-03 — Codex → Claude Code — Contacto de suporte na instalação (concluído, aceitação pendente)

Executor na worktree `ajuda` (branch `feat/ajuda-suporte`), retomado do rascunho do Codex: configuração Admin e migration `InstallationSupportContact`, `supportContact` em `/api/auth/me` para líder e responsáveis de gabinete, entrada e diálogo no shell, regressões e contratos. Prova com PostgreSQL descartável e Edge com API simulada. Sem alterações a SMS nem a outras worktrees. Falta o gate integral.

### 2026-12-02 — Claude Code (orquestrador) — Auditoria UI/UX «nível Google» (concluído, aceitação pendente)

Pedido explícito do utilizador, com contentores e push autorizados. Auditoria só leitura de Argon (AG-01..26) e Codex 6.2 (CX-101..124); correção em worktrees `C:/projects/gf-wt/ux-{a,b,c,d,f}`: A Argon, B Codex, C Devin, D Codex/Argon/Claude, F Neon; OpenCode Go indisponível (`provider.no-route`). Revisão cruzada de cada lote por Claude Opus/Sonnet; apanhou o recarregamento no envio da marcação, a guarda do POS a bloquear bloqueio/logout, o diálogo de marcação sem saída e a referência de suporte retirada a 40 ecrãs. Por indicação do utilizador, este trabalho assumiu as reservas antigas de `online-booking/` (19/11, 21/11) e `settings/` (15/11); os pedidos de 25/11 a essas áreas foram implementados e retirados daqui.
Provas: regressões que falhavam antes em cada lote; 1501 testes Angular, lint, lint:ui, contraste, Prettier e build de produção no ramo integrado; percursos Edge sintéticos a 390/1024/1440 (transbordo, axe, alvos de 44 px); referências visuais regeneradas. Pendências em [estado do produto](ESTADO-PRODUTO.md#auditoria-uiux-de-07112026). Reservas libertadas. Gate integral no hook `pre-push`.

### 2026-12-01 — Claude Code — UX para demonstração e venda (concluído, aceitação pendente)

Pedido explícito do utilizador. Entrada e marca neutras, «Primeiros passos» em Hoje para quem gere, título genérico em Relatórios. Por indicação expressa do utilizador, passaram para este trabalho só dois pontos de `online-booking/`: entrada antes dos dados na marcação e estado/botões na Área de cliente. Sem alterar backend, permissões, rotas nem a lógica de sessão, rascunho e envio. Estes dois pontos ficam fechados; as outras reservas de `online-booking/` e `settings/` mantêm-se.
Provas: 1416 testes Angular (os dois pontos falhavam antes), lints, contraste, formatação, build e capturas com axe a 390/1024/1440 px. `public-home-news` continua com a diferença de imagem já registada. A auditoria encontrou um aviso crítico em `cross-spawn` e outro moderado em `glob`, só em ferramentas de desenvolvimento; corrigidos por decisão do utilizador antes do envio. Gate completo no hook `pre-push`, com contentores descartáveis autorizados. O E2E com servidor e a entrada com email real continuam pendentes.

### 2026-12-01 — Claude Code — Correções P1 e acabamento visual (concluído, aceitação pendente)

Pedido explícito do utilizador, com contentores descartáveis e push autorizados. Executores: Devin (ecrãs, caixa, gabinete suspenso, operação) e Codex 6.2 (lembretes). Revisão: Codex 6.1 na caixa, no gabinete suspenso e na operação; Devin nos lembretes; Claude Code em todos os lotes e capturas. As revisões acrescentaram a corrida de pagamento com mudança de ficha, o catálogo de máquinas de gabinete suspenso, o intervalo entre lembretes para o mesmo telemóvel, o bloqueio gravado antes do teste de restauro e o pool próprio das leituras Admin. Sem migrations.
O primeiro gate parou num teste de assinaturas; a investigação mostrou que as listas de testemunha e de pack podiam apresentar uma opção diferente da enviada (corrigidas, com regressões que falhavam antes; mesmo ajuste no filtro da Agenda).
Provas: frontend 1411 testes; PostgreSQL: caixa 11 + 55 API, gabinete suspenso 190 e depois 12 após o último ajuste, comunicações 86, Admin 28, pool/API 25; suite Linux de cópias após o último ajuste e suites de instalação, atualização e clientes. Falharam sem a correção os testes de data futura, pedido por aprovar, corrida de pagamento, corrida de suspensão (sem a verificação na transação) e mesmo telemóvel. 48 verificações visuais. Pendências em [estado do produto](ESTADO-PRODUTO.md#outras-pendências).
Reservas deste trabalho libertadas. As reservas anteriores de `online-booking/` e `settings/` mantêm-se: os titulares devem reler o diff de `public-*`, `OnlineBookingRepository.cs` e `PublicBookingApplicationService.cs`. Gate completo e push no hook `pre-push`.

### 2026-11-28 — Codex — Revisão final da gaveta móvel (concluído, aceitação pendente)

Revisão Neon concluída com autorização. Corrigido o contorno do foco no POS e aplicado o inset inferior da gaveta e do rodapé. OpenCode sem parecer: três modelos Go indisponíveis e OpenCode Zen sem saldo.
Provas: teste de foco falhou antes da correção (`-2px`); seis percursos Edge passaram depois, incluindo inset de 24 px simulado e desktop. Build, Prettier, lint:ui e diff check passaram. Capturas em `.local/mobile-nav-neon-results`. Rotação de tablet já existente registada em UX-03. Reserva libertada; gate integral e dispositivos físicos pendentes.

### 2026-11-28 — Codex — Gaveta móvel sem navegação inferior (concluído, aceitação pendente)

Shell, POS, notificações, scroll e contrato de UI. Gestos limitados ao botão e à gaveta; revisão de acessibilidade corrigiu o foco em grupos recolhidos e os alvos de navegação móveis passaram a 48 px. Revisão Devin e três revisões locais concluídas; Cursor atingiu o limite de utilização e a revisão automática bloqueou OpenCode e Neon. Reserva libertada.
Provas: 1391 testes Angular, build, ESLint, UI, contraste, Prettier e seis percursos Edge com dados sintéticos (390/1024/1440, axe, scroll, gesto, foco e «Cobrar» no POS). Capturas em `.local/mobile-nav-final-results`. Gate integral e verificação em Android/iOS reais pendentes; baselines antigas por atualizar conforme pendências de UI.

### 2026-11-27 — Codex — Homepage unificada da empresa (concluído, aceitação pendente)

Implementados GET /api/public/home, PublicStoreScope com nome da empresa e /lojas com filtros Zona e testes; contrato em MARCACAO-ONLINE.md. CSharpier format/check; backend filtrado: 56 passaram, 30 ignorados sem PostgreSQL. Frontend: Prettier, ESLint, UI, contraste, 55 testes e build passaram. Browser Edge com dados sintéticos a 390/1024/1440 px: sem overflow, filtro/URL e cabeçalho verificados; screenshots e logs em `.local/company-home-*`. Sem dados reais, contentores, commit ou push. Gate integral e testes PostgreSQL pendentes; validação conjunta a cargo do coordenador. Reserva libertada.

### 2026-11-27 — Codex — Navegação móvel e contagens Hoje (concluído, aceitação pendente)

Executor delegado: shell.html/css/ts/spec.ts, sales.css, ITodayQueries/TodayQueries/TodayService, TodayServiceTests e contrato UI. Barra inferior por capacidades, retorno de foco a Mais e margem segura no POS; contagens EF sequenciais com filtros de gabinete/validade e fallback preservado. Sem pesquisa global, contentores, commit ou push; reservas libertadas.
Provas: CSharpier format/check (742 ficheiros), Hoje 9/9 sem ignorados (restore e `.csproj` explícito com `--artifacts-path .local/final-polish-tests`; comando inicial sem restore não descobriu testes), shell/vendas 49/49; Prettier, ESLint, lint:ui, contraste, format:check e build aprovados. Edge sintético 1/1: 390/1024/1440, foco, alvos ≥48px, axe móvel, POS sem sobreposição e impressão; capturas `.local/captures/final-polish-*.png`, logs `.local/final-polish-*.log`, cenário auxiliar em `.local/final-polish-browser.visual.ts`. Sem execução das contagens em PostgreSQL nem atualização de baselines; gate integral e aceitação pelo coordenador.

### 2026-11-27 — Gemini/Devin/Codex 6.1 & 6.2 — Shell Google-like e POS direto (concluído, aceitação pendente)

Dono: coordenador (OpenCode indisponível por quota/rota; supervisor do Devin `devin-swe-2` caiu após os primeiros ajustes em `sales.ts`, concluído pelo coordenador; revisões independentes concluídas por Codex 6.1 `codex-gpt-6.1-sol` e Codex 6.2 `codex-gpt-6.2-sol`). Shell: CTA `POS` (`/vendas`) a 1 clique no topo da navegação (`Finance.Read`), `/vendas*` destaca `POS` e não `Caixa`, e 3 grupos recolhíveis (`Negócio`, `Catálogo e equipa`, `Definições`) com máx. 4 itens por grupo. POS: catálogo direto de artigos e serviços vendáveis, chips por família/subfamília (com guarda de ciclos e foco preservado em subfamílias intermédias) e tipo (`Todos`/`Serviços`/`Produtos`), mantendo recuperação, idempotência e packs. Provas: Prettier, ESLint, `lint:ui --strict`, `lint:contrast`, `ng build` e Vitest (`102` ficheiros / `1383+` testes) após as correções finais das revisões. Reservas libertadas; E2E Playwright/visuais, gate com contentores (`scripts/Validar.ps1`) e commit/push para `main` pendentes de autorização.

### 2026-11-26 — Devin — Menos ruído em gestão/ficha/pública (concluído)

Dono: executor delegado em `ux/simples-ui`. Só templates/estilos/asserções E2E: `team.html`, `articles.html`, `patients.html`, `communications.html`, `settings.html`, `online-booking-rules-tab.html`, `patient-detail.html`, `public-equipment-card.html`, `offline.html`, `menu.visual.ts`, `shell.visual.ts`; sem comportamento, backend ou rotas. Vitest dos 9 specs tocados: 220/220; ESLint, lint:ui, format:check e build passam. `menu.visual.ts` 4/4; `shell.visual.ts` aplica a decisão do coordenador (Gestão pode rolar; menu fechado sem scroll). Snapshots visuais já estavam desatualizados em HEAD antes deste lote (falhas idênticas com e sem as alterações: shell, loaded 26/27, booking-equipment) — regeneração fica para o integrador. Capturas 1024 px em `.local/captures/`. Reservas libertadas; sem contentores nem push.

### 2026-11-26 — Codex — Caixa e aviso de atualização (concluído, aceitação pendente)

Dono: executor ux/caixa-pwa. Caixa/Relatórios: atalho, aviso prévio de fecho, método sob o tipo, botões partilhados e cabeçalho a 1024 px. Revisão carregada no build e comparação com health, com proteção de formulários, contagens, movimentos e cestos/vendas pendentes.
Prova local em 27/11: 148 testes Vitest (5 ficheiros), 2 cenários Edge com API simulada, lint, lint:ui, contraste, format:check e build aprovados; revisão no HTML compilado verificada. Capturas em `.local/captures/*1024.png`, logs `.local/caixa-*-final.log`.
Reservas libertadas; revisão/integração pelo coordenador. Sem backend, contentores, dados reais, SMS ou push. Falta confirmar troca de revisão em deploy HTTPS na VPS.


### 2026-11-27 — Devin — Agenda e Hoje simples (concluído, aceitação pendente)

Continuação do WIP do Codex em `ux/agx`, base `ux/menu-simples`. Anular chegada com versão/auditoria antes do atendimento; confirmação explícita de cancelamento, até três ações no detalhe e restantes em «Mais ações» com foco no primeiro item; Hoje abre o detalhe; Aceitar secundário; coluna própria e lista sem Funcionário na agenda pessoal, mantendo a coluna quando há leitura do quadro. Contrato em `SCHEDULING.md`; reservas libertadas.
Provas em 27/11: domínio 5/5 e PostgreSQL 2/2 (zero ignorados); Angular filtrado 121/121 em agenda, detalhe, pedidos online e Hoje; Edge sintético 3/3 a 1024 px; ESLint, lint:ui, format:check, `npm run build`, `dotnet build GabineteFlow.slnx` e `dotnet csharpier check .` (742 ficheiros) aprovados. Cinco capturas `agx-*-1024.png` em `.local/captures/`. Sem contentores, SMS/XD ou push. Gate integral e aceitação real a cargo do coordenador, conforme âmbito de validação limitado pedido.

### 2026-11-26 — Codex — Menu lateral simples (concluído, aceitação pendente)

Dono: executor em `ux/menu-simples`. Shell, testes, atalho existente «Nova venda» na Caixa e contrato UI; rotas/capacidades/backend preservados. Vitest shell: 26/26; lint, lint:ui, format:check e build passam. Edge sintético: 4/4; capturas líder/receção 1440/390 em `.local/captures/`. Teste visual antigo mantém a asserção de zero scroll e falha com Gestão aberta (742/604 px a 1366×768); decisão e baselines pendentes em `ESTADO-PRODUTO.md`. Reservas libertadas; revisão e gate integral do integrador. Sem contentores nem push.

### 2026-11-26 — Codex — Regressões EquipmentBoard da página pública (concluído)

`EquipmentBoardTests`: corrigida a expectativa UTC de setembro (09:00 Lisboa = 08:00 UTC), com asserções de data/hora local; os dois cenários leem a versão atual das definições pela API, pois partilham o gabinete do fixture. Antes: 2 falhas/5; depois: 5/5. Filtro conjunto EquipmentBoard/PublicHome/PublicBooking/OnlineBooking: 84/84, zero ignorados; `dotnet csharpier check .` em `backend/`: 741 ficheiros conformes. Catálogo e cache sem alterações. Reservas libertadas; sem contentores, SMS/XD ou push. Gate integral pendente para o integrador, conforme âmbito limitado aos testes pedido pelo coordenador.

### 2026-11-26 — Codex — Seletor de loja no cabeçalho público (concluído)

Worktree `seletor`, ramo `ux/seletor-loja`. `public-chrome.ts`, testes e atributos dos cabeçalhos de `/g` e `/marcar`; corpo de `public-home.html` preservado. Lista lazy, erro/repetição, Escape/clique fora e restauro de foco. Vitest filtrado 111/111; ESLint, lint:ui, Prettier e build aprovados. Edge com API sintética 390/1440: lazy, foco, rotas e ausência de overflow; capturas `.local/captures/seletor-{390,1440}.png`. Sem indicador em `/marcar`, permite descoberta inicial mesmo numa instalação com uma loja (documentado no contrato). Reserva libertada; integração/gate conjunto pelo coordenador, sem contentores executados.

### 2026-11-26 — Codex — Nome dos perfis de agenda em vários gabinetes (concluído)

`fix/nome-perfil-agenda` (`gf-wt/fix-nome`). A sincronização transacional de `UpdateAsync` já abrangia os dois gabinetes e reparava divergências antigas ao guardar. O seletor recarrega os perfis ao guardar, assinala a divergência e oferece criação explícita através da API. A troca preserva a proteção do histórico. Reservas libertadas.

PostgreSQL 18.7 local, filtro `Team` 41/41, sem ignorados. Antes da correção, a sincronização passou e a criação explícita devolveu 400. Vitest Equipa 58/58 após duas falhas reproduzidas, Edge com API simulada 2/2 a 390 e 1440 px. Lint, lint:ui, format:check, build Angular e CSharpier passaram. Gate integral com contentores e verificação na VPS pendentes.

### 2026-11-26 — Codex — Sessão na marcação pública (concluído)

Em `ux/portal-sessao`, ícone de saída acessível na Área de cliente e na marcação. `public-booking` reutiliza os contactos da sessão existente, preserva serviço e horário na expiração e exige sessão confirmada para enviar. Contrato atualizado e reserva libertada.

Vitest 108/108 (2 ficheiros), Edge com API simulada 2/2 antes e 2/2 depois a 390/1024 px, lint, lint:ui, lint:contrast, format:check, build de produção e CSharpier (739 ficheiros) aprovados. Capturas em `.local/captures/`. Gate integral pendente de autorização de contentores, a cargo da coordenação da integração.

### 2026-11-26 — Codex — Rota de entrada pública `/` (concluído)

`fix/raiz-router`, commit `ec820cf`. A rota `/` consulta as lojas publicadas para visitantes anónimos e preserva o fluxo da equipa para `returnUrl`. Reserva libertada.

Com o Router real e serviços simulados, a regressão com uma loja recebeu `/entrar?returnUrl=%2Fhoje` antes da correção e passou a receber `/lojas`. Vitest final 1333/1333 (101 ficheiros), ESLint, lint:ui, lint:contrast, Prettier e build aprovados. Um teste de assinaturas falhou numa execução intermédia e passou na repetição sem alterações. Logs em `.local/raiz-*.log`. Gate integral e aceitação na VPS pendentes, a cargo da coordenação da integração.

### 2026-11-26 — Codex — Correções da revisão aos ecrãs internos (concluído)

`integ/interno` (`gf-wt/integ4`). Corrigidos a seleção de profissional e os valores iniciais em `booking-editor`, os erros em `online-requests`, o foco em `patient-detail` e no shell, as asserções da Configuração, a terminologia clínica e de relatórios e os seletores de `clinic.spec.ts`. Reservas libertadas.

Vitest final 1332/1332 (101 ficheiros), lint, lint:ui, format:check e build aprovados. Edge com API simulada 4/4, após reproduzir as três falhas de UI. O teste existente de fecho do pagamento pelo fundo falhou intermitentemente e passou na execução final. Logs em `.local/internal-review-*.log`. Gate integral e E2E com API real pendentes de stack descartável autorizada, a cargo da coordenação da integração.

### 2026-11-26 — Devin — Lote C: Configuração por separadores (concluído)

Worktree `gf-wt/int-c`, branch `ux/interno-c`. `/configuracao` reorganizada em cinco separadores (`?tab=` na query, deep-link mantido) com listas primeiro e formulários de criação de tipos/máquinas atrás de «Novo tipo»/«Nova máquina»; primitivas `gf-*` e terminologia «cliente(s)»/«marcação(ões)» aplicadas nos ficheiros tocados. Ficheiros: `frontend/src/app/features/settings/*`, `frontend/e2e/visual/{loaded,states}.visual.ts` e snapshots `configuracao-*`. Sem alteração de API, autorização ou regras. Provas: Vitest 1321/1321, ESLint, lint:ui, lint:contrast, Prettier e `ng build` limpos; Edge com API simulada a 390/1024/1440 px com 0 scroll horizontal e 0 alvos <40 px; capturas em `.local/captures/configuracao/` (não commitadas). Gate integral pendente (settings.ts importa `core/`).

### 2026-11-26 — Devin — Ajustes visuais ao cartão de qualidade (concluído)

Mesma worktree `gf-wt/qualidade`. Coluna da etiqueta com largura fixa (`sm:w-28`, centrada; no telemóvel a etiqueta fica acima do título), «Editar» discreto nos pontos OK e «Corrigir» só em Em falta/Recomendado, ordenação Em falta → Recomendado → OK → Não se aplica (estável, em `computePageQuality`). `transition-[width]` substituído por `transition-all` (lint:ui --strict). Provas: Vitest 258/258 em `features/online-booking`, ESLint, lint:ui, format:check e `ng build` limpos; capturas Edge com API simulada a 390/1440 px em `.local/captures/` e alinhamento medido no DOM (títulos na mesma vertical). Sem push; gate integral pendente.

### 2026-11-26 — Devin — Qualidade da página pública (concluído)

Worktree `gf-wt/qualidade`, branch `feat/qualidade-pagina`. Cartão «Qualidade da página pública» no topo de `/marcacao-online`, cálculo no frontend a partir dos dados já carregados (sem endpoints novos), confirmação ao ativar com pontos essenciais em falta, botão «Pré-visualizar página», dicas de conteúdo e aviso de resolução baixa nos uploads de capa e fotografia de equipamentos. Ficheiros: `frontend/src/app/features/online-booking/` (`page-quality.*`, `online-booking-quality-card.*`, `image-size.ts` novos; `online-booking-settings.*`, tabs e specs), `docs/MARCACAO-ONLINE.md`, `docs/GUIA-ARRANQUE-LOJAS.md`. Sem backend, sem push. Provas: Vitest 44/44 nos 3 specs afetados, ESLint, lint:ui, lint:contrast, Prettier e `ng build` limpos; capturas Edge com API simulada a 390/1440 px em `.local/captures/` (não commitadas). Desvio: tagline validada a 20–120 caracteres (limite real do contrato; o enunciado dizia 140). Gate integral pendente.

### 2026-11-26 — Codex — Devolução de sessões de pack na agenda (concluído)

`fix/agenda-maquinas`, worktree `agenda-fix`. Cancelamento, histórico `Restore` e resumo por dia do movimento em `ClinicRepository`, ficha e contrato de caixa. PostgreSQL descartável com 35 testes do filtro de packs/caixa, incluídos nos 73 do filtro conjunto. Migration e modelo alinhados, build de produção do frontend e 64 testes da ficha e relatórios aprovados. Reserva libertada. Integração e gate integral a cargo do coordenador.

### 2026-11-26 — Codex — Integridade da agenda com máquinas (concluído)

`fix/agenda-maquinas`, worktree `agenda-fix`. Alteração de limpeza e vagas em `EquipmentRepository`, `SmartSchedulingService` e `SCHEDULING.md`. Quatro regressões falharam no original. PostgreSQL descartável com 56 testes do filtro de agenda, incluídos nos 73 do filtro conjunto. Build da solução e CSharpier aprovados. Reserva libertada. Integração e gate integral a cargo do coordenador.

### 2026-11-26 — Codex — Correções da revisão Argon (concluído)

`integ/redesign`, commits `12fb045`, `1e3ae04` e `6ef93a9`. Seis achados corrigidos. Vitest 1294/1294, HTTP de metadados 22/22 com PostgreSQL, CSharpier, ESLint, UI, contraste, Prettier e build aprovados. Edge com API simulada 28/28 nos percursos públicos e na Área de cliente. A execução que inclui `loaded.visual.ts` inteiro teve 21 falhas fora destes percursos, todas reproduzidas em `d7c8655`. Revisão visual dos 39 estados a 390/1024/1440 px e 66 capturas em `.local/captures/integ2/`. Reserva libertada. Gate integral e aceitação na instalação pendentes.

### 2026-11-26 — Codex — Integração do redesenho público (concluído)

Worktree `integ/redesign`. Quatro lotes fundidos pela ordem prevista. Homepage, /lojas e /marcar partilham tokens, escala tipográfica e textos neutros. Angular 1276/1276, HTTP de metadados 22/22, CSharpier nos dois ficheiros, ESLint, UI, contraste, Prettier e build aprovados. Edge com API simulada 26/26 na atualização e 26/26 na comparação. Capturas em `.local/captures/integ/` a 390/1024/1440 px. O teste adicional da Área de cliente encontrou duas ligações com o seletor que espera uma. Gate integral e aceitação na instalação pendentes. Reserva libertada.

### 2026-11-26 — Codex — Redesenho da marcação pública (concluído)

Worktree `gf-wt/rd4`, branch `ux/redesign-4`. Visual e textos de `/marcar/:slug`, textos fixos de `/g/:slug` e documentação. Vitest 152/152, ESLint, lint:ui, lint:contrast, Prettier e build aprovados. Edge com API simulada: 12/12 na marcação e 30 capturas antes/depois a 390/1024/1440 px em `.local/captures/lote-4/`. Cinco falhas da homepage também reproduzidas com os ficheiros de base por falta de mocks de `equipment-availability`. Reserva libertada. Gate integral a cargo da integração.

### 2026-11-26 — Devin — Escolha de loja pública `/lojas` (concluído)

Worktree `gf-wt/lojas`, branch `feat/escolha-loja`, commit `15b0b0c`, a partir de `main`. Endpoint anónimo `GET /api/public/booking/stores` (limite `public-booking`, `no-store`), página `/lojas` com redirect com uma loja, link «Outras lojas» via `hasOtherStores`, metadados estáticos e contrato em `docs/MARCACAO-ONLINE.md`. Provas: `dotnet test` filtro `~Public` 88/88 com PostgreSQL (só publicados, campos exatos, inativo ausente); Vitest `public-stores`+`public-home` 45/45; ESLint, lint:ui, Prettier, `ng build` e `dotnet build` limpos; CSharpier nos 12 ficheiros. E2E: casos `/lojas` adicionados ao `responsive.spec.ts` e fixture/handler em `mock-api.ts`, sem correr (sem contentores/autorização). Sem push; gate integral a cargo do coordenador.

### 2026-11-26 — Claude Code — Quadro de máquinas e próxima vaga pública (concluído)

`feat/maquinas-dominio`. `GET /api/equipment/board` e `/maquinas-hoje` para a receção, `GET /api/public/booking/{slug}/equipment-availability` e a estimativa nos cartões de `/g/:slug`. Também corrige a limpeza na aprovação de pedidos online. Provas com PostgreSQL: filtros de equipamentos e marcação online aprovados (62/62) e regressão da aprovação a falhar antes da correção. Angular 1154/1154. ESLint, lint:ui, build e Edge com API simulada a 390/1024/1440 px aprovados. O gate integral fica para a integração. Reserva libertada.

### 2026-11-25 — Codex — Ocupação de máquinas e limpeza (concluído)

`feat/maquinas-dominio` em worktree isolada. Serviço só de máquina, limpeza por equipamento e snapshots em marcações. API, vagas, Agenda Inteligente, configuração e migration `MachineOnlyScheduling`.
PostgreSQL 18.6 descartável: duas regressões falharam na revisão anterior. Filtro .NET aprovado (179 testes, 0 ignorados), incluindo 11 testes de conflitos de equipamento. Migration aplicada, revertida e reaplicada em base vazia. Angular 45/45, Edge com API simulada 2/2 (390 e 1024 px), ESLint, lint:ui e CSharpier aprovados. Reserva libertada. Gate integral e aceitação na instalação a cargo da integração.

### 2026-11-25 — Claude Code (subagente) — Assinaturas v1, Fatia A, backend (concluído, por integrar)

Branch `feat/assinaturas` (worktree `C:/projects/gf-wt/assinaturas`), só `backend/` e `docs/`; o frontend é do Gemini na mesma worktree. Entidades, migration `AddDocumentSignatures`, sessão isolada `SigningSession`, rotas de [ASSINATURAS.md](ASSINATURAS.md), PIN de saída, exportação e anonimização. Testes `[PostgresFact]` de `SigningTests` escritos mas **não executados** (sem PostgreSQL nesta sessão); gate integral pendente. Reserva libertada.

### 2026-11-25 — Claude Code (orquestrador) — UX prioritária de gabinete e clientes (concluído parcialmente)

Integrado em `main` (`f776365`, ff de `ux/fixfinal`): hoje, caixa, vendas/artigos, equipa/gabinetes, pacientes (exceto editores), comunicações (só UI), horários/agenda inteligente, bloqueio/meu gabinete/módulos/equipamentos, shell/core (estado de falha interna, timeout só em GET/HEAD, gaveta e seletor móveis, guarda de fecho nos diálogos) e contratos atualizados. Revisão cruzada adversarial por lote (Codex como juiz final; Devin/Neon/OpenCode). Gate `Validar.ps1 -Completo` verde em `ux/fixfinal` (25/11 09:20). Por integrar: `ux/agenda`, `ux/reports`, `ux/forms` (feitos por Codex; red team interrompido por falta de memória, aguarda autorização) — conflitos esperados com `patient-editor`, `online-requests` e `appointment-detail` alterados pelo shell. Decisões pendentes do utilizador: «Os meus avisos» retirado da navegação (vazio permanente); POS sem saída self-service quando a venda é provadamente inexistente (hoje: suporte, por contrato). Worktrees em `C:/projects/gf-wt/`. Reserva libertada.

### 2026-11-22 — Codex — Descrição e ordenação de equipamentos no portal (concluído)

Track 7A. DTO `PatientPortalEquipmentDto.cs`, serviço `PatientPortalEquipmentService.cs` e testes `PatientPortalEquipmentTests.cs`. Regressão HTTP falhou na ordem antes da alteração. Filtro `PatientPortalEquipment` aprovado (9/9, sem ignorados) com PostgreSQL local e base descartável. CSharpier aprovado nos três ficheiros. Reserva libertada. Gate integral a cargo do coordenador da integração, em árvore estável e com autorização para contentores.

### 2026-11-22 — Codex — Email de acesso à Área de cliente (concluído)

Track 5. Contrato e envio Resend, composição em `PatientPortalLinkDelivery`, nome do gabinete na projeção de acesso público, passagem em `RequestLink` e contrato de sessão. Filtros `PatientPortalLinkDelivery|ResendEmail` na integração 10/10, `ResendEmail` na aplicação 10/10 e `PatientPortalSessionTests` 14/14. CSharpier aprovado em 9 ficheiros. Reservas libertadas. Entrega real e validação nos clientes de email pendentes. Gate integral a cargo do coordenador da integração, em árvore estável e com autorização para contentores.

### 2026-11-22 — Codex — Fotografias de equipamentos e Área de cliente (concluído)

Track 4. Equipamentos, Área de cliente, editor partilhado e cliente HTTP. Vitest filtrado: Equipamentos 16/16, Área de cliente 48/48, editor 5/5. ESLint, lint:ui e Prettier aprovados. Edge a 390 e 1024 px com API simulada: upload, miniatura, grelha, pré-seleção de serviço na marcação e logout. Reservas libertadas. Gate integral a cargo do coordenador da integração, em árvore estável e com autorização para contentores.

### 2026-11-22 — Codex — Equipamento na Área de cliente (concluído)

Track 3. DTO, serviço, controlador, DI, cálculo partilhado e consulta em `EquipmentRepository.GetUtilizationAsync`, regressões HTTP e contrato de marcação online. Reservas libertadas. Filtro `PatientPortalEquipment`: 9/9. Filtro de utilização e persistência da página pública: 15/15. PostgreSQL local já em execução, bases descartáveis e dados sintéticos. CSharpier: 9 ficheiros. Gate integral a cargo do coordenador da integração, em árvore estável e com autorização para contentores.

### 2026-11-21 — OpenCode / Cursor — Login na marcação e página pública (em curso)

UX-MO-02. Pedido explícito do utilizador para /g/:slug e /marcar/:slug e a Área de cliente necessária à retoma, incluindo contrato HTTP e regressões. Três worktrees de API, fluxo cliente e homepage. Só o coordenador integra e corre o gate. Preservar a refatoração local de /marcacao-online e as reservas da configuração de máquinas e serviços.

### 2026-11-21 — Codex / Neon — Separadores da configuração de marcação online (concluído)

UX-MO-01. Quatro separadores na configuração interna, ligação direta, estado central dos formulários e atalhos públicos. Revisão Neon e Argon. Gate rápido aprovado com 659 testes Angular, build, lint e contraste. Sete cenários Edge com API simulada a 390/1024/1440 px, incluindo teclado, rascunhos, gravações e validação. Gate integral e E2E com PostgreSQL pendentes. Reserva libertada.

### 2026-11-21 — Neon — Regressões PostgreSQL das contrapropostas (concluído)

Neon reproduziu as duas falhas do gate de `ea513f9`. Os testes passaram a usar um contexto por pedido e intervalos independentes, com sincronização explícita dos concorrentes. PostgreSQL descartável: 1/3 antes, 3/3 depois. CSharpier aprovado. Reserva libertada. Gate da revisão integrada antes do push.

### 2026-11-21 — Codex/Neon/Argon — Lote 4, contrapropostas de horário (concluído)

Neon implementou em worktrees isoladas e Argon reviu a API e corrigiu a UI. Migration `20261121152431_OnlineBookingProposals` revista. Na árvore integrada, 11 testes HTTP aprovados. Angular: 51 focados antes do ajuste de hierarquia, 23 da Área de cliente após o ajuste e build de produção. Edge a 390/1440 com API simulada: teclado, aceitação e 409 aprovados. Reservas libertadas. PostgreSQL, gate, push e publicação pendentes.

### 2026-11-21 — Codex — Integração em main (concluído)

`61452f4` integra a UX local. Neon e Argon confirmaram que os lotes anteriores já estão consolidados em `9040e13`–`db10c7d`. Integrada a correção de volume de `TeamAgendaReader` com regressões, build da API/testes aprovado. Ensaio PostgreSQL do patch passou na worktree de origem. Gate da revisão conjunta e push pendentes. Reserva libertada.

### 2026-11-21 — Codex — Menu móvel do Admin (concluído)

UX-03: Edge com HTML sintético reproduziu Escape e validou fecho, foco, anúncios e redimensionamento a 390/1024. Argon confirmou lacunas de teclado, acessibilidade e backup partilhado. Ajustes e build Razor aprovados. Regressão no ensaio VPS, execução nesse ambiente e gate pendentes. Reserva libertada. Alterações locais por indicação do utilizador.

### 2026-11-21 — Codex — Confirmação e sessão da Área de cliente (concluído)

Passagem explícita sobre `wt/ui2`. Foco no comprovativo e repetição da leitura da sessão após falha temporária. Edge com API simulada a 390/1024/1440 confirmou os dois defeitos e a correção. Build Angular e 44 testes focados aprovados. Ficheiros do comprovativo passam para Neon/Argon, restantes reservas libertadas. Gate integral pendente.

### 2026-11-21 — Gemini Neon — Copiar referência do pedido público (concluído)

Neon implementou a ação secundária e Argon aceitou, com 46/46 testes focados, incluindo cópia explícita, fallback e ausência de POST extra. Prettier e lint:ui aprovados. Reserva libertada. Gate e execução de clipboard em browser real pendentes.

### 2026-11-21 — Gemini Neon — Atualizar pedidos na Área de cliente (concluído)

Neon implementou em worktree isolada, Codex integrou a lista preservando a recuperação de sessão e Argon aceitou. 48/48 testes focados e Prettier aprovados, incluindo retenção em 503 e limpeza em paginação ou 401. Reserva libertada. Ensaio humano e gate integral pendentes.

### 2026-11-20 — OpenCode — Isolar o teste do frontend no gate (em curso)

`wt/validar-flaky`: `scripts/Validar.ps1` passa a correr `npm run test` isolado entre as fases paralelas 1 e 2, antes do build/test .NET; a fase 2 mantém format:check/lint/lint:ui/lint:contrast em paralelo com o backend. Ordem coberta em `scripts/tests/Validar.Tests.ps1` e documentada em [testes](TESTES.md). Sem gate completo nem contentores.

### 2026-11-20 — Codex — Entrada do cliente e novidades (concluído)

`MARCACAO-ONLINE.md` e `ESTADO-PRODUTO.md` registam a entrada do cliente e a gestão de novidades. Ligação e diff verificados. Homepage atual passou no Edge a 390/1024/1440 px com dados sintéticos. Reutilização de rotas e separação da publicação face à suspensão de pedidos por implementar. Reserva documental libertada.

### 2026-11-20 — Codex — Acesso Fitness e privacidade (concluído)

`MARCACAO-ONLINE.md` e `ESTADO-PRODUTO.md` registam acesso após login e email confirmado, indicadores agregados e finalidade de análise interna no aviso da instalação. Diff e ligação interna verificados. Reserva libertada. Implementação e validação do acesso e do aviso na instalação continuam pendentes.

### 2026-11-20 — Codex — Erros HTTP, Admin e reautenticação (concluído)

`wt/err`: mensagens e diagnósticos sanitizados na API e no Admin, referência HTTP, reautenticação no ecrã e preparação MVC nos dois hosts. Build e CSharpier conformes. Sem contentores, passaram 815 testes .NET (247 ignorados e suites Admin dependentes de PostgreSQL excluídas) e 552 Angular. Edge com API simulada confirmou o rascunho. R14 reproduzido a frio e 300 arranques com preparação passaram. O integrador fica com o gate completo e a decisão sobre limpeza histórica. Reserva libertada. Workers e Communications ficam com o respetivo responsável.

### 2026-11-20 — Codex — Utilizadores ilimitados e idempotência clínica (concluído)

`wt/admin-limite`: fluxos Admin de contas e subscrições e POST clínico, incluindo migration e snapshot. Build, CSharpier e 826 testes locais passaram. Modelo EF alinhado com a migration. Testes PostgreSQL e das páginas Admin compilados, com execução e gate integral pendentes. Reserva libertada. Revisão conjunta a cargo do coordenador.

### 2026-11-20 — Codex — Workers e créditos SMS (concluído)

`wt/sms-workers`: ciclos dos workers, processamento pós-envio, quotas antigas, idempotência dos ajustes e criação de modelos. Inclui testes e contrato de comunicações. Exclui caixa, alterações à agenda e limites Admin. Prova local sem contentores: build, Application/Domain/Infrastructure/Admin tests, frontend 565, CSharpier, EF sem alterações pendentes; integração PostgreSQL a cargo do coordenador.

### 2026-11-20 — Codex — Integração de concorrência (concluído)

`integ/concorrencia`: SMS, agenda, caixa/XD/Admin, frontend e igualação dos modelos EF. Reserva libertada. Build e testes locais concluídos. PostgreSQL, gate integral e prova com fornecedores pendentes. Revisão conjunta a cargo do coordenador.

### 2026-11-20 — Codex — Contratos de CRM, contrapropostas, assinaturas e caixa (concluído)

`wt/contratos`: [CRM](CRM.md), [Lote 4](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4), [assinaturas](ASSINATURAS.md) e [caixa](ARTIGOS-E-VENDAS.md). Revisão estática no código, ligações/âncoras, limites de linhas e `git diff --check` verificados. Reserva libertada. Gate integral aguarda autorização para contentores. Validação conjunta a cargo da integração.

### 2026-11-20 — Codex — Revisão dos contratos (concluído)

`wt/docs2`: contratos conferidos no código, divergências em [estado do produto](ESTADO-PRODUTO.md#outras-pendências) e reserva libertada. Verificação documental com links relativos, âncoras, UTF-8/LF e `git diff --check`. Gate integral aguarda autorização para contentores. Validação conjunta a cargo da integração.

### 2026-11-19 — Ronda 2 — Polimento UI (em curso)

`wt/ui2`: `frontend/src/app/features/online-booking/` (homepage, formulário, disponibilidade e elementos comuns); o WIP interrompido toca também `frontend/src/app/features/settings/`, `frontend/src/app/core/clinic-api.ts` e `frontend/e2e/visual/` (por verificar; `settings/` mantém a reserva abaixo). Coordenar antes de editar nessa área. Provar regressões com dados sintéticos e validar a apresentação no browser.

### 2026-11-15 — Claude Code — Configuração de máquinas e serviços (em curso, aceitação pendente)

O backend e a UI foram integrados. A reserva de `frontend/src/app/features/settings/` do lote de máquinas foi explicitamente mantida até validação do utilizador. Confirmar a libertação com o dono antes de editar essa área. Aceitação e regressão visual em [estado do produto](ESTADO-PRODUTO.md#auditoria-uiux-de-07112026).
