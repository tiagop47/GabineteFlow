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
| Lote 2 · Fotografias e cartões de máquinas em `/marcar/:slug` (armazenamento interno) | integrado | `9040e13` | Confirmar o percurso de publicação por gabinete, restauro, concorrência com indisponibilidade e aceitação por teclado e em telemóvel físico |
| [Lote 4 · Contrapropostas de horário na Área de cliente](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4) | integrado | `ea513f9` e regressões subsequentes | PostgreSQL descartável já cobriu titularidade, repetição e concorrência por uma vaga. Falta testar aceitação simultânea com expiração/recusa e aceitar o percurso numa instalação |
| Open Graph, título e descrição no HTML inicial e HTTP 404 real em `/g/:slug` | integrado | `9040e13` | Confirmar na VPS a resposta HTTP e o HTML inicial para endereços válidos e indisponíveis |
| PWA fora das páginas públicas | integrado | `9040e13` | Confirmar no HTTPS da VPS o manifesto e o âmbito do service worker em browser e telemóvel |
| Arquitetura de integrações ERP (só documento) | por fazer | — | Revisão do contrato |

**Aceitação multi-instância.** Os ensaios locais de persistência e recuperação usaram contentores descartáveis. A prova de isolamento entre clientes continua pendente numa VPS de teste. O DNS de cada cliente aponta para a VPS e o Caddy emite os certificados. [Contrato multi-instância](PLATAFORMA-MULTI-INSTANCIA.md).

**Validação do lote em `3b83c51` (19/11).** Angular 541/541. Backend 796 aprovados, 248 ignorados e 22 falhas de fixture Admin sem PostgreSQL. Visual 70/74, com quatro resultados por classificar. Builds, lints, formatação, verificação EF e diff aprovados. Gate, ensaio de volume e XD real pendentes para o lote.

## Falta fechar antes de aceitar a instalação

| Área | Prova em falta |
| --- | --- |
| Instalação e recuperação | Instalar, repetir instalação, atualizar, reiniciar e restaurar numa VM/VPS, conservando dados, contas, certificados/chaves e permissões runtime/entitlements. Confirmar SSH real, Admin por túnel, domínio e HTTPS. |
| Percurso da clínica | Browser com vários gabinetes, líder, receção e profissionais. Criar, atribuir, renomear, desativar/reativar, revogar acesso e voltar a entrar. Provar agenda, pacientes, recebimentos e fecho. |
| SMS | [Aceitação controlada](SMS-ATIVACAO.md#aceitação) com autenticação, saldo, remetente, confirmação, lembrete, aniversário, cancelamento/reagendamento, código real de saldo esgotado e receção em número de teste autorizado. Confirmar a base legal antes da abertura. |
| XD, se ativado | Transporte privado VPS → gabinete, conta limitada, XD aberto/fechado, primeiro vínculo/importação automática e falha inicial do importador. |
| Interface | Aceitação humana em browser e telemóvel físico para homepage, editor, serviços, Área de cliente, Agenda Inteligente e restantes lotes UX. Revalidar relatórios e instalação da PWA no HTTPS da VPS. |
| Área de cliente | Link de email (Resend) num endereço de teste autorizado. Provar em PostgreSQL persistência/concorrência da identidade por email e titularidade de pedidos. Na instalação, validar e publicar o [aviso de privacidade e cookies](MARCACAO-ONLINE.md#aviso-de-privacidade-e-cookies), inventariar cookies/fornecedores e fechar bases legais e acordos de subcontratação. |
| Fotografias de profissionais | Persistência e concorrência PostgreSQL, restauro e aceitação humana. |

O ensaio concorrente de R14 reproduziu a falha na primeira validação MVC de `OnlineBookingRequest`, seguida da mesma exceção numa validação sequencial da cache afetada. A API e o Admin preparam os metadados de parâmetros e tipos, incluindo records aninhados, antes de aceitar pedidos. O ensaio sem PostgreSQL compara 300 arranques a frio e 300 com preparação, usando dados sintéticos.

## Segurança e privacidade

- **Cópias e restauro.** `backup.sh` aplica a política `age` e preserva cópias anteriores se a leitura ou a cifra falhar. Sem destinatários configurados, agente e backup manual ainda admitem cópias locais em claro. O trabalho temporário e arquivos antigos também exigem proteção. Fechar política, permissões, cifra e restauro real com chave privada fora da VPS, preservando a recuperação de instalações e arquivos existentes.
- **Erros históricos e outros chamadores.** Rever chamadores e metadados fora da sanitização do middleware e avaliar os dados antigos. Conservar reprodução, regressão antes/depois e limites.
- **Dependências.** Em 15/11, `scripts/Validar.ps1` executou `scripts/Auditar-Dependencias.ps1`, saída 0, NuGet direto/transitivo e npm frontend incluindo desenvolvimento. Nenhuma vulnerabilidade conhecida ou falha de consulta reportada nas fontes consultadas. Relatório `.local/dependency-audit/20261115-170625-8a0dc13f/`. Em 19/11, revisões focadas do portal reportaram falha de consulta NuGet. Repetir para a revisão a entregar.

## Outras pendências

- **Correções P1 de 01/12/2026.** Fecho de caixa com data futura, pagamento de pedido por aprovar ou cuja ficha mudou, gabinete suspenso, repetição de lembretes e retenção de cópias têm regressões em PostgreSQL ou em Linux descartável, com fornecedores simulados. Falta: aceitação na instalação, SMS num número de teste autorizado, restauro real e medição das ligações com carga (`pg_stat_activity`) antes do segundo cliente na mesma VPS. Faltam também testes de suspensão em simultâneo com a aceitação de propostas e a pré-ficha. Na carteira SMS legada, retirar uma mensagem pendente com créditos reservados não os devolve (a API atual usa o saldo do fornecedor).
- **Auditorias por concluir.** Agenda e RGPD (a auditoria de 30/11 falhou sem resultados). Por confirmar: criação de cliente duplicada após resposta perdida, dados do gabinete anterior após a troca e conflito 412 em «Registar chegada». Erros do frontend só chegam à consola do browser, e o gate não executa Playwright/axe.

- **[CRM](CRM.md).** Épico por implementar em três fases. Ativação de `ClinicalRecords` nas instalações de saúde existentes por decidir.
- **[Assinaturas no tablet](ASSINATURAS.md).** Fatia A (RGPD/marketing) com backend em eat/assinaturas; testes PostgreSQL, frontend e gate por provar. Consentimento clínico (Fatia B) por implementar. Validar a prova por tipo de documento, retenção e entrega da cópia.
- **[Fitness](MARCACAO-ONLINE.md#utilização-de-máquinas-na-área-de-cliente-fitness).** A Área de cliente apresenta a utilização agregada de máquinas calculada a partir das marcações e dos horários em vigor. Falta validar o percurso na instalação e incluir a finalidade de análise interna de utilização no aviso de privacidade.
- **[Entrada do cliente e novidades](MARCACAO-ONLINE.md#entrada-do-cliente-e-novidades).** A homepage, o editor de novidades e o histórico autenticado com marcação em pausa passaram testes focados em PostgreSQL descartável. A aceitação numa instalação inclui a abertura por domínio e o percurso do cliente em browser e telemóvel.

- **Aniversários e `QuietHours`.** `BirthdayDispatcher` grava aniversários com `Purpose = "promotional"` e expiração à meia-noite local; durante `QuietHours`, `OutboxProcessor` adia 30 minutos por tentativa, podendo expirar silenciosamente. Rever o comportamento para preservar a regra das 12:00.
- **Perfil e pedidos.** A homepage pode continuar informativa com pedidos suspensos, conforme a opção de publicação escolhida pelo gestor. Logótipo, capa e galeria estão adiados.
- **Ficha na Área de cliente.** Completar dados próprios, ligação a ficha existente por convite individual ou validação da receção e histórico próprio. Provar que repetições/concorrência não duplicam fichas nem ligações e que duas contas, associação pendente/revogada e acesso à equipa respeitam a autorização. Excluir notas clínicas e administrativas. Provar o percurso completo em teclado e telemóvel.
- **Comunicações.** Em `80eb3dd` já há classificação de 429 do fornecedor de email, proteção/libertação de reservas e quotas, validação SMS e correlação de relatórios assinados para mensagens `Unknown`; o email migrou entretanto para Resend com webhooks Svix. Rever acertos em falhas antes do fornecedor e o uso do relógio injetado nas falhas, com prova PostgreSQL e fornecedor simulado. Migrar consultas legadas de `SmsCreditService`, `ResendDeliveryReports`, `SendSafeguards` e `OutboxProcessor` para LINQ quando houver equivalente seguro, preservando atomicidade.
- **Quotas e créditos SMS.** A migração `SmsQuotaAndRequestIdempotency` guarda as unidades reservadas, o identificador dos ajustes manuais e a chave de criação de modelos por gabinete. O tratamento conservador das reservas antigas está no [contrato de comunicações](COMUNICACOES.md#conta-e-configuração). Falta executar as regressões PostgreSQL e a aceitação controlada com o fornecedor.
- **Idempotência de registos clínicos.** Implementada no POST. Falta executar em PostgreSQL as regressões de repetição, concorrência, alteração do pedido e revogação de acesso antes da aceitação. [Contrato HTTP](API-TIPOS-E-CONSULTAS.md#escritas-versões-e-registos-clínicos).
- **Postman.** Em 19/11, `npm run test:api:check` validou JSON, 251 scripts e 220 pedidos com asserções, mas falhou com cobertura de 95/140 operações dos controllers (45 em falta).
- **XD.** Disponibilizar `SslMode` por ligação no painel antes de o exigir no percurso remoto. Medir importação incremental e carga com muitos anos no primeiro XD real. O lease de sincronização (`XdSyncLease`) usa TTL estático de 10 minutos sem renovação periódica (*heartbeat*): avaliar renovação periódica se sincronizações reais excederem esse prazo. A propagação de contactos para vários terminais/nuvem não está garantida e a escrita fica desligada por omissão. Rever antes de ativar em vários postos. [Contrato XD](XD-VALIDACAO.md#configuração-e-transporte).
- **Publicação.** Falta aceitar a preparação do arquivo de revisão e checksum num comando.
- **Escala operacional.** Vários clientes por VPS seguem a [multi-instância](PLATAFORMA-MULTI-INSTANCIA.md); monitorização centralizada e várias VPS ficam adiadas até haver necessidade real.
- **Mensagem do Admin.** `PlatformOwnerCredentials.cs` indica 5–512 caracteres; a política exige 15 (corrigir código e teste).
- **Utilizadores ilimitados no Admin.** O provisionamento da conta de líder e a associação ou reativação de acesso seguem a regra sem teto, como a API de Equipa. Os ecrãs mostram «Ilimitado» ou o número de ativos. Falta executar as regressões PostgreSQL e das páginas Admin.
- **Primeira configuração SMS.** `Index.cshtml.cs` pré-preenche Sandbox e `1/4/200/1000` (tarifas nacional/internacional e quotas empresa/global). `IntegrationAdminService` substitui valores não positivos pelas mesmas tarifas/quotas sem confirmação. Exigir parâmetros explícitos, preservar bloqueio em runtime com quotas inválidas e expor `Off`, que a conta persistida suporta mas o formulário e serviço de gravação rejeitam. O ecrã de integrações ainda tem texto de seleção de empresa apesar de usar a empresa da instalação.
- **Diagnóstico SMS.** `--check-sms` e o ramo SMS de `--check-communications` verificam configuração de processo `USendit__*` em vez da conta persistida. Corrigir o diagnóstico para a conta ativa ou delimitar explicitamente o seu âmbito local.
- **Sessão da Área de cliente.** Chave `Communications:RecipientHashKey` ausente ou curta produz 202 sem envio. Tornar a falha de configuração observável como 503. Verificar o bloqueio de `/link` e `/redeem` pelo cookie operacional com mudança de password obrigatória.
- **Concorrência HTTP.** O PUT de pacientes, serviços, profissionais e tipos de catálogo devolve 409 em versão obsoleta. A aprovação online usa 428 para `If-Match` ausente ou inválido e as rotas de consulta usam 400. Harmonizar mediante decisão de compatibilidade.
- **Configuração e métricas XD.** O Admin propõe `root` na configuração da ligação, apesar da regra de conta dedicada. A métrica verifica `Xd` em vez de `XdSync`.
- **E2E e pacote Windows.** Isolar o web root do E2E. O LEIA-ME gerado por `Publicar-Windows.ps1` ainda indica `app/.local/initial-admin.json` como fonte de credenciais iniciais, em conflito com o provisionamento atual no Admin.
- **Manual e Compose VPS.** O exemplo `Admin123` do manual é recusado pela política de passwords do instalador. O Compose só encaminha `Retention__*` para `admin`, apesar de `app` ler parâmetros de retenção. Atualizar o manual e resolver a configuração. Rever no manual o menu Empresa, os IDs antigos, as migrations e as duplicações. O launcher Windows já aceita `-ConfiarCertificado` e procura porta livre entre 7241 e 7260. Corrigir os comentários de RLS no Compose e no script de permissões.

## Auditoria UI/UX de 07/11/2026

- **Acabamento visual (01/12/2026):** Equipa, Relatórios, Clientes, ficha, Hoje, Agenda, nova marcação, Caixa, POS e páginas públicas revistos com dados sintéticos: 48 verificações Edge a 390/1024/1440 px (transbordo, axe; alvos a 390). Faltam telemóveis reais e teste com rececionistas. Quatro imagens de referência (`booking-equipment` a três larguras e `public-home-news`) já divergiam antes deste lote e continuam por rever; as restantes referências também não foram atualizadas.

- **Menu simples (26/11/2026):** navegação principal e um único grupo Gestão implementados em `ux/menu-simples`; 26 testes do shell e quatro percursos sintéticos Edge (líder/receção, 1440/390) passam. Entradas iniciais, contando grupos recolhidos: líder 12→6, receção 9→6, profissional só com agenda própria 4→3. Decisão do coordenador (26/11/2026): a barra lateral pode rolar com o grupo Gestão aberto — `shell.visual.ts` mantém a exigência de zero scroll no menu fechado e `menu.visual.ts` prova que o último destino fica acessível por scroll a 1366×768. Baselines visuais não atualizadas. Gate integral pendente, sem autorização de contentores neste lote.
- **UX-03 — Navegação móvel (28/11/2026):** removida a barra inferior. A gaveta abre pelo botão de menu ou por gesto iniciado sobre o botão e fecha por gesto à esquerda, botão, toque fora, Escape ou navegação. Há cobertura unitária de foco inicial, Tab/Shift+Tab, isolamento do fundo e restauro de foco. Falta validar os gestos do sistema e a área segura em Android e iOS reais. Caso anterior a este lote, reproduzido em Edge: com a gaveta aberta, passar de 768 para 1024 px, focar o conteúdo e voltar a 768 px reabre a gaveta sem colocar o foco no interior.
- **UX-09:** confirmar recuperação transversal após erro nos estados de carga, vazio e erro, incluindo Comunicações e Módulos.
- **Configuração → Máquinas/Serviços:** confirmar aceitação visual da gestão e do seletor, incluindo a regressão a 390/1024 px do lote 1.
- **Consola Admin:** avaliar no launcher a confiança no certificado TLS, o terminal SSH, o estado da ligação e o DPI. Na consola web, validar teclado, contraste, cópia de comandos e prevenção de duplo envio. Na plataforma partilhada, confirmar a identidade do cliente e apresentar o processo de cópias do `gf-clientes`. O alerta global e as ações atuais assumem que existe um agente de backup. Em Análise de desempenho, distinguir resultados medidos de valores de disponibilidade pré-definidos. Coordenar estas correções com a operação multi-instância.

[Contrato visual](UI-GUIDELINES.md).
