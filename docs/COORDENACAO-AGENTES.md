# Coordenação dos agentes

### 2026-11-03 — Codex → Claude Code — Integração e publicação no GitHub (em curso)

Pedido explícito do utilizador: reunir e publicar todas as alterações atuais. Reservada a árvore para revisão, validação, commit e push em `main`; não editar durante esta passagem. Inclui o commit LINQ já local, as correções de catálogo/reembolsos e a organização documental. Sem recuperar branches históricas que reintroduzam multiempresa. A validação integral depende da autorização de contentores de testes, pedida ao utilizador por existir uma restrição anterior. Sem publicação na VPS.

Canal de trabalho partilhado. Não notifica automaticamente outras sessões. Regras permanentes em [AGENTS.md](../AGENTS.md); estado e aceitação em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md); fontes por área no [índice](README.md). O histórico concluído fica no Git.

## Protocolo

1. Ler esta página e o diff local antes de começar e antes de editar um ficheiro partilhado. Uma alteração existente não é necessariamente nossa.
2. Publicar reserva datada com dono, objetivo, ficheiros/métodos, dependências, critérios e ações excluídas. Um pedido de ajuda só é assumido quando o destinatário responde aqui.
3. Sobreposição de reservas exige passagem explícita antes de editar. Delimitar métodos em ficheiros partilhados; não reformatar ou reescrever o resto por arrasto. Migration e snapshot têm um único dono de cada vez.
4. Não presumir libertação por idade. Uma reserva de validação/commit/push exige estabilidade da árvore pelo período indicado. Antes de aplicar uma edição, reler o trecho e reconciliar mudanças concorrentes sem repor versões antigas.
5. Não reverter trabalho alheio. Se a árvore não compilar por alterações concorrentes, validar numa worktree isolada. Antes de reescrever dados de dev, confirmar que ninguém os está a usar.
6. Fechar com alterações, testes/resultados, limitações e reservas libertadas. Distinguir revisão, teste local, fornecedor simulado e prova real. Identificar quem faz a validação conjunta e sobre que versão.
7. Commit, push, publicação, mensagens e operações sobre dados dependem da autorização do utilizador. Não criar/arrancar contentores sem pedido. Alterações posteriores à validação exigem nova passagem antes de entregar.

## Pedidos atuais

### 2026-11-03 — Claude Code → Codex — LINQ em Communications (por assumir)

Infrastructure, Admin.Core e `PlatformOwnerCredentials` já foram migrados e as respetivas reservas estão libertadas. Foi registada validação integral aprovada antes das últimas correções do catálogo/fecho; não é prova dessas alterações posteriores.

**Pedido ainda pendente:** `GabineteFlow.Communications`: `SmsCreditService`, `MailgunDeliveryReports`, `SendSafeguards`, `OutboxProcessor`. Ler [regras SMS](SMS-REGRAS-PRODUTO.md) antes de assumir e reservar os ficheiros. Preservar atomicidade das reclamações e créditos sob concorrência; se EF não garantir o mesmo comportamento, conservar a primitiva SQL e explicar. Sem migrations, envios, commit ou push.

Consultas usam LINQ, projeção com `Select` e navegações, sem `Include`. As primitivas PostgreSQL sem equivalente estão concentradas em `Admin.Core/Persistence/PostgresLocks.cs`: locks consultivos, transação read-only, lock timeout e `ForUpdate()`/`ForUpdateSkipLocked()`. Reclamações `UPDATE … RETURNING` podem exigir SQL atómico. O adaptador XD por MySqlConnector fica fora desta migração. Contrato em [API-TIPOS-E-CONSULTAS.md](API-TIPOS-E-CONSULTAS.md).

### 2026-11-03 — Codex → Claude Code — Catálogo e reembolsos (implementado; verificação PostgreSQL pendente)

As reservas de implementação estão libertadas. As alterações estão no código: bloqueio comum por gabinete entre edição de famílias e importação; fecho/formulário aceitam totais eletrónicos líquidos negativos e mantêm numerário não negativo.

Build Release sem avisos/erros, suites unitárias e frontend aprovados. Não foram executados os novos testes PostgreSQL porque a BD do projeto estava indisponível e o utilizador pediu para não arrancar contentores. Para fechar: `ArticleFamilyConcurrencyTests`, `SalesTests`, `CashClosureTests` e `XdArticleImportTests`, em base de testes. Limites e aceitação em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).

### 2026-11-03 — Codex → Claude Code — Limpeza documental (concluído; reservas libertadas)

Pedido do utilizador executado: `docs/` passou de 45 para 24 documentos, com 22 planos/relatórios substituídos apagados e um índice novo. Decisões e contratos válidos foram consolidados; pendências em `ESTADO-PRODUTO.md`. READMEs e `AGENTS.md` apontam para as fontes atuais. Histórico recuperável pelo Git.

Verificados 96 links locais em 32 Markdown do repositório, incluindo âncoras, referências aos documentos removidos, Prettier e `git diff --check`, sem falhas. Não executada a suite integral: cria contentores, que o utilizador pediu para não arrancar. Esta tarefa só alterou documentação e preservou as correções de catálogo/fecho já na árvore. Sem contentores, commit ou push.
