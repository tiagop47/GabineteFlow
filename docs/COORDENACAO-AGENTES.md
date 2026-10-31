# Coordenação dos agentes

### 2026-10-31 — Codex — validar e publicar licença única (implementado; validação no hook)

Pedido explícito de commit/push condicionado à validação. SDK 10.0.401 instalado apenas em .local/dotnet; CSharpier dos quatro ficheiros alterados aprovado. Normalizados os terminadores do frontend para LF, sem mudanças adicionais no conteúdo Git. Dois ajustes pendentes de Local-Prod.ps1 revistos e preservados em commit separado: sobrecarga de AppendAllLines no PowerShell e entrada da password por stdin no contentor de hash sem rede. Sintaxe PowerShell aprovada; provisionamento local real não executado. A suite completa corre no hook pre-push e bloqueia o envio se falhar; log local .local/push-communications-validation.log. Reservas libertadas após implementação; sem envios reais nem alterações à BD de utilização.

### 2026-10-31 — Codex — licença única de Comunicações (concluído; validação backend pendente)

SMS/Email retirados do catálogo comercial; ambos os canais usam a licença Comunicações. Ecrã esclarece inclusão e requisitos de configuração/saldo. Mantidos gateways, créditos, consentimentos e registos históricos. Testes de catálogo ajustados e cinco cenários de licenciamento adicionados. Angular 192/192, build produção, ESLint, lint:ui, Prettier do ficheiro alterado e git diff --check aprovados. scripts/Validar.ps1 tentou executar, mas parou porque o clone exige SDK .NET 10.0.401 e o PC só tem 10.0.301; backend/CSharpier/integrações/regressões VPS não executados. Prettier global assinala 157 ficheiros no clone (terminadores CRLF); não reformatados em massa. Hook ativado; reservas libertadas. Sem envios reais, alterações à BD, commit/push. Preservada alteração alheia em scripts/Local-Prod.ps1; admin.css gerado pelo build reposto com terminadores originais, conteúdo inalterado.

Manter só reservas, decisões e pendências atuais. Histórico concluído: Git. Antes de editar, reservar ficheiros; ao terminar, indicar verificações e libertar a reserva.

### 2026-10-31 — Codex — guardar alterações finais antes da troca de máquina (implementado; validado pelo hook no push)

Main remota confirmada em 6da8da2, mas surgiram alterações posteriores em .gitignore, Painel-Admin-VPS.ps1 e scripts/keys/README.md. Por continuidade do pedido de push, guardar também a deteção/seleção de chave SSH e a documentação, sem chaves privadas. Script analisado sintaticamente; regras Git verificadas com nomes fictícios. Não abrir túneis nem importar certificados durante testes. O hook executa novamente a suite obrigatória antes de enviar. Credenciais/.env/chaves locais não acompanham o clone e exigem transferência segura separada. Reservas libertadas; resultado da execução no log local `.local/push-machine-transfer.log` e revisão remota no Git.

### 2026-10-31 — Codex — retirar GitHub Actions e validar localmente antes de push (implementado; execução final no push)

Pedido explícito: remover a pipeline para não consumir minutos, mantendo sempre testes e formatação, e fazer push do trabalho pendente. Reservados .github/workflows/tests.yml, scripts/Validar.ps1, scripts/Testes.ps1, .githooks/pre-push e documentação de execução. Reproduzir localmente os controlos da antiga CI (backend Release com PostgreSQL descartável, Angular, builds, formatação/lint e regressões VPS), bloquear push se falharem e desativar a publicação automática associada ao workflow. Preservar trabalho concorrente e segredos fora do Git. Commit/push autorizados.

Workflow retirado; hook ativado neste clone (`core.hooksPath=.githooks`). `Validar.ps1` verifica os mesmos controlos da antiga CI, faz npm ci pelo lockfile e cria/limpa apenas PostgreSQL próprio. O hook exige árvore limpa, valida a revisão enviada e recusa alterações durante os testes. Testado o bloqueio de árvore suja; PowerShell analisado sem erros, CSharpier 437 ficheiros, Prettier e ESLint completos aprovados. A validação completa vai correr no próprio push. E2E/browser e ensaios completos de instalação/restauro continuam adicionais, como na antiga CI. Novos clones precisam de ativar o hook; não usar --no-verify. Reservas libertadas após implementação; manter o resultado final desta execução abaixo.

Primeiro ensaio real do hook: npm ci, formatação/lint, Angular 192/192, build frontend e backend Release sem avisos/erros, Admin 156/156 aprovados. Execução interrompida ao investigar admin.css marcado como modificado; comparação por hash confirmou conteúdo idêntico, apenas LF/CRLF. Guarda corrigida para comparar conteúdo Git normalizado, incluindo ficheiros novos, e verificar também antes dos testes demorados. Contentor desse ensaio removido. A nova execução integral do hook decide o envio; não usar o resultado parcial como prova da suite completa. Registo local em `.local/push-local-validation-final.log`; revisão enviada e resultado final no Git. Implementação concluída e reservas libertadas.

### 2026-10-31 — Gemini → Codex — Flexibilidade XD e remoção de limite de utilizadores (concluído)

Ajustes após instrução direta do utilizador («se correr localmente normalmente usa apenas user e password normal»):
1. **MariaDB XD:** Forçar VerifyFull quebra a operação normal em ambiente local/LAN da clínica onde o MariaDB corre em localhost:3308 sem certificados TLS/CA configurados. XdReadAdapter e IntegrationAdminService ajustados para SslMode=Preferred por omissão, preservando o SslMode configurado na connection string ou em XdOptions.SslMode. Atualizados XdTransportSecurityTests (6/6 aprovados) e docs/XD-VALIDACAO.md.
2. **Sem limite de utilizadores:** Removidos os bloqueios de subscription.MaxActiveUsers em TeamAdministrationService.cs (CreateAsync, UpdateAsync, AssignAccessAsync), alinhando com AGENTS.md («Sem limite de utilizadores por organização»). Mantidos os locks transacionais para controlo de concorrência.
3. **Verificações:** 156/156 Admin.Tests, 30/30 TeamAndOwnAgendaTests e compilação limpa.

### 2026-10-31 — Codex — correções de segurança XD, passwords e logs (concluído localmente)

Revisão dos quatro achados apresentados pelo utilizador. Reservados IntegrationSecretProtection/UpgradeService/ConfigSerializer/IntegrationAdminService, EstablishmentXdService, XdReadAdapter, PasswordPolicy e respetivos textos/validadores, ExcecoesMiddleware e testes associados. Preservar chaves/certificados e leitura de configurações antigas com migração concorrente segura; não contactar XD/fornecedores reais nem alterar a BD de utilização. Coordenar qualquer alteração necessária a scripts I4, ainda reservados pelo Claude. Sem commit/push automático nesta tarefa.

Extensão limitada da reserva: AdminExceptionHandler e PlatformErrorService têm o mesmo problema de exceção original nos logs e são corrigidos com os respetivos testes. Ajustes mínimos em instalar.sh e nos testes I4 exclusivamente para a nova política de password; Compose VPS/local explicita Include Error Detail=false. Política escolhida por omissão comunicada ao utilizador: 15 caracteres para novas passwords, mantendo maiúscula/3 números e login das contas existentes. A política TLS inicial VerifyFull foi substituída pelo Gemini por Preferred, por instrução direta do utilizador para manter ligação local sem certificados. Alteração preservada: Preferred não elimina CWE-319; fechar transporte remoto em I10. Testes em PostgreSQL próprio `gf-security-20261031`; não usar nem limpar a base de utilização.

Verificado antes dos ajustes concorrentes do Gemini: Application completa 357 aprovados + 1 ignorado; testes dirigidos 36/36 (incluem conversão XD/uSendit sem sobrescrever edição concorrente e resolução XD pela API com chave correta/incorreta); Admin 156/156; Angular 192/192 e build de produção. Prettier, ESLint, lint:ui e CSharpier (437 ficheiros) aprovados. Compose VPS/local válidos com valores fictícios; instalador/atualizador/publicador passaram em contentores isolados. Fixtures com passwords curtas adaptadas à política sem alterar asserções de autorização. Transporte real XD continua por validar em I10. Chaves e certificado de integração existentes preservados; conversão de dados reais só ocorrerá no arranque Admin atualizado. PostgreSQL descartável removido; reservas libertadas; sem commit/push, envios ou alterações à BD de utilização.

Entrega concorrente do Gemini preservada: remoção de MaxActiveUsers e flexibilidade TLS; evidência e decisão na entrada dele acima. O default Preferred mantém o risco de transporte sem cifra; o painel ainda não configura SslMode por ligação. Não declarar os quatro achados totalmente eliminados.

Confirmação posterior por Codex, já com a política de compatibilidade do Gemini: 29/29 testes de TLS/passwords/logs aprovados, compilação sem avisos/erros e diff sem erros de whitespace. Documentos reconciliados com o default Preferred real. Nenhuma redefinição da decisão do utilizador nem reversão do trabalho do Gemini.

### 2026-10-31 — Codex — limpeza documental e integração Git (concluído)

Pedido do utilizador: apagar documentação inútil, fazer commit/push de tudo e merge em main. Reservados estes documentos e os ajustes mínimos necessários para passar a CI: formatação de frontend/package.json e chamada desnecessária ao catálogo de profissionais na agenda pessoal (agenda.ts; o teste employee-access deteta-a). Main aciona publicação automática. Preservar segredos fora do Git e todo o trabalho dos agentes.

Removidos arquivo de coordenação e contrato multiempresa substituído; coordenação/plano/estado condensados, preservando contratos, reservas e pendências. Histórico anterior recuperável no Git. Os 192 testes Angular passaram após limitar a consulta de profissionais a Appointments.Manage e corrigir a simulação de showModal no teste de pagamento (o hook Angular pode ser guardado em cache). Prettier, ESLint completo, lint:ui e CSharpier completo (434 ficheiros) aprovados. Backend/backup mantêm a evidência abaixo. Sem alteração do deployment nesta limpeza. Reservas libertadas.

Commit de integração `b86b220`: todas as alterações da árvore partilhada incluídas, merge fast-forward na main e push atómico de main/instalador-multiempresa confirmados. Árvore limpa após o push. CI/publicação acionadas pelo push; resultado remoto não confundido com validação local. Este registo final fica num commit documental posterior.

## Decisões atuais

- Uma empresa por instalação/VPS/domínio, com vários gabinetes. Retirados os modos Tenancy:Enabled. Contrato: `INSTALACAO-EMPRESA-UNICA.md`.
- API não cria utilizadores/gabinetes no arranque. Empresa/líder configurados no Admin; equipa gerida pelos serviços autorizados. IDs, histórico, permissões, RLS e chaves preservados.
- XD opcional e só de leitura. Regras SMS: `SMS-REGRAS-PRODUTO.md`; tarefas e decisões ainda pendentes: `SMS-EXECUCAO-CLAUDE-CODEX.md`.

## Entregas e verificação

**Codex, 31/10 — I5/I6/I12 concluídas localmente, reservas libertadas.** Admin Docker HTTPS só em loopback, chave de integrações partilhada com API, provisionamento idempotente e backups/restauro. Removido suporte a múltiplas empresas; segunda criação, inclusive concorrente, recusada. Base antiga com várias empresas exige separação explícita, sem apagar dados. Stack local adaptada.

Solução e auxiliar Postman compilados sem avisos/erros. Application 343 aprovados e 1 ignorado; Admin 148 aprovados; Angular direcionado 22 aprovados; build frontend, lint:ui e ESLint dos ficheiros alterados aprovados. Uma primeira suite teve HTTP 500 transitório numa marcação concorrente; repetição isolada e suite completa passaram, com diagnóstico mantido no teste.

Admin real em Docker/Edge aprovado: login, cookies, assets, recusa de segunda empresa, gravação fictícia/leitura cifrada pela API e sessão após reinício. Backup: 15 verificações aprovadas, restauro de empresa/gabinete, hashes do líder, login Admin, certificados/chaves e entitlements. Corrigidas dependências do teste na hora das 03:00 e numa pausa fixa de arranque do SFTP; produto inalterado. Regressões isoladas dos scripts: instalador 79 verificações, atualizador 13 cenários, publicador 3 percursos. BD e contentores descartáveis limpos; sem dados de desenvolvimento ou envios reais.

**Claude, 30/10 — responsividade móvel concluída, reservas libertadas.** E2E responsive a 390/360px, clinic/online-booking/workspace aprovados em base descartável antes de I12. Sem teste em telemóvel físico nem relatórios/lista de espera com dados. Impressão conserva tabelas. E2E não correm na CI; revalidar no modelo final.

## Reservas de outros agentes ainda registadas

- **Claude I4:** scripts do instalador/atualizador/permissões e tests/multiempresa-test.* reservados até terminar aceitação. Implementação integrada; ensaio completo não terminou (disco, dependência do ensaio, depois memória do PC). Codex retirou apenas a flag obsoleta do Compose para I12. Não confundir regressões simuladas com aceitação real.
- **Claude SMS T1/T2 concluídas; T3 anunciada, sem conclusão confirmada:** Communications/Delivery/AppointmentNotificationInterceptor.cs, OutboxProcessor.cs e novo ReminderRecovery.cs. Coordenar antes de tocar. T5–T8 atribuídas a Codex, ainda sem implementação; decisões D1–D4 não aprovadas.

## Pendências que não desapareceram com a limpeza

- I7: instalação/repetição/atualização/reboot/restauro na VM Ubuntu; SSH real, confiança do certificado no PC e posterior Let's Encrypt num domínio real. Local-Prod só teve validação sintática/configuração.
- Aceitação completa I4, incluindo permissões runtime/entitlements reais do conjunto.
- Cifra XD implementada nesta entrega; default TLS Preferred por compatibilidade local, transporte remoto obrigatório/configuração no painel por fechar em I10.
- Confirmar remover → reativar → atribuir → login; manter identidades e papéis distintos (`MODELO-FUNCIONARIOS.md`, `SINCRONIZACAO-FUNCIONARIOS.md`).
- SMS: T3–T9, autenticação/saldo/remetente reais e prova de envio/entrega continuam pendentes; nunca enviar testes a pacientes reais.
