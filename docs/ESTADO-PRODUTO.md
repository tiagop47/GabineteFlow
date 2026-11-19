# Estado e aceitação de produção

Atualizado em 19/11/2026. Este é o registo único de pendências; contratos e procedimentos estão no [índice](README.md). O estado do repositório não prova atualização da instância em uso.

## Implementado

- Uma empresa por instalação, vários gabinetes, provisionamento explícito no Admin e equipa gerida pelo líder. Sem limite de utilizadores nem expiração automática da subscrição; suspensão e cancelamento continuam a bloquear.
- Agenda, horários opcionais, permissões por profissional, pacientes partilhados pela empresa, marcação online sujeita a aprovação, POS e caixa com fechos persistentes.
- O lote 1 em `integ/lote1` integra a página pública do gabinete, o perfil público, o catálogo de serviços, a publicação de máquinas, o agrupamento dos pedidos na Área de cliente e a reativação da Agenda Inteligente.
- Lembretes de 24 horas, aniversários com data local ou XD, recusas, outbox persistente, reconciliação e avisos de saldo/falhas.
- XD opcional, primeira ligação com revisão, sincronização de contactos e deteção de conflitos; escrita limitada e desligada por omissão. Limites em [XD-VALIDACAO.md](XD-VALIDACAO.md).
- Instalador, atualizador, backups com novas tentativas após falha, preservação de chaves e retenção de dados técnicos/imagens/releases. Manuais em [VPS](../deploy/vps/README.md) e [local](../deploy/local/README.md).
- Aplicação instalável (PWA), cache de ficheiros estáticos e página sem ligação, sem respostas da API na cache. Janela Windows para abrir o painel Admin por túnel SSH; contratos no [frontend](../frontend/README.md) e no [manual VPS](../deploy/vps/README.md).

## Validação local mais recente

Resultados de 19/11/2026 da árvore anterior ao lote 1 (polimento UI G1–G7, acesso por email/Área de cliente, aviso de privacidade, UX-04/UX-12/UX-13/16, suite visual V1 e E2E E1):

- **Regressão visual determinística (`npm --prefix frontend run e2e:visual`):** **69/69** aprovados (161 capturas de baseline em 390/1024/1440, estados carregado/vazio/erro/carga, 0 violações `axe`, 0 scroll horizontal, 0 elementos cortados, 0 alvos <40px; log `.local/ui-integration-visual-check.log`).
- **E2E funcionais em stack descartável (`scripts/E2E-Local.ps1` com PostgreSQL 18 descartável autorizado):** **9/9** aprovados (1 opcional ignorado: `visual-sweep.spec.ts`), incluindo `clinic`, `login` (390/1024/1440), `online-booking`, `responsive` (todas as rotas em 360/390/768/844/1024 com 0 achados), `sales-pages`, `sales` e `workspace` (log `.local/ui-integration-e2e.log`).
- **Gate integral obrigatório (`scripts/Validar.ps1 -RequireClean`):** executado automaticamente pelo hook `.githooks/pre-push` sobre o commit final com árvore limpa (auditoria de dependências, CSharpier, Prettier, ESLint, `lint:ui`, `lint:contrast`, build/testes Angular, build Release + todas as suites backend com PostgreSQL 18 e MariaDB 10.11 descartáveis, e testes dos scripts VPS). Dois opcionais continuam ignorados: volume prolongado e ligação ao XD real; não contam como sucesso.

As bases PostgreSQL/MariaDB foram descartáveis e a sua execução foi autorizada pelo utilizador. Esta prova é local; não equivale à aceitação real abaixo. Alterações de código posteriores exigem nova validação integral.

No lote 1, os testes PostgreSQL ficaram por executar, incluindo persistência/publicação da homepage e aprovação concorrente na Agenda Inteligente. As suites assinalaram 248 testes ignorados e 22 falhas no fixture do Admin por falta de base configurada. A verificação visual mantém em aberto a apresentação dos serviços em Configuração a 390 e 1024 px. O gate integral do lote está pendente.

## Falta fechar antes de aceitar a instalação

| Área                     | Prova que falta                                                                                                                                                                                                                                                                                                    |
| ------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Instalação e recuperação | Instalar, repetir instalação, atualizar, reiniciar e restaurar numa VM/VPS, conservando dados, contas, chaves/certificados e permissões runtime/entitlements. Confirmar SSH real, Admin apenas por túnel, domínio e emissão HTTPS real.                                                                            |
| Percurso da clínica      | Testar no browser uma empresa com vários gabinetes, líder, receção e profissional: criar, atribuir, renomear, desativar/reativar, revogar acesso e voltar a entrar; agenda, pacientes, recebimentos e fecho.                                                                                                       |
| SMS                      | Executar a [aceitação controlada](SMS-ATIVACAO.md#aceitação): autenticação/saldo/remetente da conta real, confirmação, lembrete, aniversário, cancelamento/reagendamento e prova de receção no número de teste autorizado. Confirmar código real de saldo esgotado e a base legal antes da abertura aos pacientes. |
| XD, se ativado           | Provar transporte privado VPS → gabinete, conta limitada e percursos com XD aberto/fechado. Primeiro vínculo/importação automática e falha inicial do importador ainda precisam de testes próprios. O arranque sem XD é suportado.                                                                                 |
| Interface                | Obter aceitação humana em browser e telemóvel físico para a homepage, editor do perfil, serviços, Área de cliente e aprovação na Agenda Inteligente. Revalidar relatórios e a instalação da PWA no endereço HTTPS da VPS. |

O HTTP 500 intermitente na primeira validação MVC recebeu `MvcValidationWarmup`; a hipótese não foi reproduzida de forma determinística. Se voltar a ocorrer, recolher o erro sanitizado no Admin e corrigir a causa antes de aceitar esse percurso.

Há testes locais de restauro e fornecedor simulado; não substituem backup/restauro com disco real numa VM nem receção de SMS. Não testar sobre pacientes reais. Não criar ou arrancar contentores sem pedido do utilizador; quando um check depender deles, registar a limitação.

## Trabalho de código pendente

### Área de cliente

Faltam a validação da entrega do link de entrada pelo Mailgun num endereço de teste autorizado, as contrapropostas e a aceitação na instalação. Ver [contrato da sessão](PACIENTES-ORGANIZACAO-API.md#sessão-da-área-do-paciente).

Cada clínica deve validar e publicar o aviso «Privacidade e cookies» com os dados reais do responsável, verificar os cookies e fornecedores na instalação e fechar as bases legais e acordos de subcontratação aplicáveis antes da abertura. Ver [configuração do aviso](MARCACAO-ONLINE.md#aviso-de-privacidade-e-cookies).

### Página pública do gabinete — lote 1

- Servir título, descrição e metadados Open Graph no HTML inicial de `/g/:slug` e devolver HTTP 404 nessa rota para endereços indisponíveis. Atualmente, o Angular define o título e a descrição após carregar e o 404 vem da API.
- Separar as páginas públicas do manifesto e do service worker da aplicação interna.
- Rever a possibilidade de manter a homepage informativa ao suspender pedidos online. O lote partilha a ativação da marcação online, pelo que suspender a marcação também retira a homepage.
- Logótipo, fotografia de capa e galeria continuam adiados.

### Página pública com fotografias — 15/11/2026

O gate de 15/11 aplicou as migrations `Equipment` e `OnlineBookingPhotos` em bases descartáveis e aprovou os sete testes PostgreSQL de conflitos de máquinas. Faltam persistência e concorrência em PostgreSQL para as fotografias de profissionais, restauro de imagens e aceitação humana na instalação. Cartões de disponibilidade e fotografias de máquinas em `/marcar/:slug` continuam pendentes. Ver [contrato da marcação](MARCACAO-ONLINE.md#cartões-de-disponibilidade-e-fotografias).

### Segurança e privacidade — revisão de 06/11/2026

Auditoria de 15/11/2026 (Codex): `scripts/Validar.ps1` executou `scripts/Auditar-Dependencias.ps1`, aprovado com código 0, NuGet direto/transitivo e npm frontend incluindo desenvolvimento; raiz sem dependências npm. Sem vulnerabilidades conhecidas ou falhas de consulta reportadas nas fontes consultadas; relatório final `.local/dependency-audit/20261115-170625-8a0dc13f/`. Nenhuma dependência nova no lote de fotografias; isto não garante ausência de vulnerabilidades.

Atualização de 10/11/2026 (Codex): `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Auditar-Dependencias.ps1` terminou com código 0, sem vulnerabilidades conhecidas nas fontes consultadas, abrangendo NuGet direto/transitivo e npm frontend incluindo desenvolvimento; a raiz não declara dependências npm. Relatórios: `.local/dependency-audit/20261110-210839-c665fb9a/`. Nenhuma falha de consulta reportada; não constitui garantia de ausência de vulnerabilidades.

O sanitizador atual cobre contactos/NIF/segredos e parâmetros de pesquisa; a descrição de 06/11 abaixo é histórica. Para novos erros 5xx, `ExcecoesMiddleware` passou a enviar apenas tipos e SQLSTATE como descrição, conservando stack e traceId, sem mensagens livres de exceções. Duas regressões com nome e texto clínico fictícios falharam antes e passaram depois; os 13 testes do middleware passaram. Esta correção não limpa erros históricos nem fecha a revisão de outros chamadores/metadados. O gate integral e a aceitação em instalação continuam pendentes.

Resultados de revisão do código em `a45d33f`; não são prova de exploração na instalação. O sanitizador foi executado com dados fictícios e deixou passar email e telefone em texto livre. Em 06/11, `npm audit`, executado em `frontend/` e incluindo dependências de desenvolvimento, reportou zero vulnerabilidades conhecidas. Backend: auditoria NuGet não executada nessa revisão. O comando `dotnet test Tests/Infrastructure.Tests/Infrastructure.Tests.csproj --artifacts-path ../.local/security-review-tests --verbosity minimal`, executado em `backend/`, não chegou a produzir resultados de testes; a saída observada ficou no restauro de dependências. Sem alterações de código, envios, operações sobre dados ou ensaio de restauro nesta revisão.

Para fechar cada correção, registar reprodução anterior, regressão que falha antes e passa depois, comandos, resultados e limitações. A validação integral continua sujeita às condições do [AGENTS.md](../AGENTS.md).

| Prioridade | Pendência e evidência                                                                                                                                                                                                                                                              | Prova exigida para fechar                                                                                                                                                                                                                                                                                                                                                                                                                                                                     |
| ---------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Média      | `deploy/vps/backup.sh` produz `.tar.gz` sem cifra com base, configuração, chaves e certificado privado, independentemente da cifra configurada no painel. O agente também permite cópias locais sem cifra quando não há destinatários `age`.                                       | Definir no contrato VPS a política para cópias manuais, locais e temporárias; implementar a proteção e provar cifra, falha segura, permissões e restauro, com chave privada guardada fora da VPS. Preservar a recuperação de instalações e arquivos existentes.                                                                                                                                                                                                                               |

Reservas e atribuições de implementação ficam na [coordenação](COORDENACAO-AGENTES.md). As regras preventivas estão no [AGENTS.md central](../AGENTS.md); não significam que estas correções já estejam implementadas.

### Outras pendências

- Atualizar o inventário da coleção Postman: `npm run test:api:check` em 03/11/2026 valida JSON, 251 scripts e 220 pedidos com asserções, mas falha por só representar 95/120 operações dos controllers (25 em falta). Esta lacuna já existe sem as alterações PWA/painel/limpeza; a coleção funcional, o verificador e os controllers não foram alterados por esse trabalho.
- Disponibilizar a escolha de `SslMode` por ligação XD no painel antes de exigir essa configuração no percurso remoto; ver [transporte XD](XD-VALIDACAO.md#configuração-e-transporte).
- Migrar as consultas legadas de Communications para LINQ onde EF tem equivalente, preservando reclamações da outbox e reservas de crédito atómicas. Dono e âmbito em [coordenação](COORDENACAO-AGENTES.md).
- A preparação de código/arquivo com um único comando e checksum continua sem aceitação fechada; o procedimento atual parte de uma cópia do projeto conforme o manual da VPS.

## Auditoria UI/UX de 07/11/2026

O histórico dos lotes UX-01 a UX-16 e G1 a G7 está no Git (`git log -p -- docs/ESTADO-PRODUTO.md docs/COORDENACAO-AGENTES.md`). Mantêm-se o [contrato visual](UI-GUIDELINES.md) e a aceitação humana em browser e telemóvel físico.

- **UX-03:** a gaveta móvel já desloca e restaura o foco e fecha com Escape. Continua por validar o isolamento do foco e do scroll do fundo com a gaveta aberta.
- **UX-09:** há correções de carga, vazio e erro em vários percursos. A confirmação transversal de recuperação nas áreas do pedido original continua em aberto na [coordenação](COORDENACAO-AGENTES.md).

## Adiado por decisão de produto

- Escala, monitorização/publicação para várias VPS e alterações para um segundo cliente: apenas quando houver esse cliente.
- Otimização incremental da importação XD e carga com muitos anos de dados: medir no primeiro XD real; a consulta com `EXISTS` não foi identificada como N+1.
- Faturação, stock, descontos e pagamento repartido no POS ficam fora desta versão. A faturação continua no XD ou no sistema fiscal externo utilizado pela clínica.

Não há garantia de propagação da escrita de contactos para vários terminais/nuvem XD; o risco foi aceite para o cenário atual, com escrita desligada por omissão. Rever antes de ativar numa instalação com mais postos.
