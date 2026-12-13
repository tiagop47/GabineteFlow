# Módulo de horários e marcações

## Conclusão antecipada

`POST /api/appointments/{id}/complete`: sem corpo, sessão, CSRF, If-Match, gestão da marcação (funcionário só próprias). Exige aceite, Scheduled/Confirmed e início anterior ao relógio do servidor.

Durante a sessão, concluir define EndsAt=agora UTC, Completed e incrementa versão uma vez; liberta o restante intervalo sujeito a horários/conflitos. Após fim previsto, preserva esse fim. Preço/pagamento mantidos. Alteração e Appointment.Completed atómicos com locks de agenda.

200 com marcação/ETag; 400 transição inválida (inclui início futuro/atual e pedido pendente), 401 sem sessão, 403 sem capacidade, 404 fora do âmbito, 412 versão obsoleta. UI: «Terminar agora e libertar agenda», explicar antes de confirmar e atualizar após sucesso.

## Agenda partilhada e vista por funcionário

Vista diária agrupa ≥3 canceladas visualmente sobrepostas na coluna: «N canceladas» abre resumos autorizados, preservando pesquisa/estados/contagens/disponibilidade.

Vista diária: profissionais ativos em colunas, passos 15min, horas/cabeçalho fixos; inativos com marcações no intervalo continuam visíveis. Canceladas nos 40% à direita deixam hora livre; ativas sobrepostas em faixas próprias. Pesquisa sem acentos/telefone normalizado destaca/localiza.

`GET /api/agenda/team?from=<ISO-offset>&to=<ISO-offset>` devolve `{ resources, appointments }` no gabinete da sessão, até 8 dias. Acima de 5000 marcações pede um intervalo menor. A projeção inclui nome/telefone do cliente, serviço, profissional, instantes, estado, presença e versão, sem preços, notas, NIF, email, ficha clínica ou dados de faturação XD. A leitura por funcionários depende das [permissões por funcionário](EQUIPA-E-AGENDA-API.md#permissões-por-funcionário). `Agenda.TeamBilled` consulta o XD para filtrar as consultas de colegas. A UI atualiza a cada 60 segundos, salvo durante diálogos.

Falha inicial/troca de período: erro com «Tentar novamente», estatísticas «—», nunca dia vazio/zeros. Atualização falhada no mesmo período pode conservar dados com hora do último sucesso. Pesquisa não anuncia resultados atuais durante carga/falha inicial.

«Nova marcação»: erro na leitura de serviços/profissionais com repetição dentro do diálogo; não sugerir falta de configuração. Formulário só com opções válidas; configuração vazia tem aviso próprio. Cancelar sempre disponível. Repetir conserva paciente/hora, não grava nem reinstala pesquisa/seleção.

`POST /api/appointments/{id}/attendance` recebe `{ state: "Expected" | "Arrived" | "InService" }`, CSRF e `If-Match`. Presença progride `Expected → Arrived → InService`, apenas em Scheduled/Confirmed, com incremento de versão e auditoria `Appointment.AttendanceChanged` na mesma transação. Antes de iniciar atendimento, «Anular chegada» permite `Arrived → Expected`, com as mesmas proteções; depois de InService a reversão é recusada. Reagendar repõe `Expected`. Estado comercial/ocupação mantém-se: chegada e atendimento não libertam o recurso. Funcionário só altera as próprias consultas; líder/receção podem gerir as do gabinete. Versão obsoleta: 412; transição inválida: 400; consulta de colega pelo funcionário: 404.

Detalhe: ações visíveis de chegada/atendimento, reagendamento e pagamento; «Mais ações» para confirmação, falta, cancelamento e anular chegada conforme estado. Cancelar confirma cliente/data/hora/irreversibilidade. Após cancelar ou reagendar, o detalhe apresenta o resultado do aviso automático devolvido em `notice` (`{ channel, status: "scheduled" | "none", reason? }`) com atalhos manuais de telefone/WhatsApp quando não há envio automático. Hoje → A seguir abre o mesmo detalhe. Sem agenda de equipa, só coluna própria e lista sem Funcionário.

`POST /api/appointments/{id}/reschedule` aceita `{ startsAt, durationMinutes, practitionerId? }` com CSRF e `If-Match`. Omitir `practitionerId` conserva o profissional atual. Alterar o profissional exige Admin ou Receção (funcionário recebe 403 ao indicar colega), valida profissional ativo e associado ao gabinete sob locks determinísticos de profissionais/equipamento/colaboradores/paciente, aplica sobreposições, deslocação, horário habitual opcional (`Appointment.OutsideUsualHours`), versão 412, audita `Appointment.PractitionerChanged` e reflete a mudança no planeamento de notificações.

`POST /api/appointments/{id}/arrival` regista a chegada com CSRF e `If-Match` e audita `Appointment.ArrivalRegistered`. A permissão adicional `Agenda.Team` permite a operação nas consultas dos colegas do gabinete.

**Sobreposições.** As exclusões PostgreSQL usam `(ClinicId, PractitionerId, intervalo)`, `(StaffOrganizationId, StaffMemberId, intervalo)` e `(OrganizationId, PatientId, intervalo)`. Colaboradores e clientes distintos podem ter consultas simultâneas. O conflito identifica cliente ou funcionário e não pode ser ignorado. Ver [concorrência](#concorrência).

## Utilização

A pesquisa em «Nova marcação» distingue carga, erro e ausência de resultados. «Alterar» volta à pesquisa e repõe o foco. Fechar um rascunho alterado exige confirmação.

**Configuração → Profissionais → Horário**: Admin autorizado define intervalos/pausas e ausências de dia inteiro; guardar fuso atual do gabinete no horário. Atalho dias úteis 09–13/14–18.

Horário habitual é do profissional, não funcionamento do gabinete. enforced=true filtra sugestões por intervalos/ausências; false/sem horário não filtra. Ativo sem intervalos não sugere vagas. Meia-noite exige intervalos nos dois dias; endMinute=1440 é fim do dia.

Criação/reagendamento manuais permitem horas extra/pausas/ausências combinadas com profissional, sem desativar horário. Auditar Appointment.OutsideUsualHours com ator/ID/instante na mesma transação, além da auditoria normal; repetição idempotente não duplica. Preservar atividade, agenda própria, âmbito, sobreposição e deslocações.

Alterar horário conserva marcações existentes, mesmo fora dos novos intervalos; sem cancelar/reagendar automaticamente. Versão obsoleta 412; inválido 400.

## Contrato HTTP

GET permite Admin e Practitioner, com `ReadOwnAvailability` a limitar o funcionário ao próprio perfil ativo (404 para colegas). PUT exige Admin. O gabinete vem do acesso autorizado e de `X-Establishment-Id`, sem `OrganizationId` ou `ClinicId` no corpo.

| Método | Caminho                                | Contrato                                                                                            |
| ------ | -------------------------------------- | --------------------------------------------------------------------------------------------------- |
| GET    | `/api/practitioners/{id}/availability` | `{ practitionerId, timeZone, enforced, windows, closedDates, version }`; sem configuração, versão 0 |
| PUT    | `/api/practitioners/{id}/availability` | `{ enforced, windows, closedDates, version }`; devolve a versão incrementada                        |

Intervalos `{ dayOfWeek, startMinute, endMinute }`: dias 0=domingo a 6=sábado, minutos 0–1440, início<fim; ≤56 intervalos semanais, ≤400 ausências. Datas ISO YYYY-MM-DD de 2000–2100. Sem sobreposição no mesmo dia; contiguidade permitida.

PUT exige CSRF/versão de GET (0 na primeira gravação): 412 obsoleta, 400 intervalos inválidos, 404 outro gabinete. Versão no corpo; mutações de marcação usam ETag/If-Match.

## Máquinas

Equipment pertence a um gabinete; Service.EquipmentId pode exigir uma máquina específica. Responsável sempre identificado; «Ocupa só a máquina» permite sessões simultâneas do mesmo profissional em máquinas distintas. Vagas só para serviços que a selecionam.

- Por omissão, um serviço ocupa o profissional e o colaborador associado. `occupiesPractitioner: false` exige uma máquina. As marcações copiam a regra e a máquina do serviço na criação e conservam ambas ao reagendar.
- Cada máquina tem um tempo de limpeza de 0 a 60 minutos, com 0 por omissão. O fim de ocupação fica registado na marcação e é calculado somando a limpeza ao fim da sessão. Alterar a limpeza recalcula, sob o lock da máquina, a ocupação das marcações aceites (sem aprovação pendente) que ainda não terminaram, exceto cancelamentos e faltas, e devolve 409 sem gravar alterações se houver sobreposição. Numa conclusão antecipada, o tempo de limpeza registado conta a partir do novo fim.
- A pesquisa de vagas interna e pública mantém os horários e as ausências do profissional. Quando o serviço ocupa o profissional, verifica também as marcações que o ocupam e os tempos de deslocação. Para a máquina, verifica o intervalo até ao fim da limpeza, tanto para a vaga proposta como para as marcações existentes. A duração, a hora de fim apresentada e o preço da sessão seguem o contrato habitual.
- As exclusões PostgreSQL protegem o paciente, as marcações que ocupam o profissional ou colaborador e o intervalo de ocupação da máquina. As exclusões aplicam-se a marcações agendadas, confirmadas e concluídas após aceitação. A máquina volta a estar disponível no instante em que termina a limpeza. Os conflitos devolvem 409.
- A lista de espera exclui a vaga se a máquina estiver inativa ou em manutenção, ou se uma marcação agendada, confirmada ou concluída sem aprovação pendente ocupar a mesma máquina durante a vaga, incluindo o tempo de limpeza de ambas.
- Desativar uma máquina conserva as marcações existentes e a sua proteção. Bloqueia novas vagas, marcações, reagendamentos e aprovações com essa máquina. Um serviço só pode escolher uma nova máquina ativa do gabinete. Uma associação existente pode ser conservada.
- `GET/POST /api/equipment` e `PUT /api/equipment/{id}` exigem a política `Admin` do gabinete. A criação aceita `name`, `cleanupMinutes` e os campos públicos opcionais. A alteração recebe também `active` e `version`. Omitir o tempo de limpeza ou os campos públicos conserva os valores atuais. Nome repetido devolve 409 e versão obsoleta devolve 412. A publicação segue o [contrato da página pública](MARCACAO-ONLINE.md#perfil-público-e-publicação).
- Na alteração de um serviço, omitir `equipmentId` ou `occupiesPractitioner` conserva o valor atual. Enviar `equipmentId: null` retira a associação e repõe o regime de ocupação do profissional. Enviar simultaneamente `occupiesPractitioner: false` devolve 400.
- A migration `MachineOnlyScheduling` conserva o regime anterior para os dados existentes, com ocupação do profissional e zero minutos de limpeza. Reverter a migration volta a exigir exclusividade do profissional e do colaborador. Se já houver sessões incompatíveis com essas exclusões, o PostgreSQL recusa a reversão.

### Quadro de máquinas («Máquinas hoje»)

`GET /api/equipment/board?date=AAAA-MM-DD&equipmentId=` (política `Clinic`, `no-store`) serve a receção e o Admin. Um funcionário precisa da permissão de agenda da equipa. Com a variante «só faturadas», não recebe os nomes dos clientes dos colegas. A resposta inclui as máquinas ativas e as inativas com sessões no dia. Uma máquina desconhecida ou de outro gabinete devolve 404 e uma data inválida devolve 400. Os campos são calculados com o relógio do servidor (`nowUtc`):

- `status`: `Free`, `InSession` (sessão em `[início, fim)`), `Cleaning` (em `[fim, fim da limpeza)`), `Maintenance` ou `Inactive`. Manutenção e inativa prevalecem. Inclui `currentEndsAtUtc` e `busyUntilUtc`.
- `nextFreeStartsAtUtc`: primeira vaga de hoje, a partir de agora em passos de 5 minutos, para o serviço ativo mais curto da máquina. Usa a pesquisa interna de vagas com limpeza e regras do profissional, e inclui `nextFreeServiceId` e `nextFreePractitionerId`. Fica `null` sem vaga, em manutenção ou numa máquina inativa.
- `sessions`: sessões do dia que ocupam a máquina, com nome do cliente, serviço, duração, estado e fim da limpeza. Pedidos online pendentes, cancelamentos e faltas ficam de fora.

`/maquinas-hoje` apresenta estados do servidor sem recalcular. Contagem decrescente: nowUtc + tempo monotónico. Atualiza cada 60s visíveis, conserva última leitura em falha. «Marcar agora» abre editor com serviço/hora/profissional da vaga.

Aprovar um pedido online, com ou sem ficha existente, aplica a limpeza atual da máquina, tal como reagendar.

## Serviços e tipos de catálogo

- Serviços aceitam `description` em texto simples, até 500 caracteres. Na alteração, omitir o campo conserva a descrição e enviar `null` ou texto vazio limpa-a.
- `GET /api/services/page?status=active|inactive|all` filtra pelo estado no servidor. A omissão equivale a `all` e um valor desconhecido devolve 400. Os resultados incluem `active` e `description`.
- `PUT /api/services/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF. Devolve o serviço atualizado, 404 fora do gabinete e 412 para versão obsoleta. Desativar retira o serviço da oferta pública e conserva as marcações existentes. Reativar com uma máquina associada inativa devolve 400.
- `PUT /api/catalog-types/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF para arquivar ou restaurar tipos de serviço ou profissional. Um tipo arquivado pode ficar associado à entidade que já o usa. Escolhê-lo para uma nova associação devolve 400. A lista conserva os tipos arquivados e expõe `active`. A descrição opcional do tipo tem até 300 caracteres.
- `GET /api/catalog-types` lista tipos `Service` e `Practitioner` no gabinete autorizado. `POST /api/catalog-types` e `PUT /api/catalog-types/{id}` exigem Admin. A API rejeita tipos de outro gabinete ou catálogo. Serviços e profissionais aceitam `typeId` opcional. `PUT /api/services/{id}`, `PUT /api/practitioners/{id}` e `PUT /api/catalog-types/{id}` devolvem 409 para versão obsoleta. As marcações conservam o nome e o preço registados.

## Concorrência

Criações adquirem locks transacionais PostgreSQL pela ordem intenção idempotente → `clinic-schedule` → profissional → serviço → máquina → colaborador → paciente. Alterações de marcação adquirem `clinic-schedule` → profissional → máquina → colaborador → paciente quando reagendam (podem criar uma marcação futura que invalida a mudança de fuso). Alterações de disponibilidade adquirem `clinic-schedule` → o mesmo lock de profissional. A ordem fixa evita ciclos e coordena várias instâncias da API sem locks de memória.

`clinic-schedule:{clinic}` é o protocolo partilhado da mudança de fuso: `PUT /api/workspace` e `PUT /api/organization/establishments/{id}` adquirem-no antes de verificar horários e marcações futuras, tal como os escritores de horários e marcações antes de ler o fuso ou gravar. Isto impede que o primeiro horário ou a primeira marcação futura seja gravado com o fuso antigo enquanto a mudança de fuso está por confirmar. A marcação online segue a mesma ordem: o pedido público (depois de `public-booking:{clinic}` e da verificação de repetição), a contraproposta, a aceitação pelo cliente e a aprovação de pedido online. A aceitação adquire-o antes do `FOR SHARE` sobre o estabelecimento, porque a edição do gabinete adquire o mesmo lock e só depois a linha `FOR UPDATE`. No pedido público, a pesquisa de vagas corre fora do lock e a vaga escolhida é revalidada sob os locks de agenda (gabinete, profissional, serviço, máquina e colaborador) antes de gravar; se tiver sido retirada, alterada ou ocupada, responde 409 sem gravar.

Horário e marcação manual podem ambos gravar; lock ordena e avaliação de horas extra usa configuração então vigente. Falha reverte auditoria. Exclusões PostgreSQL são garantia final de não sobreposição, não substituídas por consulta prévia.

Verificar intervalo UTC completo (pausas, meia-noite, hora repetida de Lisboa); editor trata horas locais inexistentes/ambíguas, API exige offset explícito.

Além do lock de profissional por gabinete, paciente/colaborador coordenados na empresa. Conta↔colaborador e StaffConcurrency preservam agenda pessoal e deslocações entre gabinetes. Horas extra não ultrapassam conflitos reais.

Alterar o tempo de deslocação verifica as marcações ativas aceites que ocupam o profissional. Os pedidos pendentes e as sessões que ocupam apenas a máquina continuam a contar para impedir a desativação quando há marcações futuras. Atribuir um perfil mantém a associação dos pedidos pendentes ao colaborador e reserva a verificação de disponibilidade para a aceitação. Uma atualização que conserva o intervalo, como chegada, confirmação ou liquidação gratuita, pode ser registada por um utilizador autorizado mesmo quando o colaborador da marcação está inativo.
