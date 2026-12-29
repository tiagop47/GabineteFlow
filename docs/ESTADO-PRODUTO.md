# Estado e aceitação de produção

[Contratos e procedimentos](README.md). O estado do repositório não prova atualização da instalação em uso.

**Resumo.** Uma empresa por instalação, vários gabinetes. A [Agenda diária](ESCALABILIDADE-UBUNTU.md#agenda-diária-após-o-agrupamento) foi medida no Ubuntu. Continuam por provar o isolamento entre clientes numa VPS, o restauro e os percursos com pessoas e dispositivos reais. Ver [aceitação](#falta-fechar-antes-de-aceitar-a-instalação) e [prioridade de retenção](#pack-vivo--onda-2-prioridade-máxima).

## Épico: plataforma multi-instância e presença pública

| Bloco | Estado | Prova em falta |
| --- | --- | --- |
| Homepage `/g/:slug`, perfil público, serviços flexíveis e máquinas publicáveis | integrado | PostgreSQL (persistência e publicação), regressão visual da Configuração a 390/1024 px, gate e aceitação humana |
| Agenda Inteligente reativada | integrado | PostgreSQL, incluindo aprovação concorrente |
| Polimento UI | integrado | Regressões e aceitação em browser/telemóvel |
| Operação multi-cliente · `compose.plataforma.yaml` + `compose.cliente.yaml`, base+papel e rede por cliente, Caddy por host | integrado | Dois clientes sintéticos isolados na mesma VPS de teste, papéis sem acesso cruzado, isolamento de rede entre `app` e `admin` |
| Operação multi-cliente · scripts `gf-clientes` (novo, atualizar em massa, suspender, remover, backup/restauro por base) | integrado | Prova real em `postgres:18.6` (`swap_databases` com `ALTER DATABASE ... RENAME TO`, `pg_restore --single-transaction --role` com dump real e isolamento de papéis), VPS Ubuntu 24.04/Debian 12–13 (`sudo` com `Defaults use_pty`, ACME, túnel SSH e queda de ligação) e gate completo `Validar.ps1` |
| Acesso por túnel SSH com seleção de cliente (`Painel-Admin-VPS*.ps1`) | integrado | Ensaio real em VPS Linux (loopback, chave SSH, fecho limpo por EOF com `sudo`, sem segredos SMS locais) |
| Migração da VPS atual para o layout multi-instância | por fazer | Backup verificado, corte e reversão ensaiados; autorização do utilizador |
| Fotografias e cartões de máquinas em `/marcar/:slug` (armazenamento interno) | integrado | Confirmar o percurso de publicação por gabinete, restauro, concorrência com indisponibilidade e aceitação por teclado e em telemóvel físico |
| [Contrapropostas de horário na Área de cliente](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4) | integrado | PostgreSQL descartável já cobriu titularidade, repetição e concorrência por uma vaga. Falta testar aceitação simultânea com expiração/recusa e aceitar o percurso numa instalação |
| Open Graph, título e descrição no HTML inicial e HTTP 404 real em `/g/:slug` | integrado | Confirmar na VPS a resposta HTTP e o HTML inicial para endereços válidos e indisponíveis |
| PWA instalada e separação das páginas públicas | implementado; prova local em 05/12/2026 | Metadados iOS estáticos, ícone C e 72 ecrãs de arranque; HTTP público/staff (42 casos), 29 unitários e capturas Edge standalone em `.local/pwa-nativa/after2/`. Falta gate integral e aceitação em HTTPS na VPS: instalação WebAPK, barra de estado/arranque iOS, teclado e rotação em aparelhos reais ([checklist de telemóvel](ACEITACAO-TELEMOVEL.md)). |
| Arquitetura de integrações ERP (só documento) | por fazer | Revisão do contrato |
| [Faturação certificada via Moloni](FATURACAO-MOLONI.md) (módulo `Invoicing`) | F1 integrado, inerte: nenhum fornecedor registado em produção | Antes da F3: limitar a verificação de rascunhos órfãos, `Blocked` quando a configuração muda, tolerância de leitura após o rascunho, tentativa nunca enviada volta a `Pending`, anulação com rascunho desconhecido sem fim, testes de cerca entre processadores e de repetição concorrente, `app-runtime-role.sql` reaplicado nas VPS existentes. F2–F6, decisões D1–D5 e respostas da Moloni e do contabilista pendentes. |

**Aceitação multi-instância:** testes locais descartáveis não provam isolamento na VPS. [Contrato](PLATAFORMA-MULTI-INSTANCIA.md).

- **Homepage e Agenda Inteligente.** Gate, ensaio de volume e XD real pendentes; classificar quatro resultados visuais.

## Falta fechar antes de aceitar a instalação

| Área | Prova em falta |
| --- | --- |
| Instalação e recuperação | Instalar, repetir instalação, atualizar, reiniciar e restaurar numa VM/VPS, conservando dados, contas, certificados/chaves e permissões runtime/entitlements. Confirmar SSH real, Admin por túnel, domínio e HTTPS. |
| Percurso da clínica | Browser com vários gabinetes, líder, receção e profissionais. Criar, atribuir, renomear, desativar/reativar, revogar acesso e voltar a entrar. Provar agenda, pacientes, recebimentos e fecho. Sessão pronta: [aceitação com a receção](ACEITACAO-RECECAO.md). |
| SMS | [Aceitação controlada](SMS-ATIVACAO.md#aceitação) com autenticação, saldo, remetente, confirmação, lembrete, aniversário, cancelamento/reagendamento, código real de saldo esgotado e receção em número de teste autorizado. Confirmar a base legal antes da abertura. |
| XD, se ativado | Transporte privado VPS → gabinete, conta limitada, XD aberto/fechado, primeiro vínculo/importação automática e falha inicial do importador. |
| Interface | Aceitação humana em browser e telemóvel físico para homepage, editor, serviços, Área de cliente, Agenda Inteligente e restantes lotes UX. Revalidar relatórios e instalação da PWA no HTTPS da VPS. Guias: [receção](ACEITACAO-RECECAO.md) · [telemóvel](ACEITACAO-TELEMOVEL.md). |
| Área de cliente | Link de email (Resend) num endereço de teste autorizado. Provar em PostgreSQL persistência/concorrência da identidade por email e titularidade de pedidos. Na instalação, validar e publicar o [aviso de privacidade e cookies](MARCACAO-ONLINE.md#aviso-de-privacidade-e-cookies), inventariar cookies/fornecedores e fechar bases legais e acordos de subcontratação. |
| Fotografias de profissionais | Persistência e concorrência PostgreSQL, restauro e aceitação humana. |

## Segurança e privacidade

- **Cópias/restauro:** sem destinatários age, agente e backup manual ainda permitem claro. Proteger temporários/arquivos antigos, fechar política/permissões/cifra e restauro real, chave privada fora da VPS; preservar recuperação existente e cópia anterior quando leitura/cifra falhar.
- **Erros históricos e outros chamadores.** Rever chamadores e metadados fora da sanitização do middleware e avaliar os dados antigos. Conservar reprodução, regressão antes/depois e limites.
- **Dependências.** Auditoria de 02/12/2026: `scripts/Auditar-Dependencias.ps1` (relatório local não conservado). Vulnerabilidades transitivas de desenvolvimento de `@angular/cli` corrigidas com `npm audit fix` (`minimatch` 11.0.10, `tar` 8.1.0, `sigstore` 4.1.1); `npm audit` limpo. Fontes consultadas apenas; repetir em cada revisão a entregar. `ng version`, build de produção e suite Angular verificados.

- **Dependências do backend (10/12/2026).** `dotnet package list --project GabineteFlow.slnx --vulnerable --include-transitive` consultou o NuGet.org para os 16 projetos da solução à data da auditoria. A consulta inicial identificou `Microsoft.AspNetCore.Identity.EntityFrameworkCore` e `Microsoft.Extensions.Identity.Core` 10.0.9. Após a atualização para 10.0.16, a consulta terminou sem vulnerabilidades reportadas nas dependências diretas ou transitivas e sem falhas na fonte consultada. Os `Dockerfile` da API e do Admin passaram para `sdk:10.0.405` e `aspnet:10.0.16`; falta construir as imagens e verificar o runtime efetivo antes de fechar a correção em produção. [Aviso da Microsoft](https://github.com/dotnet/aspnetcore/security/advisories/GHSA-47j5-f64q-w7xc)
- **Dependências do frontend (10/12/2026).** A auditoria do gate (`npm audit`, via `scripts/Auditar-Dependencias.ps1`) reportou `css-what` 7.0.0 (GHSA-4x64-245j-54h4, GHSA-2xp8-p559-r942, GHSA-9j36-46c5-8qff, moderadas), usado só na build por `@angular/build` 21.2.29 → `beasties` 0.4.1. Sem patch na linha 21.2; a correção oficial é o Angular 22. Resolvido na origem com a migração para o Angular 22.3 (`@angular/build` 22.3.1 → `beasties` 0.5.5 → `css-what` 8.1.0) em 11/12/2026; override temporário retirado e `npm audit` sem vulnerabilidades.

## Outras pendências

- **Identidade XD após troca de origem (revisão de 12/12/2026, achado 2).** Alterar host/base mantendo `ConnectionId` pode reutilizar chave e ID de outra pessoa. A validação de unicidade/ID não distingue esta troca. Falta decisão sobre revisão da identidade da origem e invalidação/revalidação dos vínculos; não alterar silenciosamente as ligações existentes.
- **Risco aberto — janelas recalculadas após restauro:** um SMS enviado depois do ponto da cópia com uma janela/data diferente pode ser repetido após o restauro; o bloqueio atual cobre apenas janelas anteriores ou iguais ao instante do restauro. Requer decisão de produto.
- **Restauro SMS (12/12/2026).** Bloqueio conservador persistente de novas janelas até ao restauro, incluindo eventos ausentes da cópia. Não existe importador de exceções reconciliadas; usar contacto manual para os eventos abrangidos. Recusas e anonimizações perdidas exigem reaplicação pelos percursos suportados antes de retomar. Prova local: `dotnet test backend/Tests/Infrastructure.Integration.Tests --artifacts-path .local/sms-restore-2 --filter "FullyQualifiedName~BirthdayDispatchTests|FullyQualifiedName~Restored_appointment_without_outbox"` (56 aprovados, zero ignorados); quatro regressões falham ao retirar temporariamente as proteções. `gf-clientes-test.sh` em `python:3.13-slim` e `atualizar-test.sh` em `postgres:18` com `GF_PUBLISH_TEST_CONTAINER=1` aprovados (21 cenários do atualizador; CLI Docker simulado). CSharpier e `git diff --check` aprovados. Ensaio real de restauro/fornecedor e gate conjunto continuam pendentes.

- **Configuração do gabinete.** O formulário «Gabinete» ainda envia alterações de nome e fuso horário a `PUT /api/workspace`, que só atualiza a tabela operacional. Migrar essas duas edições para a gestão de gabinetes do líder em conjunto com a restrição do endpoint à largura do talão.

- **Caixa, suspensão, lembretes e backups.** Falta aceitação na instalação, SMS em número de teste autorizado, restauro real e medição de ligações com carga (`pg_stat_activity`) antes do segundo cliente na VPS. Testar suspensão simultânea com aceitação de propostas e pré-ficha. A carteira SMS legada devolve agora os créditos de mensagens canceladas (reconciliação idempotente); a API atual usa saldo do fornecedor.
- **Auditorias:** Agenda e RGPD sem resultados válidos. Confirmar duplicação de cliente após resposta perdida, dados do gabinete anterior após troca e 412 em Registar chegada. Erros frontend só na consola; gate sem Playwright/axe.

- **[Métricas](METRICAS-PRODUTO.md):** aprovar contrato (26 eventos, funil, tempos, semáforo 7d, privacidade/DPA, fases).
- **[CRM](CRM.md).** Épico por implementar em três fases. Ativação de `ClinicalRecords` nas instalações de saúde existentes por decidir.
- **[Assinaturas](ASSINATURAS.md):** provar PostgreSQL, frontend/tablet e gate da Fatia A RGPD/marketing; Fatia B clínica por implementar. Validar prova por tipo, retenção e cópia.
- **[Fitness](MARCACAO-ONLINE.md#utilização-de-máquinas-na-área-de-cliente-fitness):** aceitar percurso na instalação; incluir análise interna de utilização no aviso de privacidade.
- **[Homepage/novidades](MARCACAO-ONLINE.md#entrada-do-cliente-e-novidades):** aceitação por domínio, browser e telemóvel (incluindo histórico autenticado com pedidos em pausa).

- **Assinaturas, decisões de 06/12/2026.** (1) Desbloqueio do tablet aceita qualquer receção/administração/líder do gabinete e 5 PIN errados bloqueiam essa pessoa em todos os tablets: restringir à testemunha/emissor e contar falhas por pedido? (2) Revogar uma prova antiga retira o consentimento de marketing mesmo havendo prova mais recente. (3) O bloqueio do tablet depende de dois cookies; alternativa robusta: terminar a sessão da equipa ao abrir o modo de assinatura.
- **Dívida técnica restante (12/12/2026).** Critério: fácil de alterar por um humano; a complexidade é só indicador. Lotes 1 e 3 fechados: lote 1 com `PublicPhotoPng.Normalize`, `XdArticleCatalogMapper.Map`, `AuthenticationService.GetSessionAsync` e as 5 funções do frontend (teto do lint em 0); lote 3 (17/12) com a área XD fora de `IClinicRepository`, `ExceptionMiddleware` e o resumo diário. Falta o lote 2, com testes de caracterização primeiro: `SmartSchedulingService.MatchAsync`/`VacanciesAsync` (complexidade 31/26; a decomposição anterior foi revertida após regressões), `XdArticleImportRepository.ImportAsync`, `FiscalProcessor.ReconcileOrphansAsync` e `settings.html` (1334 linhas). Na Equipa, o formulário de atribuição pré-seleciona o gabinete atual mesmo suspenso, que não aparece nas opções: confirmar e corrigir.
- **Teste de aniversários intermitente (17/12/2026).** `BirthdayDispatchTests.Transient_xd_failure_preserves_the_retry_budget_until_the_birthday_can_be_verified` falha ao correr com outras classes de `Infrastructure.Integration.Tests` (envia o SMS que devia adiar) e passa isolado; reproduzido em `main` 28c20b9b. Investigar isolamento/relógio do teste antes de confiar na regressão do orçamento de repetições.
- **Decisões pendentes do utilizador.** «Os meus avisos» foi retirado da navegação (vazio permanente), mas a rota e `features/personal/` continuam: retirar ou repor. POS sem saída self-service quando a venda é provadamente inexistente (hoje encaminha para suporte, por contrato; a recuperação já valida equivalência do cesto e oferece descarte confirmado em caso de divergência).
- **Perfil:** homepage pode manter-se publicada com pedidos suspensos; logótipo/galeria adiados. Capa segue [contrato atual](MARCACAO-ONLINE.md#imagem-de-capa-da-homepage).
- **Ficha no portal:** completar dados próprios, ligação por convite individual/receção, histórico próprio sem notas clínicas/administrativas. Provar repetição/concorrência sem duplicar ficha/ligação; duas contas, associação pendente/revogada e acesso à equipa autorizados. Teclado/telemóvel completos.
- **Comunicações.** Rever acertos de reservas/quotas nas falhas antes do fornecedor e o relógio injetado nas falhas, com PostgreSQL e fornecedor simulado. Migrar consultas legadas de `SmsCreditService`, `ResendDeliveryReports`, `SendSafeguards` e `OutboxProcessor` para LINQ quando houver equivalente seguro, preservando atomicidade. Email usa Resend e webhooks Svix.
- **Quotas e créditos SMS.** Executar regressões PostgreSQL e aceitação controlada com fornecedor de `SmsQuotaAndRequestIdempotency`; preservar [reservas antigas](COMUNICACOES.md#conta-e-configuração).
- **Idempotência clínica:** executar PostgreSQL para repetição, concorrência, alteração do pedido e revogação. [Contrato](API-TIPOS-E-CONSULTAS.md#escritas-versões-e-registos-clínicos).
- **XD:** expor SslMode por ligação antes de exigir no remoto. Medir importação incremental/histórico longo/carga no primeiro XD real. XdSyncLease TTL=10min sem heartbeat: avaliar renovação se excedido. Contactos multi-terminal/nuvem sem propagação garantida; escrita desligada por omissão, rever antes de vários postos. [Contrato](XD-VALIDACAO.md#configuração-e-transporte).
- **Publicação.** Falta aceitar a preparação do arquivo de revisão e checksum num comando.
- **Consultas.** Medir capacidade da VPS com 20 instalações concorrentes e filtro residual na pesquisa paginada de pacientes (o N+1 de próxima vaga por máquina foi eliminado via `FirstByServiceAsync`). [Ensaio](API-TIPOS-E-CONSULTAS.md#desempenho-das-consultas).
- **Escala operacional.** Vários clientes por VPS seguem a [multi-instância](PLATAFORMA-MULTI-INSTANCIA.md); monitorização centralizada e várias VPS ficam adiadas até haver necessidade real.
- **Suporte:** gate integral e aceitação em telemóvel físico (WhatsApp/chamada/email reais) pendentes; provas locais com PostgreSQL descartável/API simulada.
- **Admin e integrações.** Gate integral aprovado em 04/12/2026 (`5b74013`, PostgreSQL/MariaDB descartáveis e cinco regressões VPS). Falta aceitação de Análise de desempenho e Integrações com a empresa real e teste de browser do Admin na VPS.
- **2FA da equipa.** As contas operacionais acedem a dados clínicos sem segundo fator. Escrever o contrato (TOTP opcional, obrigatório para o líder, recuperação e reposição pelo Admin) antes de implementar.
- **Utilizadores ilimitados:** executar regressões PostgreSQL e páginas Admin para líder, atribuição/reativação sem teto e apresentação de ativos/Ilimitado.
- **Configuração SMS:** remover parâmetros implícitos Sandbox e 1/4/200/1000 (tarifas nacional/internacional, quotas empresa/global) de Index.cshtml.cs/IntegrationAdminService. Exigir parâmetros explícitos; manter runtime bloqueado com quotas inválidas e expor Off (persistido, mas rejeitado por formulário/serviço).
- **Diagnóstico SMS:** --check-sms/--check-communications só leem USendit__* de processo e devolvem 2 numa VPS configurada na base. Antes de monitorizar, ler conta da empresa ou distinguir não aplicável; âmbito local já indicado.
- **Sessão portal:** RecipientHashKey ausente/curta dá 202 sem enviar: tornar observável com 503. Verificar bloqueio de /link e /redeem pelo cookie operacional com password por alterar.
- **Concorrência HTTP:** decidir compatibilidade antes de harmonizar PUT pacientes/serviços/profissionais/tipos (409 obsoleto), aprovação online (428 If-Match ausente/inválido) e consultas (400).
- **E2E:** isolar web root E2E.
- **Manual VPS.** Rever menu Empresa, IDs antigos, migrations e duplicações.

## Auditoria UI/UX de 07/11/2026

- **Hoje/recuperação:** Hoje já recebe `attendance` (Expected/Arrived/InService) e mostra «Na receção · Chegou»/«Em atendimento» em vez de «Hora prevista em curso», com teste de integração PostgreSQL no gate. Confirmar Copiar referência além de conta/autenticação/Hoje/relatórios/Agenda/marcação. Faltam mocks GET /api/session-packs/templates, login-erro, ecrã bloqueado. CSS/botões discretos: aceitação/integração pendentes; manter 11 table-cards em legacy (inventário: node frontend/scripts/legacy-css-inventory.mjs).

- **Marcação e conta.** Executar E2E com servidor (`online-booking.spec.ts`) e percurso com email real.
- **Escolha de horário, revisão e comprovativo.** A escolha da vaga fica assinalada junto do botão «Continuar». A revisão agrupa serviço e horário e aproxima a edição dos contactos. O comprovativo destaca o estado pendente, a referência e o acesso aos pedidos. A regressão em Edge cobre foco, toque, horário perdido ao mudar o dia, erro recuperável, dia sem vagas e as larguras 390/1024/1440 px. Falta a aceitação no telemóvel físico.
- **Recuperação da marcação pública.** Um envio de resultado incerto oferece repetir com a mesma chave ou consultar os pedidos. A recarga e o regresso do histórico restauram a recuperação no mesmo separador. A rotina de recuperação mantém a tentativa em 429 e oferece uma saída explícita em 409. Há regressões para comprovativo incompleto, mudança de sessão e consentimento renovado. A regressão em Edge verifica foco, axe, largura e repetição com API simulada a 390/1440 px. Falta a aceitação no telemóvel físico.
- **Referências visuais e aceitação.** Rever quatro divergências anteriores: `booking-equipment` a três larguras e `public-home-news`; restantes baselines também por atualizar. Falta telemóvel real e teste com rececionistas ([sessão da receção](ACEITACAO-RECECAO.md) e [checklist de telemóvel](ACEITACAO-TELEMOVEL.md)).

- **Auditoria móvel de 11/12 (datas, Hoje, POS, cabeçalho público, espaços, contactos).** Regressão em Edge `e2e/visual/ux-mobile-audit.visual.ts` (360–1440 px, axe sem violações) e baselines atualizadas. O cesto do POS fica sempre visível abaixo de 1024 px. Falta telemóvel real e texto ampliado na barra do cesto.
- **Agenda móvel (04/12).** Barra até 640 px com pesquisa recolhida e opções em «Mais»: aceitação em telemóvel real pendente.
- **Menu.** Gate integral e baselines por atualizar. A barra lateral pode rolar com um grupo aberto; menu fechado exige zero scroll, e o último destino deve continuar acessível por scroll a 1366×768 (`shell.visual.ts`, `menu.visual.ts`).
- **UX-03 — Navegação móvel.** O foco regressa à gaveta ao passar de 1024 para 768 px, com regressão aprovada em Edge. Falta validar gestos do sistema e área segura em Android/iOS reais ([checklist](ACEITACAO-TELEMOVEL.md)).
- **UX-09:** confirmar recuperação transversal após erro nos estados de carga, vazio e erro, incluindo Comunicações e Módulos.
- **Configuração → Máquinas/Serviços:** confirmar aceitação visual da gestão e do seletor, incluindo regressão a 390/1024 px.
- **Auditoria UX de 17/12 (lotes A e B entregues).** Pendentes: decisão do glossário «Loja» vs «Gabinete» (a UI mistura gabinete, estabelecimento, espaço de trabalho, empresa e organização); ferramentas XD em Clientes no telemóvel; «Anular» ao lado de «Reimprimir» no histórico de vendas; descrição da Configuração vs separador «Funcionários»; telemóvel real.
- **Admin:** no launcher, avaliar confiança TLS/terminal SSH/ligação/DPI; web: teclado, contraste, copiar comandos, evitar duplo envio. Multi-instância: identidade do cliente/processo de cópias gf-clientes; alerta/ações atuais assumem agente de backup. Coordenar com operação multi-instância.

[Contrato visual](UI-GUIDELINES.md).

## Próximas funcionalidades de retenção

### Pack Vivo · onda 2 (prioridade máxima)

Base existente: `SessionPackTemplate`, `PatientSessionPack`, ledger imutável, venda POS e `settle-pack`. Falta sugerir pack elegível ao aprovar pedido online (`online-requests.ts`); hoje só é escolhido no detalhe para liquidação.

- Automações SMS `pack_expiring` (7 e 1 dia antes) e `pack_low_balance` na outbox persistente.
- Cumprir [SMS-REGRAS-PRODUTO.md](SMS-REGRAS-PRODUTO.md): é comunicação de serviço ou promocional consoante o texto; decidir a base legal antes de implementar. Janela 08:00–21:00, recusas, revalidação antes do envio, sem reenvio após timeout.
- Prova: agendamento persistente, sem duplicados após reinício, cancelamento quando o pack é usado ou renovado, e envio controlado num número de teste.

### Agenda que se preenche sozinha

Ligar o cancelamento de uma marcação à lista de espera (`SmartScheduling`) e propor a vaga ao cliente através da [contraproposta da Área de cliente](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4), aceite com um toque. A contraproposta atual pertence a um pedido da Área de cliente, enquanto a lista de espera trabalha com entradas e vagas de marcações canceladas: o contrato tem de definir como representar a oferta e associá-la ao titular. Exige também decidir o canal de notificação (SMS ou email), a ordem de oferta entre candidatos, a expiração da proposta e a concorrência com a receção. Contrato antes de implementar.
