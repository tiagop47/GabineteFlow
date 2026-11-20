# Estado e aceitação de produção

Atualizado em 20/11/2026. [Contratos e procedimentos](README.md). O estado do repositório não prova atualização da instalação em uso.

## Épico: plataforma multi-instância e presença pública

| Bloco | Estado | Branch/commit | Prova em falta |
| --- | --- | --- | --- |
| Lote 1 · Homepage `/g/:slug`, perfil público, serviços flexíveis e máquinas publicáveis | integrado | `integ/lote1` · `eb995d7` | PostgreSQL (persistência e publicação), regressão visual da Configuração a 390/1024 px, gate e aceitação humana |
| Lote 3 · Agenda Inteligente reativada | integrado | `integ/lote1` · `3b83c51` (origem `e0262c3`) | PostgreSQL, incluindo aprovação concorrente |
| Ronda 2 · Polimento UI | em curso | `wt/ui2` | Regressões e aceitação em browser/telemóvel |
| Operação multi-cliente · `compose.plataforma.yaml` + `compose.cliente.yaml`, base+papel por cliente, Caddy por host | por fazer | — | Dois clientes sintéticos isolados na mesma VPS de teste, papéis sem acesso cruzado |
| Operação multi-cliente · scripts `gf-clientes` (novo, atualizar em massa, suspender, remover, backup/restauro por base) | por fazer | — | Regressões dos scripts, atualização com falha a meio e reversão, restauro de um cliente |
| Acesso por túnel SSH com seleção de cliente (`Painel-Admin-VPS*.ps1`) | por fazer | — | Loopback, chave SSH, sem segredos SMS locais |
| Migração da VPS atual para o layout multi-instância | por fazer | — | Backup verificado, corte e reversão ensaiados; autorização do utilizador |
| F1 multi-empresa partilhada (RLS) | arquivado | `wt/f1a`, `wt/f1b` | — (substituído pela multi-instância) |
| Lote 2 · Fotografias e cartões de máquinas em `/marcar/:slug` (armazenamento interno, sem Cloudinary) | por fazer | — | Publicação, imagens inválidas, disponibilidade por serviço, conflitos, restauro e browser |
| Lote 4 · Contrapropostas de horário na Área de cliente | por fazer | — | Revalidação e aceitação atómica da vaga, reenvio idempotente e acesso só aos pedidos próprios |
| Open Graph, título e descrição no HTML inicial e HTTP 404 real em `/g/:slug` | por fazer | — | Resposta HTTP e HTML inicial para endereços válidos e indisponíveis |
| PWA fora das páginas públicas | por fazer | — | Manifesto e âmbito do service worker verificados no browser |
| Arquitetura de integrações ERP (só documento) | por fazer | — | Revisão do contrato |
| Modo rápido de `Validar.ps1` | por fazer | — | Validar o percurso rápido e preservar o gate integral |

**Bloqueios.** Sem autorização para contentores, os ensaios PostgreSQL/isolamento e o gate do épico estão pendentes. O DNS de cada cliente aponta para a VPS e o Caddy emite os certificados. [Contrato multi-instância](PLATAFORMA-MULTI-INSTANCIA.md).

**Validação registada em 19/11.** Em `3b83c51`, Angular 541/541, backend 796 aprovados, 248 ignorados e 22 falhas no fixture Admin sem PostgreSQL. Builds, lints, formatação, verificação EF e diff aprovados. Visual 70/74. Logs `.local/lote1-*.log`. Na revisão anterior ao lote, a integração UI teve 69/69 visuais e 9/9 E2E com stack descartável (uma suite opcional ignorada) e passou o gate integral sobre árvore limpa. Volume prolongado e XD real ficaram por executar.

## Falta fechar antes de aceitar a instalação

| Área | Prova em falta |
| --- | --- |
| Instalação e recuperação | Instalar, repetir instalação, atualizar, reiniciar e restaurar numa VM/VPS, conservando dados, contas, certificados/chaves e permissões runtime/entitlements. Confirmar SSH real, Admin por túnel, domínio e HTTPS. |
| Percurso da clínica | Browser com vários gabinetes, líder, receção e profissionais. Criar, atribuir, renomear, desativar/reativar, revogar acesso e voltar a entrar. Provar agenda, pacientes, recebimentos e fecho. |
| SMS | [Aceitação controlada](SMS-ATIVACAO.md#aceitação) com autenticação, saldo, remetente, confirmação, lembrete, aniversário, cancelamento/reagendamento, código real de saldo esgotado e receção em número de teste autorizado. Confirmar a base legal antes da abertura. |
| XD, se ativado | Transporte privado VPS → gabinete, conta limitada, XD aberto/fechado, primeiro vínculo/importação automática e falha inicial do importador. |
| Interface | Aceitação humana em browser e telemóvel físico para homepage, editor, serviços, Área de cliente, Agenda Inteligente e restantes lotes UX. Revalidar relatórios e instalação da PWA no HTTPS da VPS. |
| Área de cliente | Link Mailgun num endereço de teste autorizado. Provar em PostgreSQL persistência/concorrência da identidade por email e titularidade de pedidos. Na instalação, validar e publicar o [aviso de privacidade e cookies](MARCACAO-ONLINE.md#aviso-de-privacidade-e-cookies), inventariar cookies/fornecedores e fechar bases legais e acordos de subcontratação. |
| Fotografias de profissionais | Persistência e concorrência PostgreSQL, restauro e aceitação humana. O gate de 15/11 aplicou `Equipment` e `OnlineBookingPhotos` em bases descartáveis e aprovou 7 testes PostgreSQL de conflitos de máquinas. |

O ensaio concorrente de R14 reproduziu a falha na primeira validação MVC de `OnlineBookingRequest`, seguida da mesma exceção numa validação sequencial da cache afetada. A API e o Admin preparam os metadados de parâmetros e tipos, incluindo records aninhados, antes de aceitar pedidos. O ensaio sem PostgreSQL compara 300 arranques a frio e 300 com preparação, usando dados sintéticos.

## Segurança e privacidade

- **Cópias e restauro.** `backup.sh` aplica a política `age` e preserva cópias anteriores se a leitura ou a cifra falhar (`3b3da15`). Sem destinatários configurados, agente e backup manual ainda admitem cópias locais em claro. O trabalho temporário e arquivos antigos também exigem proteção. Fechar política, permissões, cifra e restauro real com chave privada fora da VPS, preservando a recuperação de instalações e arquivos existentes.
- **Teste de backup intermitente.** `deploy/vps/tests/backup-agent-test.sh` ainda usa pipelines `tar | grep -q` sob `pipefail`. O gate de 08/11 falhou com «arquivo local sem dump» e o teste isolado passou. Um arquivo sintético confirmou a possibilidade de SIGPIPE (`tar=141`, `grep=0`). Rever as três asserções mantendo a deteção de arquivo/dump/certificado inválidos e repetir o gate.
- **Erros históricos e outros chamadores.** `3b3da15` introduziu a sanitização e descrições 5xx sem mensagem livre de exceção. Ainda é preciso rever chamadores/metadados e avaliar dados históricos. Para fechar, conservar reprodução, regressão antes/depois, resultados e limites.
- **Dependências.** Em 15/11, `scripts/Validar.ps1` executou `scripts/Auditar-Dependencias.ps1`, saída 0, NuGet direto/transitivo e npm frontend incluindo desenvolvimento. Nenhuma vulnerabilidade conhecida ou falha de consulta reportada nas fontes consultadas. Relatório `.local/dependency-audit/20261115-170625-8a0dc13f/`. Em 19/11, revisões focadas do portal reportaram falha de consulta NuGet. Repetir para a revisão a entregar.

## Outras pendências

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

## Auditoria UI/UX de 07/11/2026

- **UX-03:** confirmar isolamento de foco e scroll do fundo com a gaveta móvel aberta. Escape e restauro de foco já existem.
- **UX-09:** confirmar recuperação transversal após erro nos estados de carga, vazio e erro, incluindo Comunicações e Módulos.
- **Configuração → Máquinas/Serviços:** confirmar aceitação visual da gestão e do seletor, incluindo a regressão a 390/1024 px do lote 1.
- **Consola Admin — propostas sem reserva:** avaliar no launcher confiança no certificado TLS, terminal SSH, estado da ligação e DPI e, na consola web, cópia de comandos com feedback, contraste, menu móvel (Escape e `aria-expanded`), prevenção de duplo envio e alvos táteis. Coordenar com a operação multi-instância.

[Contrato visual](UI-GUIDELINES.md).
