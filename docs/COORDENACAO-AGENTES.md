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

### 2026-12-04 — Claude Code / Codex — PDF da cópia assinada e Agenda móvel (integração)

Worktree `C:/projects/gf-wt/looks10`. Impressão da cópia assinada isolada da ficha (`signed-document-copy.ts`, `patient-signatures.ts`, `styles.css`, regressão `signed-copy-print.visual.ts`) e Agenda móvel do Codex, com revisão cruzada nos dois sentidos. Frontend: 1511 Vitest, lint, lint:ui, Prettier, build e 143 Playwright visuais passaram. Gate integral pendente de autorização de contentores.

### 2026-12-04 — Codex — Revisão da Agenda móvel (concluído, aceitação pendente)

Worktree `C:/projects/gf-wt/agenda-mobile`. «Mais» mostra a contagem de `gf-online-requests`; «Nova marcação» usa ícone abaixo de 390 px. Reservas de `agenda.*`, `online-requests.ts`, specs e referências libertadas. Vitest Agenda 193, ESLint, lint:ui e Prettier passaram. Edge com API simulada: 57 Playwright pedidos e 3 estados da Agenda passaram, alvos ≥ 44 px a 320/360/390, PNG idêntico a 1024 px. Duas referências a 390 atualizadas e uma a 320 criada. Capturas e logs em `.local/agenda-mobile/after2-*`. Gate integral a cargo da coordenação.

### 2026-12-04 — Codex → Claude Code — Agenda móvel (concluído, revisão cruzada pendente)

Worktree `C:/projects/gf-wt/agenda-mobile`. Barra da Agenda até 640 px com pesquisa recolhida e opções em «Mais». Reserva do cabeçalho, testes e referências visuais libertada. Edge com API simulada: primeira marcação aos 174 px (antes 272) a 390 × 844, PNG idêntico a 1280 × 800. 192 Vitest com `**/*.spec.ts`, lint, lint:ui, Prettier e 43 Playwright passaram. Seis referências móveis da Agenda atualizadas. Capturas e logs em `.local/agenda-mobile/`. Gate integral e revisão cruzada a cargo da coordenação.

### 2026-12-04 — Claude Code (orquestrador) / Codex — Faturação Moloni, fase F1 (concluído)

Pedido explícito do utilizador («começa a implementar»). Worktree `C:/projects/gf-wt/moloni-f1` (branch `feat/faturacao-moloni`). Âmbito F1 de [Faturação](FATURACAO-MOLONI.md#fases): novo assembly `GabineteFlow.Invoicing`, esquema `invoicing` e a sua migration, `ModuleCatalog` (`Invoicing`), `FiscalChannel` em `CashMovement`, planeamento em `SalesRepository`/`ClinicRepository.Cash`, `ExternalHttpSafety`, `deploy/vps/app-runtime-role.sql`, testes. Fornecedor simulado; sem Moloni real nem UI. Revisto por Claude Opus e Devin; integrado em `main` a pedido do utilizador. Pendências antes da F3 em [Estado](ESTADO-PRODUTO.md).

### 2026-12-04 — Claude Code (orquestrador) — Contrato de faturação certificada via Moloni (concluído)

Contrato [Faturação](FATURACAO-MOLONI.md) escrito e revisto em quatro rondas (Codex, Gemini, Devin, DeepSeek); achados confirmados corrigidos. Decisões D1–D5 e respostas da Moloni e do contabilista pendentes.

### 2026-12-03 — Claude Code (orquestrador) / Codex — Revisão «nível Google»: P0 do Admin e pendências de configuração (concluído, aceitação pendente)

Pedido explícito do utilizador. Worktree `C:/projects/gf-wt/revisao` (branch `fix/revisao-google`). Codex: `Admin.Api/Pages/Analytics/*`, `Admin.Api/Security/PlatformOwnerCredentials.cs`, `Admin.Api/Pages/Integrations/*` (texto de empresa e utilizador XD por omissão), `deploy/vps/compose*.yaml` (`Retention__*`), `deploy/vps/README.md`, `scripts/Windows.ps1`, `scripts/Publicar-Windows.ps1` e o texto do diagnóstico `--check-sms`, com testes. Claude Code: `docs/` (estado, roadmap, guia de UI, coordenação). Excluídos: SMS em runtime, migrations, 428/412 e 2FA.
Codex implementou e Claude Code reviu o diff, corrigiu os comentários RLS em `compose.yaml` e `permissoes-runtime.sh` e atualizou estado, roadmap, guia de UI e índice. Revisão cruzada em três voltas: Claude Opus e Devin SWE-2 no diff completo e Codex na documentação (Kimi K3 indisponível); Opus no código e Devin na documentação da segunda volta; Codex na correção final. Achados confirmados corrigidos: pacote Windows sem Admin, exemplo de palavra-passe, XD com empresa do browser e utilizador vazio, 409 nas Integrações com várias empresas (fake alinhado com o repositório real), testes de ligação a contactar fornecedores numa instalação recusada, pendências perdidas na poda. Provas locais: build sem avisos, CSharpier, YAML, Admin 218 aprovados e 22 falhas só da fixture PostgreSQL (linha de base). Gate integral aprovado em 04/12 no push de `5b74013`. Aceitação na instalação pendente.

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
Reservas deste trabalho libertadas. As reservas anteriores de `online-booking/` e `settings/` foram fechadas na poda de 03/12.

### 2026-12-03 — Claude Code — Poda da coordenação (concluído)

Retiradas as entradas fechadas anteriores a 01/12 (provas no Git, pendências no [estado do produto](ESTADO-PRODUTO.md)). Fechadas também quatro reservas antigas com trabalho já integrado ou assumido: Ronda 2 `wt/ui2` (19/11, integrada em `ac40a9d`), isolamento do Vitest no gate (20/11, presente em `scripts/Validar.ps1`), login na marcação UX-MO-02 (21/11) e configuração de máquinas e serviços (15/11), as duas últimas assumidas pela auditoria de 02/12 por indicação do utilizador. As duas decisões pendentes do utilizador da entrada de 25/11 passaram para o estado do produto. Aceitações pendentes continuam no estado do produto.
