# Estado e aceitação de produção

Atualizado em 20/11/2026. [Contratos e procedimentos](README.md). O estado do repositório não prova atualização da instalação em uso.

## Épico: plataforma multi-instância e presença pública

| Bloco | Estado | Branch/commit | Prova em falta |
| --- | --- | --- | --- |
| Lote 1 · Homepage `/g/:slug`, perfil público, serviços flexíveis e máquinas publicáveis | integrado | `integ/lote1` · `eb995d7` | PostgreSQL (persistência e publicação), regressão visual da Configuração a 390/1024 px, gate e aceitação humana |
| Lote 3 · Agenda Inteligente reativada | integrado | `integ/lote1` · `3b83c51` (origem `e0262c3`) | PostgreSQL, incluindo aprovação concorrente |
| Ronda 2 · Polimento UI | em curso | `wt/ui2` | Regressões e aceitação em browser/telemóvel |
| Operação multi-cliente · `compose.plataforma.yaml` + `compose.cliente.yaml`, base+papel e rede por cliente, Caddy por host | em curso | `wt/ops` | Dois clientes sintéticos isolados na mesma VPS de teste, papéis sem acesso cruzado, isolamento de rede entre `app` e `admin` |
| Operação multi-cliente · scripts `gf-clientes` (novo, atualizar em massa, suspender, remover, backup/restauro por base) | em curso | `wt/ops` | Prova real em `postgres:18.6` (`swap_databases` com `ALTER DATABASE ... RENAME TO`, `pg_restore --single-transaction --role` com dump real e isolamento de papéis), VPS Ubuntu 24.04/Debian 12–13 (`sudo` com `Defaults use_pty`, ACME, túnel SSH e queda de ligação) e gate completo `Validar.ps1` |
| Acesso por túnel SSH com seleção de cliente (`Painel-Admin-VPS*.ps1`) | em curso | `wt/ops` | Ensaio real em VPS Linux (loopback, chave SSH, fecho limpo por EOF com `sudo`, sem segredos SMS locais) |
| Migração da VPS atual para o layout multi-instância | por fazer | — | Backup verificado, corte e reversão ensaiados; autorização do utilizador |
| Lote 2 · Fotografias e cartões de máquinas em `/marcar/:slug` (armazenamento interno, sem Cloudinary) | por fazer | — | Publicação por gabinete, imagens opcionais em armazenamento interno com validação de conteúdo, tamanho e dimensões e remoção de metadados. Manter o limite HTTP global, reutilizar a página e usar apenas imagens autorizadas para publicação, sem copiar fotografias de referência. Provar pesquisa agregada e limitada por duração e horizonte após escolher serviço, seleção sem reserva/aprovação/envio, concorrência na criação, aprovação, reagendamento, cancelamento e conclusão, atividade, ausências, fuso/DST, respostas tardias, restauro e teclado a 390/1024/1440 px |
| [Lote 4 · Contrapropostas de horário na Área de cliente](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4) | por fazer | — | Aceitação atómica e idempotente, titularidade e regressões PostgreSQL |
| Open Graph, título e descrição no HTML inicial e HTTP 404 real em `/g/:slug` | por fazer | — | Resposta HTTP e HTML inicial para endereços válidos e indisponíveis |
| PWA fora das páginas públicas | por fazer | — | Manifesto e âmbito do service worker verificados no browser |
| Arquitetura de integrações ERP (só documento) | por fazer | — | Revisão do contrato |
| Modo rápido de `Validar.ps1` | por fazer | — | Validar o percurso rápido e preservar o gate integral |

**Bloqueios.** Sem autorização para contentores, os ensaios PostgreSQL/isolamento e o gate do épico estão pendentes. O DNS de cada cliente aponta para a VPS e o Caddy emite os certificados. [Contrato multi-instância](PLATAFORMA-MULTI-INSTANCIA.md).

**Validação do lote em `3b83c51` (19/11).** Angular 541/541. Backend 796 aprovados, 248 ignorados e 22 falhas de fixture Admin sem PostgreSQL. Visual 70/74, com quatro resultados por classificar. Builds, lints, formatação, verificação EF e diff aprovados. Gate, ensaio de volume e XD real pendentes para o lote.

## Falta fechar antes de aceitar a instalação

| Área | Prova em falta |
| --- | --- |
| Instalação e recuperação | Instalar, repetir instalação, atualizar, reiniciar e restaurar numa VM/VPS, conservando dados, contas, certificados/chaves e permissões runtime/entitlements. Confirmar SSH real, Admin por túnel, domínio e HTTPS. |
| Percurso da clínica | Browser com vários gabinetes, líder, receção e profissionais. Criar, atribuir, renomear, desativar/reativar, revogar acesso e voltar a entrar. Provar agenda, pacientes, recebimentos e fecho. |
| SMS | [Aceitação controlada](SMS-ATIVACAO.md#aceitação) com autenticação, saldo, remetente, confirmação, lembrete, aniversário, cancelamento/reagendamento, código real de saldo esgotado e receção em número de teste autorizado. Confirmar a base legal antes da abertura. |
| XD, se ativado | Transporte privado VPS → gabinete, conta limitada, XD aberto/fechado, primeiro vínculo/importação automática e falha inicial do importador. |
| Interface | Aceitação humana em browser e telemóvel físico para homepage, editor, serviços, Área de cliente, Agenda Inteligente e restantes lotes UX. Revalidar relatórios e instalação da PWA no HTTPS da VPS. |
| Área de cliente | Link Mailgun num endereço de teste autorizado. Provar em PostgreSQL persistência/concorrência da identidade por email e titularidade de pedidos. Na instalação, validar e publicar o [aviso de privacidade e cookies](MARCACAO-ONLINE.md#aviso-de-privacidade-e-cookies), inventariar cookies/fornecedores e fechar bases legais e acordos de subcontratação. |
| Fotografias de profissionais | Persistência e concorrência PostgreSQL, restauro e aceitação humana. |

O ensaio concorrente de R14 reproduziu a falha na primeira validação MVC de `OnlineBookingRequest`, seguida da mesma exceção numa validação sequencial da cache afetada. A API e o Admin preparam os metadados de parâmetros e tipos, incluindo records aninhados, antes de aceitar pedidos. O ensaio sem PostgreSQL compara 300 arranques a frio e 300 com preparação, usando dados sintéticos.

## Segurança e privacidade

- **Cópias e restauro.** `backup.sh` aplica a política `age` e preserva cópias anteriores se a leitura ou a cifra falhar. Sem destinatários configurados, agente e backup manual ainda admitem cópias locais em claro. O trabalho temporário e arquivos antigos também exigem proteção. Fechar política, permissões, cifra e restauro real com chave privada fora da VPS, preservando a recuperação de instalações e arquivos existentes.
- **Teste de backup intermitente.** Rever três asserções `tar | grep -q` sob `pipefail` em `deploy/vps/tests/backup-agent-test.sh`. Um arquivo sintético reproduziu SIGPIPE (`tar=141`, `grep=0`). Conservar a deteção de arquivo, dump ou certificado inválidos e repetir o gate.
- **Erros históricos e outros chamadores.** Rever chamadores e metadados fora da sanitização do middleware e avaliar os dados antigos. Conservar reprodução, regressão antes/depois e limites.
- **Dependências.** Em 15/11, `scripts/Validar.ps1` executou `scripts/Auditar-Dependencias.ps1`, saída 0, NuGet direto/transitivo e npm frontend incluindo desenvolvimento. Nenhuma vulnerabilidade conhecida ou falha de consulta reportada nas fontes consultadas. Relatório `.local/dependency-audit/20261115-170625-8a0dc13f/`. Em 19/11, revisões focadas do portal reportaram falha de consulta NuGet. Repetir para a revisão a entregar.

## Outras pendências

- **[CRM](CRM.md).** Épico por implementar em três fases. Ativação de `ClinicalRecords` nas instalações de saúde existentes por decidir.
- **[Assinaturas no tablet](ASSINATURAS.md).** Épico por implementar. Validar a prova por tipo de documento, retenção e entrega da cópia.

- **[CRÍTICO — Prioridade imediata] Retirada de lembretes SMS e planeamento de email perante falha na conta SMS.** Uma exceção a ler a conta SMS faz `AppointmentNotificationInterceptor` sair antes de `WithdrawPendingAsync` e do planeamento de email, mesmo quando a consulta é gravada — arriscando enviar lembretes antigos de consultas canceladas ou reagendadas. Corrigir antes de qualquer aceitação SMS para retirar mensagens pendentes e manter o planeamento de email perante essa falha.
- **Aniversários e `QuietHours`.** `BirthdayDispatcher` grava aniversários com `Purpose = "promotional"` e expiração à meia-noite local; durante `QuietHours`, `OutboxProcessor` adia 30 minutos por tentativa, podendo expirar silenciosamente. Rever o comportamento para preservar a regra das 12:00.
- **Perfil e pedidos.** Decidir se a homepage pode continuar informativa com pedidos suspensos. Hoje partilha a ativação da marcação. Logótipo, capa e galeria estão adiados.
- **Ficha na Área de cliente.** Completar dados próprios, ligação a ficha existente por convite individual ou validação da receção e histórico próprio. Provar que repetições/concorrência não duplicam fichas nem ligações e que duas contas, associação pendente/revogada e acesso à equipa respeitam a autorização. Excluir notas clínicas e administrativas. Provar o percurso completo em teclado e telemóvel.
- **Comunicações.** Em `80eb3dd` já há classificação Mailgun 429, proteção/libertação de reservas e quotas, validação SMS e correlação de relatórios assinados para mensagens `Unknown`. Rever acertos em falhas antes do fornecedor e o uso do relógio injetado nas falhas, com prova PostgreSQL e fornecedor simulado. Migrar consultas legadas de `SmsCreditService`, `MailgunDeliveryReports`, `SendSafeguards` e `OutboxProcessor` para LINQ quando houver equivalente seguro, preservando atomicidade.
- **Quotas e créditos SMS.** Falta guardar as unidades efetivamente reservadas por mensagem e libertá-las quando houver prova de falha terminal antes do envio. O histórico só guarda o dia por mensagem, pelo que a migração deve definir um tratamento conservador para reservas existentes. Os ajustes manuais do Admin ainda precisam de um identificador de pedido persistente, enviado pelo formulário e gravado na mesma transação da carteira. A criação de modelos continua sem idempotência de servidor.
- **Idempotência de registos clínicos.** O editor envia a chave no POST, mas o servidor ainda não a interpreta. A tabela atual de idempotência tem uma referência obrigatória a consultas. Falta uma chave persistente para a operação clínica, com autorização reavaliada em cada repetição, gravação atómica com o registo/auditoria e retenção sem duplicar texto clínico.
- **Postman.** Em 19/11, `npm run test:api:check` validou JSON, 251 scripts e 220 pedidos com asserções, mas falhou com cobertura de 95/140 operações dos controllers (45 em falta).
- **XD.** Disponibilizar `SslMode` por ligação no painel antes de o exigir no percurso remoto. Medir importação incremental e carga com muitos anos no primeiro XD real. O lease de sincronização (`XdSyncLease`) usa TTL estático de 10 minutos sem renovação periódica (*heartbeat*): avaliar renovação periódica se sincronizações reais excederem esse prazo. A propagação de contactos para vários terminais/nuvem não está garantida e a escrita fica desligada por omissão. Rever antes de ativar em vários postos. [Contrato XD](XD-VALIDACAO.md#configuração-e-transporte).
- **Publicação.** Falta aceitar a preparação do arquivo de revisão e checksum num comando.
- **Escala operacional.** Vários clientes por VPS seguem a [multi-instância](PLATAFORMA-MULTI-INSTANCIA.md); monitorização centralizada e várias VPS ficam adiadas até haver necessidade real.
- **Mensagem do Admin.** `PlatformOwnerCredentials.cs` indica 5–512 caracteres; a política exige 15 (corrigir código e teste).
- **Limite de utilizadores no Admin.** `ClinicAccountService.ProvisionLeaderAsync` e `AdminApplicationService.AssociateUserAsync` ainda podem devolver 409 ao atingir `MaxActiveUsers` ao provisionar líder ou ao atribuir/reativar acesso a uma conta sem acesso ativo. O Admin ainda permite introduzir o teto e exibe `MAX`, enquanto Subscrições mostra «Ilimitados». Alinhar estes percursos, UI e métricas com a regra sem teto. A API operacional de Equipa já não bloqueia por esse valor.
- **Primeira configuração SMS.** `Index.cshtml.cs` pré-preenche Sandbox e `1/4/200/1000` (tarifas nacional/internacional e quotas empresa/global). `IntegrationAdminService` substitui valores não positivos pelas mesmas tarifas/quotas sem confirmação. Exigir parâmetros explícitos, preservar bloqueio em runtime com quotas inválidas e expor `Off`, que a conta persistida suporta mas o formulário e serviço de gravação rejeitam. O ecrã de integrações ainda tem texto de seleção de empresa apesar de usar a empresa da instalação.
- **Diagnóstico SMS.** `--check-sms` e o ramo SMS de `--check-communications` verificam configuração de processo `USendit__*` em vez da conta persistida. Corrigir o diagnóstico para a conta ativa ou delimitar explicitamente o seu âmbito local.
- **Sessão da Área de cliente.** Chave `Communications:RecipientHashKey` ausente ou curta produz 202 sem envio. Tornar a falha de configuração observável como 503. Verificar o bloqueio de `/link` e `/redeem` pelo cookie operacional com mudança de password obrigatória.
- **Concorrência HTTP.** O PUT de pacientes, serviços, profissionais e tipos de catálogo devolve 409 em versão obsoleta. A aprovação online usa 428 para `If-Match` ausente ou inválido e as rotas de consulta usam 400. Harmonizar mediante decisão de compatibilidade.
- **Configuração e métricas XD.** O Admin propõe `root` na configuração da ligação, apesar da regra de conta dedicada. A métrica verifica `Xd` em vez de `XdSync`.
- **E2E e pacote Windows.** Isolar o web root do E2E. O LEIA-ME gerado por `Publicar-Windows.ps1` ainda indica `app/.local/initial-admin.json` como fonte de credenciais iniciais, em conflito com o provisionamento atual no Admin.
- **Manual e Compose VPS.** O exemplo `Admin123` do manual é recusado pela política de passwords do instalador. O Compose só encaminha `Retention__*` para `admin`, apesar de `app` ler parâmetros de retenção. Atualizar o manual e resolver a configuração. Rever no manual o menu Empresa, os IDs antigos, as migrations e as duplicações. O launcher Windows já aceita `-ConfiarCertificado` e procura porta livre entre 7241 e 7260. Corrigir os comentários de RLS no Compose e no script de permissões.

## Auditoria UI/UX de 07/11/2026

- **UX-03:** confirmar isolamento de foco e scroll do fundo com a gaveta móvel aberta. Escape e restauro de foco já existem.
- **UX-09:** confirmar recuperação transversal após erro nos estados de carga, vazio e erro, incluindo Comunicações e Módulos.
- **Configuração → Máquinas/Serviços:** confirmar aceitação visual da gestão e do seletor, incluindo a regressão a 390/1024 px do lote 1.
- **Consola Admin — propostas sem reserva:** avaliar no launcher confiança no certificado TLS, terminal SSH, estado da ligação e DPI e, na consola web, cópia de comandos com feedback, contraste, menu móvel (Escape e `aria-expanded`), prevenção de duplo envio e alvos táteis. Coordenar com a operação multi-instância.

[Contrato visual](UI-GUIDELINES.md).
