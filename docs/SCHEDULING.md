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

`POST /api/appointments/{id}/attendance` recebe `{ state: "Arrived" | "InService" }`, CSRF e `If-Match`. Presença progride `Expected → Arrived → InService`, apenas em Scheduled/Confirmed, com incremento de versão e auditoria `Appointment.AttendanceChanged` na mesma transação. Reagendar repõe `Expected`. Estado comercial/ocupação mantém-se: chegada e atendimento não libertam o recurso. Funcionário só altera as próprias consultas; líder/receção podem gerir as do gabinete. Versão obsoleta: 412; transição inválida: 400; consulta de colega pelo funcionário: 404.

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

Uma máquina é um recurso físico de **um gabinete** (`Equipment`), nunca um funcionário ou conta. Um serviço pode exigir **uma máquina específica** (`Service.EquipmentId`); há sempre um profissional e não existe tempo de preparação/limpeza. Máquinas equivalentes não somam vagas.

- A marcação copia `EquipmentId` do serviço ao ser criada. Mudar a máquina do serviço depois não move marcações existentes; reagendar mantém a máquina da marcação.
- A máquina tem de estar livre durante toda a duração, além do profissional. A restrição `appointment_equipment_overlap` (mesmo filtro das restrições de profissional/paciente: pedidos online pendentes, canceladas e faltas não ocupam) é a garantia final; o lock da máquina ordena criações, reagendamentos, aprovações e alterações da própria máquina.
- Pesquisa de vagas (interna e pública) devolve só horas em que profissional **e** máquina estão livres; o JSON não muda. Serviço com máquina desativada não oferece vagas.
- Desativar uma máquina conserva as marcações existentes e a sua proteção; bloqueia novas marcações, reagendamentos e aprovações com essa máquina (409). Um serviço novo ou alterado só pode escolher uma máquina ativa do gabinete (400); manter uma já desativada é permitido.
- `GET/POST /api/equipment` e `PUT /api/equipment/{id}` (política `Admin` do gabinete). Criação recebe `name` e, opcionalmente, `published` e `publicDescription`. Alteração recebe `name`, `active` e `version`, mais os campos públicos opcionais. Omiti-los conserva os valores atuais. Nome repetido devolve 409 e versão obsoleta devolve 412. A publicação segue o [contrato da página pública](MARCACAO-ONLINE.md#perfil-público-e-publicação).
- Na criação de um serviço, `equipmentId` é opcional. Numa alteração, omitir `equipmentId` conserva a máquina atual e enviar `null` retira a associação.
- Migration operacional `Equipment`: cria a tabela, colunas anuláveis e a restrição; não altera dados existentes.

## Serviços e tipos de catálogo

- Serviços aceitam `description` em texto simples, até 500 caracteres. Na alteração, omitir o campo conserva a descrição e enviar `null` ou texto vazio limpa-a.
- `GET /api/services/page?status=active|inactive|all` filtra pelo estado no servidor. A omissão equivale a `all` e um valor desconhecido devolve 400. Os resultados incluem `active` e `description`.
- `PUT /api/services/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF. Devolve o serviço atualizado, 404 fora do gabinete e 412 para versão obsoleta. Desativar retira o serviço da oferta pública e conserva as marcações existentes. Reativar com uma máquina associada inativa devolve 400.
- `PUT /api/catalog-types/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF para arquivar ou restaurar tipos de serviço ou profissional. Um tipo arquivado pode ficar associado à entidade que já o usa. Escolhê-lo para uma nova associação devolve 400. A lista conserva os tipos arquivados e expõe `active`. A descrição opcional do tipo tem até 300 caracteres.
- `GET /api/catalog-types` lista tipos `Service` e `Practitioner` no gabinete autorizado. `POST /api/catalog-types` e `PUT /api/catalog-types/{id}` exigem Admin. A API rejeita tipos de outro gabinete ou catálogo. Serviços e profissionais aceitam `typeId` opcional. `PUT /api/services/{id}`, `PUT /api/practitioners/{id}` e `PUT /api/catalog-types/{id}` devolvem 409 para versão obsoleta. As marcações conservam o nome e o preço registados.

## Concorrência

Criações adquirem locks transacionais PostgreSQL na ordem: intenção idempotente → profissional → máquina → colaborador → paciente. Alterações de marcação adquirem profissional → máquina → colaborador → paciente. Alterações de disponibilidade adquirem o mesmo lock de profissional. A ordem fixa evita ciclos e coordena várias instâncias da API sem locks de memória.

Uma alteração de horário habitual e uma marcação manual podem ambas ser gravadas; o lock define a ordem e a avaliação de horas extra usa a configuração então vigente. Uma falha de gravação reverte também a auditoria. As exclusões PostgreSQL de paciente/profissional continuam a ser a garantia final contra sobreposição; não foram substituídas por uma consulta prévia de disponibilidade.

As regras verificam todo o intervalo em instantes UTC, incluindo pausas, meia-noite e a hora repetida na mudança de hora de Lisboa. Horas locais inexistentes/ambíguas continuam a ser tratadas pelo editor existente, e a API de marcações exige offset explícito.

Além dos locks de profissional por gabinete, paciente e colaborador têm coordenação partilhada na organização. A ligação conta↔colaborador e `StaffConcurrency` preservam a agenda pessoal e impedem sobreposições/deslocações impossíveis entre gabinetes. Permitir horas extra não permite ultrapassar estes conflitos reais.
