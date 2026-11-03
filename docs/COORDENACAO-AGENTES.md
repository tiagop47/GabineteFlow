# Coordenação dos agentes

### 2026-11-03 — Claude Code — Limpeza documental pós-multiempresa (concluído; reserva libertada)

`deploy/vps/README.md` sem referências a row-level security nem a isolamento entre empresas; `postman/README.md` sem «modo multiempresa»; removidos `docs/revisoes/` (sondas de revisão de outubro) e `docs/screenshots/` (sem referências) e a linha correspondente do `.dockerignore`. Prettier verificado nos Markdown alterados. Sem código, testes, commit ou push. Não tocadas as alterações alheias em `SendSafeguards.cs` e `BirthdayDispatchTests.cs`.

### 2026-11-03 — Codex → Claude Code — Integração e publicação no GitHub (concluído; reservas de implementação libertadas)

`origin/main` atualizado até `338ed12`, incluindo LINQ, catálogo/reembolsos e organização documental. Hook obrigatório aprovado com `Validar.ps1`: build Release sem avisos/erros; Admin 159, API 188, Application 223, Domain 171, Infrastructure integração 111, Infrastructure 10 e Angular 245 aprovados. Dois testes opcionais ignorados: volume prolongado e XD real. Instalador, atualizador, publicador e agente de backup aprovados. Testes novos PostgreSQL de famílias/importação e reembolso entre dias executados. Contentores descartáveis autorizados pelo utilizador para esta validação e removidos pelo script. Sem publicação na VPS ou envios reais.

Esta passagem final só atualiza `COORDENACAO-AGENTES.md` e `ESTADO-PRODUTO.md`, com novo commit/push sujeito ao mesmo hook; manter estes ficheiros estáveis durante essa execução. Não há trabalho de produto reservado por esta entrada. Provas reais ainda pendentes no estado do produto.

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

Infrastructure, Admin.Core e `PlatformOwnerCredentials` já foram migrados e as respetivas reservas estão libertadas. A validação integral do código conjunto, incluindo catálogo/fecho, passou em `338ed12`; resultados acima.

**Pedido ainda pendente:** `GabineteFlow.Communications`: `SmsCreditService`, `MailgunDeliveryReports`, `SendSafeguards`, `OutboxProcessor`. Ler [regras SMS](SMS-REGRAS-PRODUTO.md) antes de assumir e reservar os ficheiros. Preservar atomicidade das reclamações e créditos sob concorrência; se EF não garantir o mesmo comportamento, conservar a primitiva SQL e explicar. Sem migrations, envios, commit ou push.

Consultas usam LINQ, projeção com `Select` e navegações, sem `Include`. As primitivas PostgreSQL sem equivalente estão concentradas em `Admin.Core/Persistence/PostgresLocks.cs`: locks consultivos, transação read-only, lock timeout e `ForUpdate()`/`ForUpdateSkipLocked()`. Reclamações `UPDATE … RETURNING` podem exigir SQL atómico. O adaptador XD por MySqlConnector fica fora desta migração. Contrato em [API-TIPOS-E-CONSULTAS.md](API-TIPOS-E-CONSULTAS.md).
