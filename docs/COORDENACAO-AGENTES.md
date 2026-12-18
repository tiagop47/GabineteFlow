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

### 2026-12-18 — Claude Code (Opus 5.5) + Neon — Frontend fácil de alterar, lote F1 (concluído)

Sem redesenho nem mudança de regras. Árvore principal: formatadores num só sítio (`core/format.ts`, `core/clinic-time.ts`), componente partilhado `<gf-load-error>` (`shared/load-error.ts`, 25 blocos migrados em 15 componentes) e mapa «onde mudar o quê» em `frontend/README.md`. Worktrees integradas em `main`: `fe/split-reports` (`features/reports`), `fe/split-settings` (`features/settings`) e `fe/split-team` (`features/team`), divisão em componentes sem mudança visual. Reservas libertadas. Prova: `npm run lint`, `npm run lint:ui`, `npm run format:check`, `npm run build` (0 erros/avisos), Vitest e gate integral (`scripts/Validar.ps1 -Auto`) no `pre-push`.

### 2026-12-12 — Claude (Opus 5.5, orquestrador) + Claude Sonnet + Neon — Dívida técnica, lote 1 (validação local concluída; gate pendente)

Lote 1, sem alteração de comportamento. Neon: `agenda.ts` (`positionGrid`, `onSlotKeydown`), `booking-editor.ts` (`submit`), `online-requests.ts` (`submitProposal`), `team.ts` (`loadEstablishments`) e teto do lint 5 → 0. Claude Sonnet: `PublicPhotoPng.Normalize`, `XdArticleCatalogMapper.Map`, `AuthenticationService.GetSessionAsync`.
Fora do lote: `SmartSchedulingService`, `XdArticleImportRepository.ImportAsync`, `FiscalProcessor.ReconcileOrphansAsync`, `settings.html` (lote 2, com testes de caracterização primeiro).
Prova: 170 testes Vitest dos 5 specs, 23+6 testes .NET filtrados, build 0/0, CSharpier, `npm run lint` com teto 0. Revisão Opus 5.5 aceitou; GPT-6.3 Astra rejeitou 1 diferença assíncrona em `submitProposal` e 3 menores, todos corrigidos e confirmados na 2.ª volta. `GetSessionAsync` só tem cobertura PostgreSQL: corre no gate integral.

### 2026-12-10 — Codex — Dependências, pesquisa de pacientes e consistência da agenda (concluído)

Âmbito libertado: referências NuGet do backend, pesquisa de pacientes, atividade e atribuições da equipa, atualização de marcações e `AppointmentPreIntakeAsync`. O executor deixou `PUT /api/workspace` para alteração conjunta com o formulário «Gabinete».
Prova: build isolado com 0 avisos/erros, CSharpier em 19 ficheiros, auditoria NuGet.org sem resultados, 42 testes da aplicação + 2 do modelo + 40 da API passaram. A regressão unitária da pré-ficha falhou antes e passou depois. Ficaram por executar 17 casos PostgreSQL, incluindo as regressões de pesquisa e agenda. O orquestrador valida o conjunto no gate integral e acompanha as pendências de runtime e configuração em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).

### 2026-12-13 — Revisão antes do push (via Claude) — Lote 3 (concluído; gate no push)

- **Revisão do Astra 6.2 sobre `origin/main..main`:** HOLD com 13 achados. Fechados com regressões que falham antes: quarentena multi-instância, retoma do atualizador com esquema migrado, pausa do restauro manual, hash fiscal de rascunhos de `origin/main`, deadlock aceitação/edição do gabinete, vaga retirada durante a pesquisa, `Down` de `BirthdaySubmissionEvidence`, retenção de SMS fechados pelo operador, limite de restauro inválido, sinais no `admin-abrir`, colisão de backups, duplo envio no Admin e rascunho recolhido na Agenda Inteligente (Sonnet, Claude).
- **Revisão final (Claude, Carbon, Neon):** 13/13 fechados. Corrigido o que apontaram: uma única linha de pausa e de limite no `.env`, temporário com segredos removido em falha, `backup` recriado após trocar o `.env`, `Off` sem distinção de maiúsculas, limite validado no `gf-clientes retomar` (Devin); controlos de envio e confirmação no Admin, linhas fiscais nulas (Zen); pedido online revalidado sob os locks de profissional, serviço, máquina e colaborador (Neon).
- **Provas:** build sem avisos, CSharpier, Application 517, Api.Integration filtrado 273, Infrastructure.Integration filtrado 247, Admin 292, suites VPS em contentores (atualizador 33 cenários), ESLint/Prettier.
- **Pendências baixas:** downgrade recusado deixa `SmsOperatorDisposition` já revertido (voltar a aplicar `migrate`); restauro manual noutro servidor depende do README; `SaveSettingsAsync` da marcação online não toma `clinic-schedule`.

### 2026-12-12 — Modo noturno (via Claude) — Lote 2 (concluído; gate no push)

- **Guardas de saída (Codex):** 18 rotas com formulário pedem confirmação; «Voltar» cancelado mantém o histórico (`canceledNavigationResolution: 'computed'`, Sonnet). Falta confirmar num browser real.
- **Dívida técnica (Sonnet, Devin):** resíduos do lote 1 (gabinete suspenso nos formulários, proposta obsoleta, PNG com IDAT vazio, ESLint `complexity` como erro); quatro métodos longos do backend divididos. Revisão do Codex: dois caminhos de falha repostos (resolução sem resultado, âmbito sem perfil).
- **Admin web (DeepSeek Flash, concluído pelo Claude):** foco visível, contraste AA, separadores ARIA, botões de copiar e bloqueio do duplo envio.
- **Marcação online (Sonnet):** pedido público, contraproposta, aceitação e aprovação tomam o lock `clinic-schedule`.
- **`gf-clientes` (Devin):** sem o defeito de retoma do `atualizar.sh`; SIGHUP sai com 129.
- **SMS (Codex 6.1, duas revisões do Codex 6.2):** fecho sem reenvio com confirmação das mensagens exatas, reconciliação presa ao lock da empresa, pausa persistente após restauro, data XD só com identidade única, `Down` com lock. Em aberto (decisão de produto): um SMS enviado depois da cópia com outra janela ou data pode repetir-se após o restauro; troca de servidor XD na mesma ligação.
- **Adiado:** índice da pesquisa por telefone (as correções SMS já trouxeram duas migrations nesta noite).

### 2026-12-12 — Modo noturno (via Claude) — Lote 1 (concluído; gate no push)

- **Dívida técnica, lote 1 (`6f020ef`):** revisto pelo Neon sem regressões; os bugs antigos que encontrou seguem para o lote seguinte.
- **UX-09 (Sonnet):** Definições (tipos) e Marcação online (serviços) deixam de mostrar o estado vazio quando a carga falha; os restantes ecrãs já recuperavam.
- **VPS (Devin, revisto pelo Claude):** `atualizar.sh` retoma com serviços parados e pára de facto após rollout interrompido; retenção local só apaga com o hash da cópia protetora confirmado.
- **Fiscal e fuso (Devin, revisto pelo Claude):** referência de linha nula omitida para manter o hash de payloads antigos; lock `clinic-schedule` partilhado entre mudança de fuso, horários e marcações. Resíduo: a marcação online ainda cria marcações sem esse lock.
- **Guiões de aceitação (MiMo):** `ACEITACAO-RECECAO.md` e `ACEITACAO-TELEMOVEL.md`.
- **Exportação RGPD e saúde das comunicações (Devin):** verificados sem bug (Receção tem sempre `Finance.Read`; sem corrida demonstrável).

### 2026-12-11 — Codex, Devin e Neon (via Claude) — Ronda 4 (concluído; gate no push)

- **SMS (`fix/sms-submission`):** migration `RecordOutboxSubmissionStart`; recuperação só devolve à fila envios que nunca começaram; aniversário reagendado após correção da data; quarentena dos SMS restaurados; troca de conta uSendit bloqueada com envios por resolver.
- **VPS (`fix/vps-ops`):** `atualizar.sh` recupera em HUP/INT/TERM; retenção remota só apaga após conferir o sha256; `gf-clientes redes`; `CONNECTION LIMIT` por papel.
- **Dados (`fix/data-api`):** `POST /api/patients/search`; colisões de chave XD recusadas; nota de crédito com IDs de linha Moloni; mudança de fuso recusada com horários ou marcações futuras.
- **Estado (`fix/state-columns`):** migration `PersistDomainStateAndUniqueness` (`StaffMember.RemovedAtUtc`, `Patient.CreatedOnline`, índices únicos de `ProofSequence` e `lower(CustomerKey)`).
- **Provas:** suites backend em PostgreSQL descartável e frontend completos; teste do agente de backup deixou de poder encravar.
- **Em aberto:** aceitação real (VPS, uSendit, Moloni); suites `backup-agent`/`atualizar` só correm no gate; preenchimento histórico depende da auditoria ainda conservada.

### 2026-12-11 — Neon (4 executores, via Claude) — Ronda 3 e revisão independente (concluído; gate no push)

- **API/UX:** aviso de notificação no cancelamento/reagendamento (UX-AGENDA-1), papel ao criar funcionário (UX-LID-1), reagendar visível e com troca de profissional (UX-AGENDA-7).
- **Qualidade:** colunas próprias para os totais da liquidação de packs (migration `SessionPackLedgerSettlementSnapshot`), Máquinas só em `/equipamentos` (UX-LID-6), «Vender pack» na ficha (UX-PAT-5), avisos de complexidade 29 → 5.
- **Revisão de `dcaa9d5`:** bloqueador corrigido (trocar o modelo de lembrete já não mata os lembretes planeados); cerca de envio revalida SMS/aniversários e modelo ativo; XdSync central; anonimização dos pagamentos de marcações; logout com confirmação; navegação com alterações por guardar; NIF na pesquisa.
- **Angular 22.3** (TypeScript 6.0); override `beasties` retirado.
- **Por fazer:** membro removido e ficha criada online dependem de auditoria apagável pela retenção (precisa de coluna própria); papel Receção de quem já tem perfil de agenda continua marcável (decisão de produto); pesquisa por telemóvel sem índice.

### 2026-12-10 — Codex (2 executores, via Claude) — Ronda 2 da análise de 10/12 (concluído)

- **Backend:** «Não enviar» revalida a automação antes do envio; `SCHEDULE_OK` sem estado e estados desconhecidos ficam `Unknown` com código fixo; custo SMS em `long` e quota sem transbordo; duplicado online com dependências fica ativo; repetição de venda resolve a chave sob o bloqueio do dia; repetição de liquidação de pack valida o pack e devolve os totais originais; anonimização limpa notas administrativas, descrições de caixa manuais e motivo de anulação; purga limpa o tracker por lote.
- **Dívida:** os totais da liquidação ficam em JSON na coluna `Reason` dos movimentos `Consume` (sem migration; ocultos na lista). Passar a coluna própria na próxima migration.
- **Frontend:** UX-AGENDA-9/10, UX-HOR-1/2, UX-AI-1, UX-HOJE-1, UX-LID-8/9, UX-SIGN-2, telefone no POS, gravação do gabinete na Equipa após falha da sessão, aviso das Comunicações reavaliado. UX-PAT-5 e UX-LID-6 ficam por fazer.
- **Provas locais:** build sem avisos; Domain 218 e Application 484 testes; CSharpier limpo; Vitest 107 ficheiros; lint 0 erros (29 avisos, teto igual); lint:ui, format:check e build Angular limpos. Testes PostgreSQL/MariaDB escritos e compilados. Gate de 10/12: 3 falhas de integração corrigidas nos testes (limite de 1000 créditos nas tarifas; seed com a auditoria `Patient.CreatedOnline` do portal; teste de repetição com telemóvel próprio, porque partilhava o intervalo de envio do cenário «contact»); `Infrastructure.Integration.Tests` 251 passam.
- **Dependência:** override `beasties` 0.5.7 (`css-what` 8.1.0); ver ESTADO-PRODUTO.

### 2026-12-10 — Claude (Opus 5.5, orquestrador) — Correções da análise de 10/12 (validação local concluída; gate pendente)

Integrado na árvore principal, sem commit: vendas (janela UTC, bloqueio do paciente, exportação), XD (arquivo, licença, email), SMS (data do aniversário na barreira final), frontend (troca de gabinete, saída, guardas, 28 itens UX das áreas A/B, pesquisa de clientes só em memória), deploy (PostgreSQL 18.7, logs do PostgreSQL legado, Docker ≥ 28, imagens `aspnet:10.0.16`).
Provas locais: build da solução sem avisos; Domain 218 e Application 479 testes; frontend 1587 testes (107 ficheiros), lint 0 erros/29 avisos, `lint:ui`, `format:check`, build Angular e CSharpier limpos. `[PostgresFact]`/MariaDB das regressões não executados (sem base de testes).
Por fazer: gate integral (contentores), filtro de URI no Caddy e pesquisa `GET /api/patients/page` com termo no URL, migration `SubmissionStarted` (SMS, por decidir), `PUT /api/workspace` (nome/fuso fora do líder), REINDEX dos GIN trigram após 18.7 nas VPS, telemóvel físico.

### 2026-12-09 — Codex — Recuperação de envio, foco e pesquisa de vagas (concluído)

Âmbito libertado: recuperação, teclado e pesquisas Angular. Opus 5.5 colaborou na solução; novas sessões Codex e Opus fizeram revisão cruzada. Codex revalidou os ajustes finais sobre `4cd2e89` e alterações locais: 76 testes Angular, nove cenários Edge com API simulada e build Angular de produção. Gate integral e aceitação em telemóvel físico pendentes.

### 2026-12-09 — Codex — Percurso móvel da marcação pública (concluído)

Âmbito libertado: seleção de horário, revisão, comprovativo Angular e quatro referências móveis. Opus 5.5 reviu o percurso; Codex validou sobre `4cd2e89` com as alterações locais: 70 testes Angular, 15 cenários Edge com API simulada e build Angular de produção. Gate completo e aceitação em telemóvel físico pendentes.

### 2026-12-09 — Codex — Recuperação da marcação pública e foco da gaveta (concluído)

Âmbito libertado: marcação pública, shell Angular e regressões. Codex validou sobre `4cd2e89` com as alterações locais: 93 testes Angular dirigidos e 29 cenários Edge com API simulada, incluindo 390/1440 px na recuperação. Gate completo e aceitação em telemóvel físico pendentes.
