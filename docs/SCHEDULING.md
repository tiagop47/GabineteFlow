# Módulo de horários e marcações

## Conclusão antecipada

`POST /api/appointments/{id}/complete` mantém o contrato existente: sem corpo, com sessão, CSRF e `If-Match`. Requer permissão de gestão da marcação; um funcionário só pode concluir as suas próprias consultas. A marcação tem de estar aceite, em Scheduled/Confirmed e com início anterior à hora atual do servidor.

Se a consulta ainda decorre, a conclusão define `EndsAt` como a hora atual UTC do servidor, muda o estado para Completed e incrementa a versão uma vez. O intervalo restante fica disponível nas pesquisas de vagas e para novas marcações, sujeito aos horários e restantes conflitos. O preço previsto e o pagamento registado mantêm-se. Se o fim previsto já passou, concluir conserva esse fim, sem prolongar a ocupação. A alteração e a auditoria `Appointment.Completed` são gravadas na mesma transação e usam os bloqueios de agenda existentes.

A resposta 200 devolve a marcação atualizada e o novo ETag. Mantêm-se 400 para transições inválidas (incluindo antes/no instante inicial e pedidos online pendentes), 401 sem sessão, 403 sem capacidade, 404 fora do âmbito e 412 para versão obsoleta. Na UI, durante a consulta, a ação «Terminar agora e libertar agenda» explica o efeito antes de confirmar; a agenda atualiza após sucesso.

## Agenda partilhada e vista por funcionário

A vista diária agrupa três ou mais canceladas visualmente sobrepostas na mesma coluna. O botão «N canceladas» abre o resumo de cada uma, sujeito às permissões existentes. O agrupamento conserva pesquisa, estados, contagens e disponibilidade.

A vista diária mostra os profissionais ativos lado a lado em passos de 15 minutos, com horas e cabeçalho fixos. Profissionais inativos com marcações no intervalo continuam visíveis. Canceladas ficam nos 40% à direita da coluna, deixando a hora livre para marcar. Sobreposições visuais entre marcações ativas usam faixas próprias. A pesquisa por nome sem acentos ou telefone normalizado destaca e localiza os resultados.

`GET /api/agenda/team?from=<ISO-offset>&to=<ISO-offset>` devolve `{ resources, appointments }` no gabinete da sessão, até 8 dias. Acima de 5000 marcações pede um intervalo menor. A projeção inclui nome/telefone do cliente, serviço, profissional, instantes, estado, presença e versão, sem preços, notas, NIF, email, ficha clínica ou dados de faturação XD. A leitura por funcionários depende das [permissões por funcionário](EQUIPA-E-AGENDA-API.md#permissões-por-funcionário). `Agenda.TeamBilled` consulta o XD para filtrar as consultas de colegas. A UI atualiza a cada 60 segundos, salvo durante diálogos.

Uma falha inicial ou ao mudar de período não é um dia vazio: as estatísticas mostram «—», não zeros, e existe «Tentar novamente». Uma falha de atualização do mesmo período pode conservar dados já lidos, identificados pela hora do último sucesso. Não anunciar resultados de pesquisa como atuais enquanto a leitura inicial carrega ou falha.

Em «Nova marcação», falhar a leitura de serviços/profissionais mostra erro e repetição da leitura dentro do diálogo, sem sugerir que falta configurar o gabinete. O formulário só aparece após leitura válida com opções disponíveis; configuração vazia tem aviso próprio. Cancelar continua disponível durante carga/erro. A repetição conserva paciente e hora iniciais e não repete gravações nem instala novamente a pesquisa/seleção de serviço.

`POST /api/appointments/{id}/attendance` recebe `{ state: "Expected" | "Arrived" | "InService" }`, CSRF e `If-Match`. Presença progride `Expected → Arrived → InService`, apenas em Scheduled/Confirmed, com incremento de versão e auditoria `Appointment.AttendanceChanged` na mesma transação. Antes de iniciar atendimento, «Anular chegada» permite `Arrived → Expected`, com as mesmas proteções; depois de InService a reversão é recusada. Reagendar repõe `Expected`. Estado comercial/ocupação mantém-se: chegada e atendimento não libertam o recurso. Funcionário só altera as próprias consultas; líder/receção podem gerir as do gabinete. Versão obsoleta: 412; transição inválida: 400; consulta de colega pelo funcionário: 404.

O detalhe apresenta até três ações do percurso de chegada, atendimento e pagamento. «Mais ações» reúne confirmação de presença, reagendamento, falta, cancelamento e anulação de chegada, conforme o estado. Cancelar exige confirmação com cliente, data/hora e aviso de que não pode ser revertido. As linhas de «A seguir» em Hoje abrem este mesmo detalhe. Sem leitura da agenda de equipa, «A minha agenda» mostra apenas a coluna do próprio profissional e a lista dispensa a coluna Funcionário.

`POST /api/appointments/{id}/arrival` regista a chegada com CSRF e `If-Match` e audita `Appointment.ArrivalRegistered`. A permissão adicional `Agenda.Team` permite a operação nas consultas dos colegas do gabinete.

**Sobreposições.** As exclusões PostgreSQL usam `(ClinicId, PractitionerId, intervalo)`, `(StaffOrganizationId, StaffMemberId, intervalo)` e `(OrganizationId, PatientId, intervalo)`. Colaboradores e clientes distintos podem ter consultas simultâneas. O conflito identifica cliente ou funcionário e não pode ser ignorado. Ver [concorrência](#concorrência).

## Utilização

A pesquisa em «Nova marcação» distingue carga, erro e ausência de resultados. «Alterar» volta à pesquisa e repõe o foco. Fechar um rascunho alterado exige confirmação.

Em **Configuração → Profissionais → Horário**, um administrador autorizado do gabinete pode definir vários intervalos por dia, pausas entre intervalos e ausências de dia inteiro. Os horários usam o fuso horário do gabinete no momento da gravação; esse fuso fica guardado com o horário. Há um preenchimento rápido para dias úteis, 09–13 e 14–18.

O horário é uma referência habitual do profissional, não o horário de funcionamento do gabinete. `enforced=true` limita as sugestões automáticas de vagas aos intervalos configurados e exclui datas de ausência; com `enforced=false` ou sem horário, as sugestões não têm esse filtro. Um horário ativo sem intervalos deixa de sugerir vagas. Para atravessar a meia-noite, definir intervalos em ambos os dias; `endMinute=1440` representa o fim do dia.

Criação e reagendamento manuais podem usar horas extra, pausas ou dias fora da disponibilidade habitual, incluindo datas de ausência, após o operador combinar a exceção com o profissional. Não é necessário desativar o horário para toda a agenda. A operação fica registada com `Appointment.OutsideUsualHours`, ator, marcação e instante na mesma transação da alteração. A auditoria de criação/reagendamento continua a existir; repetição idempotente não duplica registos. Permanecem as restrições de profissional ativo, agenda própria, empresa/gabinete, sobreposição de paciente/profissional e deslocação entre gabinetes.

Alterar o horário habitual preserva todas as marcações existentes, mesmo que fiquem fora dos novos intervalos. Não há cancelamentos ou reagendamentos automáticos. Uma versão obsoleta continua a devolver 412; dados inválidos devolvem 400.

## Contrato HTTP

GET permite Admin e Practitioner, com `ReadOwnAvailability` a limitar o funcionário ao próprio perfil ativo (404 para colegas). PUT exige Admin. O gabinete vem do acesso autorizado e de `X-Establishment-Id`, sem `OrganizationId` ou `ClinicId` no corpo.

| Método | Caminho                                | Contrato                                                                                            |
| ------ | -------------------------------------- | --------------------------------------------------------------------------------------------------- |
| GET    | `/api/practitioners/{id}/availability` | `{ practitionerId, timeZone, enforced, windows, closedDates, version }`; sem configuração, versão 0 |
| PUT    | `/api/practitioners/{id}/availability` | `{ enforced, windows, closedDates, version }`; devolve a versão incrementada                        |

Cada intervalo contém `{ dayOfWeek, startMinute, endMinute }`. Os dias usam 0=domingo até 6=sábado. Os minutos vão de 0 a 1440; início estritamente anterior ao fim. Máximo: 56 intervalos semanais e 400 ausências. `closedDates` contém datas ISO `YYYY-MM-DD`, entre 2000 e 2100. Intervalos do mesmo dia não se podem sobrepor; intervalos contíguos são permitidos.

PUT exige CSRF e a versão obtida por GET, incluindo 0 para a primeira gravação. Versão obsoleta devolve 412; intervalos inválidos devolvem 400; profissional de outro gabinete devolve 404. Esta operação usa uma versão no corpo, enquanto as alterações de marcação continuam a usar ETag/If-Match.

## Máquinas

Uma máquina é um recurso físico de **um gabinete** (`Equipment`). Um serviço pode exigir **uma máquina específica** (`Service.EquipmentId`). O profissional responsável é sempre identificado. Em serviços com a opção «Ocupa só a máquina», o mesmo profissional pode acompanhar sessões simultâneas em máquinas diferentes. Cada equipamento continua a oferecer vagas apenas para os serviços que o selecionam.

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

A página `/maquinas-hoje` mostra estes estados sem recalculá-los. As contagens decrescentes somam ao `nowUtc` o tempo monotónico decorrido. A página atualiza a cada 60 s quando está visível e conserva a última leitura numa falha. «Marcar agora» abre o editor de marcação com o serviço, a hora e o profissional da vaga.

Aprovar um pedido online, com ou sem ficha existente, aplica a limpeza atual da máquina, tal como reagendar.

## Serviços e tipos de catálogo

- Serviços aceitam `description` em texto simples, até 500 caracteres. Na alteração, omitir o campo conserva a descrição e enviar `null` ou texto vazio limpa-a.
- `GET /api/services/page?status=active|inactive|all` filtra pelo estado no servidor. A omissão equivale a `all` e um valor desconhecido devolve 400. Os resultados incluem `active` e `description`.
- `PUT /api/services/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF. Devolve o serviço atualizado, 404 fora do gabinete e 412 para versão obsoleta. Desativar retira o serviço da oferta pública e conserva as marcações existentes. Reativar com uma máquina associada inativa devolve 400.
- `PUT /api/catalog-types/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF para arquivar ou restaurar tipos de serviço ou profissional. Um tipo arquivado pode ficar associado à entidade que já o usa. Escolhê-lo para uma nova associação devolve 400. A lista conserva os tipos arquivados e expõe `active`. A descrição opcional do tipo tem até 300 caracteres.
- `GET /api/catalog-types` lista tipos `Service` e `Practitioner` no gabinete autorizado. `POST /api/catalog-types` e `PUT /api/catalog-types/{id}` exigem Admin. A API rejeita tipos de outro gabinete ou catálogo. Serviços e profissionais aceitam `typeId` opcional. `PUT /api/services/{id}`, `PUT /api/practitioners/{id}` e `PUT /api/catalog-types/{id}` devolvem 409 para versão obsoleta. As marcações conservam o nome e o preço registados.

## Concorrência

Criações adquirem locks transacionais PostgreSQL pela ordem intenção idempotente → profissional → serviço → máquina → colaborador → paciente. Alterações de marcação adquirem profissional → máquina → colaborador → paciente. Alterações de disponibilidade adquirem o mesmo lock de profissional. A ordem fixa evita ciclos e coordena várias instâncias da API sem locks de memória.

Uma alteração de horário habitual e uma marcação manual podem ambas ser gravadas; o lock define a ordem e a avaliação de horas extra usa a configuração então vigente. Uma falha de gravação reverte também a auditoria. As exclusões PostgreSQL de paciente/profissional continuam a ser a garantia final contra sobreposição; não foram substituídas por uma consulta prévia de disponibilidade.

As regras verificam todo o intervalo em instantes UTC, incluindo pausas, meia-noite e a hora repetida na mudança de hora de Lisboa. Horas locais inexistentes/ambíguas continuam a ser tratadas pelo editor existente, e a API de marcações exige offset explícito.

Além dos locks de profissional por gabinete, paciente e colaborador têm coordenação partilhada na organização. A ligação conta↔colaborador e `StaffConcurrency` preservam a agenda pessoal e impedem sobreposições/deslocações impossíveis entre gabinetes. Permitir horas extra não permite ultrapassar estes conflitos reais.
