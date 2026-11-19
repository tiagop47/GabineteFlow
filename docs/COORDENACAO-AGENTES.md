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

### 2026-11-19 — Ronda 2 — Polimento UI (em curso)

`wt/ui2`: `frontend/src/app/features/online-booking/` (homepage, formulário, disponibilidade e elementos comuns). Coordenar antes de editar nessa área. Provar regressões com dados sintéticos e validar a apresentação no browser.

### 2026-11-19 — F1 T1 — Resolução e autorização (em curso)

`wt/f1a`: resolução de gabinete e destino público, leitores de acesso/licença em Admin.Core e Infrastructure, abstrações e `TenantContext` em Application, branding e repositório de marcação. Regressões de âmbito, autorização, licença, revogação e slugs legados conforme o [contrato F1](PLATAFORMA-MULTIEMPRESA.md#f1--divisão-em-tarefas).

### 2026-11-19 — F1 T2+T3 — Propriedade, RLS, papéis e unidade de trabalho (em curso)

`wt/f1b`: unidade de trabalho em Infrastructure, repositórios de clínica e Agenda Inteligente, administração da equipa e testes da unidade de trabalho. Coordenar passagem para configurações, migrations e papéis runtime com T1. Provar âmbito transacional, pool, rollback e isolamento sob logins efetivos.

### 2026-11-15 — Claude Code — Configuração de máquinas e serviços (em curso, aceitação pendente)

O backend e a UI foram integrados. A reserva de `frontend/src/app/features/settings/` do lote de máquinas foi explicitamente mantida até validação do utilizador. Confirmar a libertação com o dono antes de editar essa área. Aceitação e regressão visual em [estado do produto](ESTADO-PRODUTO.md#auditoria-uiux-de-07112026).
