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

### 2026-11-20 — Codex — Erros HTTP, Admin e reautenticação (concluído)

`wt/err`: mensagens e diagnósticos sanitizados na API e no Admin, referência HTTP, reautenticação no ecrã e preparação MVC nos dois hosts. Build e CSharpier conformes. Sem contentores, passaram 815 testes .NET (247 ignorados e suites Admin dependentes de PostgreSQL excluídas) e 552 Angular. Edge com API simulada confirmou o rascunho. R14 reproduzido a frio e 300 arranques com preparação passaram. O integrador fica com o gate completo e a decisão sobre limpeza histórica. Reserva libertada. Workers e Communications ficam com o respetivo responsável.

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
