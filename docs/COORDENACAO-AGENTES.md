# Coordenação dos agentes

Manter só reservas, decisões e pendências atuais. Histórico concluído: Git. Antes de editar, reservar ficheiros; ao terminar, indicar verificações e libertar a reserva.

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
- TeamAdministrationService ainda aplica MaxActiveUsers, contrariando a regra de utilizadores ilimitados.
- Configuração XD ainda guarda password sem cifra em EncryptedConfiguration; rever antes da ligação privada I10.
- Confirmar remover → reativar → atribuir → login; manter identidades e papéis distintos (`MODELO-FUNCIONARIOS.md`, `SINCRONIZACAO-FUNCIONARIOS.md`).
- SMS: T3–T9, autenticação/saldo/remetente reais e prova de envio/entrega continuam pendentes; nunca enviar testes a pacientes reais.
