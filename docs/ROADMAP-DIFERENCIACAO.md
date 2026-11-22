# Roadmap de Diferenciação e Retenção — GabineteFlow

Plano estratégico consolidado (22/11/2026) a partir das auditorias de produto e UI/UX (Argon + Codex) para maximizar **retenção de pacientes, receita recuperada e fluidez diária** em gabinetes de saúde em Portugal.

---

## 1. QR Codes de Balcão e Sala de Espera *(Menos Entropia → Mais Retenção)*

Gerados **100% localmente no browser em SVG vetorial puro** (zero serviços externos, zero dependências RGPD, sem migration de base de dados), disponíveis em **Configuração → Marcação online (Página pública)** assim que o `slug` do gabinete está ativo:

| Cartão QR | Destino | Onde usar | Objetivo |
|---|---|---|---|
| **Página do gabinete** | `/g/:slug` | Montra, porta, cartão de visita | Descoberta imediata, serviços, equipa e capa editorial |
| **Marcar consulta** | `/marcar/:slug` | Balcão da receção, sala de espera | Paciente agenda a próxima sessão em 30 segundos |
| **Área de cliente / Criar conta** | `/marcar/:slug/conta` | Sala de espera, primeiro contacto | Cria conta por magic link em 10 s, preenche pré-ficha Art. 9.º e acompanha packs |

- **Exportação:** descarregar **SVG** (impressão nítida a qualquer escala), **PNG** de alta resolução e **Cartaz de balcão A5/A6 pronto a imprimir** (CSS `@media print` com nome do gabinete e texto curto em PT-PT).
- **Talão térmico do POS (`thermal-ticket.ts`):** opcionalmente incluir QR/link curto no rodapé do talão para o cliente sair com a marcação da próxima sessão no bolso.

---

## 2. Lote de Robustez e Fluidez UI/UX *(Auditoria Cruzada Argon + Codex)*

### Backoffice (achados Codex)
- **P0 — Agenda:** limpar marcações/recursos em `401/403/404` (não manter dados após perda de acesso).
- **P0 — POS (`/vendas`):** `switchMap` + debounce na pesquisa de paciente e invalidar seleção ao alterar termo (elimina race `A → B → A`).
- **P0 — Artigos:** recuperação de conflito `412` (recarregar versão atual preservando rascunho).
- **P0 — Packs do paciente:** bloquear abertura de ajuste noutro pack enquanto um ajuste está em curso (`adjustBusy()`).
- **P0 — Reagendar consulta:** preservar data/duração escolhidas após `412` em vez de as sobrescrever.
- **P1 — Responsivo & Fluidez:** `inert` + scroll-lock na gaveta móvel (`<1024px`), botão «Tentar novamente» em Pedidos Online e Ficha do Paciente, remover flash de esqueleto na tabela de Pacientes, usar `session.timeZone()` na hora/talões da Caixa, vista diária efetiva na Agenda `<md`, e `tabular-nums` na reconciliação da Caixa.

### Percurso do Paciente (achados Argon)
- **P0 — `/marcar/:slug`:** preservar rascunho/etapa num refresh em mobile + `move(1)` em vez de `step.set(1)` no `tryApplyResume` (foco acessível).
- **P1 — Conversão & Craft:** unificar botões duplicados «Entrar» / «Criar conta» num CTA claro, indicar validade de **15 min / uso único** do magic link, adicionar botão **«Semana seguinte»**, manter cartões de equipamento visíveis com profissional selecionado, e adicionar esqueleto de carregamento no `/marcar/:slug`.
- **P2 — Micro-polimento:** título dinâmico com nome do gabinete em `/marcar/:slug` e `/conta`, alerta se falhar exportação `.ics`, remover duplicação de mensagem após revogação da pré-ficha.

---

## 3. Top 3 Features Diferenciadoras vs. Concorrência em Portugal

### #1 — «Pack Vivo» *(Prioridade máxima — maior ROI + menor esforço)*
- **Base já implementada:** `SessionPackTemplate`, `PatientSessionPack`, `SessionPackLedgerEntry` imutável, criação automática na venda POS e `POST /api/appointments/{id}/settle-pack`.
- **Onda 1 (visibilidade no cliente):** secção **«Os meus packs»** na Área de Cliente (`/marcar/:slug/conta` — saldo, validade, alerta visual «expira em X dias» e botão **«Marcar próxima sessão»** com serviço pré-selecionado) + sugestão de pack elegível na aprovação de marcação.
- **Onda 2 (renovação automática):** definição SMS `pack_expiring` (7 e 1 dia antes) e `pack_low_balance` na outbox persistente (respeitando `SMS-REGRAS-PRODUTO.md`, consentimentos e janela 08:00–21:00) + alerta de packs a expirar na vista **Hoje**.

### #2 — «Agenda que se preenche sozinha»
- Ligar cancelamento de consulta à **Lista de Espera (`SmartScheduling`) + Contraproposta self-service** com notificação automática — o paciente aceita a vaga libertada com 1 toque no telemóvel, sem telefonemas da receção.

### #3 — «Chego já com a ficha feita»
- Destacar o estado da **Pré-ficha Clínica Art. 9.º** (já implementada no portal e no detalhe da consulta) diretamente na vista **Hoje**, para receção e profissional verem quem já preencheu antes de chamar o paciente.
