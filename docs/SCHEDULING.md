# Módulo de horários e marcações

## Conclusão antecipada

`POST /api/appointments/{id}/complete` mantém o contrato existente: sem corpo, com sessão, CSRF e `If-Match`. Requer permissão de gestão da marcação; um funcionário só pode concluir as suas próprias consultas. A marcação tem de estar aceite, em Scheduled/Confirmed e com início anterior à hora atual do servidor.

Se a consulta ainda decorre, a conclusão define `EndsAt` como a hora atual UTC do servidor, muda o estado para Completed e incrementa a versão uma vez. O intervalo restante fica disponível nas pesquisas de vagas e para novas marcações, sujeito aos horários e restantes conflitos. O preço previsto e o pagamento registado mantêm-se. Se o fim previsto já passou, concluir conserva esse fim, sem prolongar a ocupação. A alteração e a auditoria `Appointment.Completed` são gravadas na mesma transação e usam os bloqueios de agenda existentes.

A resposta 200 devolve a marcação atualizada e o novo ETag. Mantêm-se 400 para transições inválidas (incluindo antes/no instante inicial e pedidos online pendentes), 401 sem sessão, 403 sem capacidade, 404 fora do âmbito e 412 para versão obsoleta. Na UI, durante a consulta, a ação «Terminar agora e libertar agenda» explica o efeito antes de confirmar; a agenda atualiza após sucesso.

## Agenda partilhada e vista por funcionário

Na vista diária, conjuntos de três ou mais canceladas com intervalos visuais sobrepostos na mesma coluna são agrupados num botão «N canceladas», ocupando toda a faixa reservada. O botão abre uma lista com cliente, hora e serviço de cada cancelada; selecionar uma conserva as permissões de detalhe/resumo existentes. Uma ou duas canceladas mantêm cartões individuais. A pesquisa destaca o grupo se alguma das suas marcações corresponder. O agrupamento não altera estados, contagens nem disponibilidade.

A vista diária apresenta todos os profissionais ativos do gabinete lado a lado, de 00:00 a 24:00 em passos de 15 minutos, com cabeçalho e horas fixos e scroll horizontal. Profissionais inativos com marcações no intervalo continuam visíveis como histórico. Contas sem perfil de agenda não representam um recurso marcável. Uma marcação cancelada liberta a hora: fica numa faixa à direita da coluna (40% da largura), visível e consultável para rastreabilidade, e não cobre o botão de marcar; a nova marcação, do mesmo ou de outro cliente, aparece ao lado. Sobreposições apenas visuais entre marcações ativas usam faixas próprias dentro da coluna, sem ocultar consultas. O resumo de receção identifica hora, cliente, serviço, funcionário e estado. Pesquisa por nome sem acentos ou telefone normalizado destaca a marcação e desloca a grelha até ao resultado; a tabela mostra os resultados correspondentes.

`GET /api/agenda/team?from=<ISO-offset>&to=<ISO-offset>` devolve `{ resources, appointments }` para o gabinete autorizado na sessão. Permite até 8 dias (inclui semana local com mudança de hora); mais de 5000 marcações pede um intervalo menor, sem truncar silenciosamente. Projeção partilhada inclui nome/telefone do cliente, serviço, profissional, instantes, estado, presença e versão; exclui preços, notas administrativas, NIF, email, ficha clínica e XD. Requer autenticação, contexto autorizado e, para funcionário, perfil ativo no gabinete. Não recebe ClinicId/OrganizationId do corpo/query e não alarga os endpoints de detalhe/pacientes. A capacidade `Agenda.ReadBoard` permite ao funcionário esta leitura partilhada; `Agenda.ReadTeam` conserva a gestão existente de líder/receção. Funcionário mantém mutações exclusivamente próprias; colegas abrem apenas resumo local. Atualização periódica de 60 segundos, suspensa durante diálogos, sem chamadas a fornecedores externos.

Uma falha inicial ou ao mudar de período não é um dia vazio: as estatísticas mostram «—», não zeros, e existe «Tentar novamente». Uma falha de atualização do mesmo período pode conservar dados já lidos, identificados pela hora do último sucesso. Não anunciar resultados de pesquisa como atuais enquanto a leitura inicial carrega ou falha.

Em «Nova marcação», falhar a leitura de serviços/profissionais mostra erro e repetição da leitura dentro do diálogo, sem sugerir que falta configurar o gabinete. O formulário só aparece após leitura válida com opções disponíveis; configuração vazia tem aviso próprio. Cancelar continua disponível durante carga/erro. A repetição conserva paciente e hora iniciais e não repete gravações nem instala novamente a pesquisa/seleção de serviço.

`POST /api/appointments/{id}/attendance` recebe `{ state: "Arrived" | "InService" }`, CSRF e `If-Match`. Presença progride `Expected → Arrived → InService`, apenas em Scheduled/Confirmed, com incremento de versão e auditoria `Appointment.AttendanceChanged` na mesma transação. Reagendar repõe Expected. Estado comercial/ocupação mantém-se: chegada e atendimento não libertam o recurso. Funcionário só altera as próprias consultas; líder/receção podem gerir as do gabinete. Versão obsoleta: 412; transição inválida: 400; consulta de colega pelo funcionário: 404.

**Diagnóstico de concorrência:** as exclusões PostgreSQL já usam `(ClinicId, PractitionerId, intervalo)`, `(StaffOrganizationId, StaffMemberId, intervalo)` e, independentemente, `(OrganizationId, PatientId, intervalo)`. Não existe exclusão global apenas de hora no schema versionado. Dois colaboradores/clientes distintos são permitidos à mesma hora; o mesmo cliente continua impedido de duas consultas simultâneas. Mensagens de conflito passam a identificar cliente ou funcionário, evitando a ambiguidade anterior. Mantêm-se locks distribuídos, idempotência, buffers entre gabinetes e fronteira de organização. Não foi criado um parâmetro para ultrapassar sobreposições reais.

Migration operacional `TeamAgendaAttendance` acrescenta Attendance com default Expected e CHECK. Aplicar antes de executar a nova API; não aplicada automaticamente à base de utilização. A UI usa as primitivas partilhadas de `shared/ui/primitives.ts`, os tokens verdes e Tailwind; não depende de CSS visual específico da Agenda. Impressão e configurações de largura não são alteradas por este lote.

`backend/src/GabineteFlow.Scheduling/GabineteFlow.Scheduling.csproj` é um módulo interno da aplicação. Referencia apenas Domain e não depende de ASP.NET, EF, Identity ou integrações externas. Contém a coordenação das marcações (`AppointmentApplication`), o contrato `IAppointmentRepository` e as regras de disponibilidade (`PractitionerAvailability`).

Application referencia Scheduling e mantém os métodos públicos de `ClinicApplication` como fachada. Os DTOs de marcação foram movidos para Scheduling, conservando o namespace CLR anterior por compatibilidade. Os endpoints, payloads e chaves de idempotência existentes mantêm-se. As entidades operacionais existentes continuam em Domain; persistência, locks e auditoria continuam em Infrastructure, na mesma transação da marcação.

## Utilização

Em «Nova marcação», a pesquisa de pacientes distingue carga, erro e ausência de resultados. «Tentar novamente» repete a mesma pesquisa. Com um paciente selecionado, «Alterar» reabre a pesquisa e coloca o foco no campo. Fechar um rascunho alterado exige confirmar o descarte.

Em **Configuração → Profissionais → Horário**, um administrador autorizado do gabinete pode definir vários intervalos por dia, pausas entre intervalos e ausências de dia inteiro. Os horários usam o fuso horário do gabinete no momento da gravação; esse fuso fica guardado com o horário. Há um preenchimento rápido para dias úteis, 09–13 e 14–18.

O horário é uma referência habitual do profissional, não o horário de funcionamento do gabinete. `enforced=true` limita as sugestões automáticas de vagas aos intervalos configurados e exclui datas de ausência; com `enforced=false` ou sem horário, as sugestões não têm esse filtro. Um horário ativo sem intervalos deixa de sugerir vagas. Para atravessar a meia-noite, definir intervalos em ambos os dias; `endMinute=1440` representa o fim do dia.

Criação e reagendamento manuais podem usar horas extra, pausas ou dias fora da disponibilidade habitual, incluindo datas de ausência, após o operador combinar a exceção com o profissional. Não é necessário desativar o horário para toda a agenda. A operação fica registada com `Appointment.OutsideUsualHours`, ator, marcação e instante na mesma transação da alteração. A auditoria de criação/reagendamento continua a existir; repetição idempotente não duplica registos. Permanecem as restrições de profissional ativo, agenda própria, empresa/gabinete, sobreposição de paciente/profissional e deslocação entre gabinetes.

Alterar o horário habitual preserva todas as marcações existentes, mesmo que fiquem fora dos novos intervalos. Não há cancelamentos ou reagendamentos automáticos. Uma versão obsoleta continua a devolver 412; dados inválidos devolvem 400.

## Contrato HTTP

Ambas as operações exigem a política Admin do gabinete selecionado. O contexto vem do acesso autorizado e de `X-Establishment-Id`; o corpo não aceita OrganizationId ou ClinicId. Não cria um papel de líder de organização nem concede acesso a outros gabinetes.

| Método | Caminho                                | Contrato                                                                                            |
| ------ | -------------------------------------- | --------------------------------------------------------------------------------------------------- |
| GET    | `/api/practitioners/{id}/availability` | `{ practitionerId, timeZone, enforced, windows, closedDates, version }`; sem configuração, versão 0 |
| PUT    | `/api/practitioners/{id}/availability` | `{ enforced, windows, closedDates, version }`; devolve a versão incrementada                        |

Cada intervalo contém `{ dayOfWeek, startMinute, endMinute }`. Os dias usam 0=domingo até 6=sábado. Os minutos vão de 0 a 1440; início estritamente anterior ao fim. Máximo: 56 intervalos semanais e 400 ausências. `closedDates` contém datas ISO `YYYY-MM-DD`, entre 2000 e 2100. Intervalos do mesmo dia não se podem sobrepor; intervalos contíguos são permitidos.

PUT exige CSRF e a versão obtida por GET, incluindo 0 para a primeira gravação. Versão obsoleta devolve 412; intervalos inválidos devolvem 400; profissional de outro gabinete devolve 404. Esta operação usa uma versão no corpo, enquanto as alterações de marcação continuam a usar ETag/If-Match.

## Máquinas

Decisão do utilizador de 15/11/2026: uma máquina é um recurso físico de **um gabinete** (`Equipment`), nunca um funcionário ou conta. Um serviço pode exigir **uma máquina específica** (`Service.EquipmentId`); há sempre um profissional e não existe tempo de preparação/limpeza. Máquinas equivalentes não somam vagas.

- A marcação copia `EquipmentId` do serviço ao ser criada. Mudar a máquina do serviço depois não move marcações existentes; reagendar mantém a máquina da marcação.
- A máquina tem de estar livre durante toda a duração, além do profissional. A restrição `appointment_equipment_overlap` (mesmo filtro das restrições de profissional/paciente: pedidos online pendentes, canceladas e faltas não ocupam) é a garantia final; o lock da máquina ordena criações, reagendamentos, aprovações e alterações da própria máquina.
- Pesquisa de vagas (interna e pública) devolve só horas em que profissional **e** máquina estão livres; o JSON não muda. Serviço com máquina desativada não oferece vagas.
- Desativar uma máquina conserva as marcações existentes e a sua proteção; bloqueia novas marcações, reagendamentos e aprovações com essa máquina (409). Um serviço novo ou alterado só pode escolher uma máquina ativa do gabinete (400); manter uma já desativada é permitido.
- `GET/POST /api/equipment` e `PUT /api/equipment/{id}` (líder). Criação recebe `name` e, opcionalmente, `published` e `publicDescription`. Alteração recebe `name`, `active` e `version`, mais os campos públicos opcionais. Omiti-los conserva os valores atuais. Nome repetido devolve 409 e versão obsoleta devolve 412. A publicação segue o [contrato da página pública](MARCACAO-ONLINE.md#perfil-público-e-publicação).
- Na criação de um serviço, `equipmentId` é opcional. Numa alteração, omitir `equipmentId` conserva a máquina atual e enviar `null` retira a associação.
- Migration operacional `Equipment`: cria a tabela, colunas anuláveis e a restrição; não altera dados existentes.

## Serviços e tipos de catálogo

- Serviços aceitam `description` em texto simples, até 500 caracteres. Na alteração, omitir o campo conserva a descrição e enviar `null` ou texto vazio limpa-a.
- `GET /api/services/page?status=active|inactive|all` filtra pelo estado no servidor. A omissão equivale a `all` e um valor desconhecido devolve 400. Os resultados incluem `active` e `description`.
- `PUT /api/services/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF. Devolve o serviço atualizado, 404 fora do gabinete e 412 para versão obsoleta. Desativar retira o serviço da oferta pública e conserva as marcações existentes. Reativar com uma máquina associada inativa devolve 400.
- `PUT /api/catalog-types/{id}/active` recebe `{ active, version }` com autorização Admin e CSRF para arquivar ou restaurar tipos de serviço ou profissional. Um tipo arquivado pode ficar associado à entidade que já o usa. Escolhê-lo para uma nova associação devolve 400. A lista conserva os tipos arquivados e expõe `active`. A descrição opcional do tipo tem até 300 caracteres.

## Concorrência

Criações adquirem locks transacionais PostgreSQL na ordem: intenção idempotente → profissional → máquina → colaborador → paciente. Alterações de marcação adquirem profissional → máquina → colaborador → paciente. Alterações de disponibilidade adquirem o mesmo lock de profissional. A ordem fixa evita ciclos e coordena várias instâncias da API sem locks de memória.

Uma alteração de horário habitual e uma marcação manual podem ambas ser gravadas; o lock define a ordem e a avaliação de horas extra usa a configuração então vigente. Uma falha de gravação reverte também a auditoria. As exclusões PostgreSQL de paciente/profissional continuam a ser a garantia final contra sobreposição; não foram substituídas por uma consulta prévia de disponibilidade.

As regras verificam todo o intervalo em instantes UTC, incluindo pausas, meia-noite e a hora repetida na mudança de hora de Lisboa. Horas locais inexistentes/ambíguas continuam a ser tratadas pelo editor existente, e a API de marcações exige offset explícito.

Além dos locks de profissional por gabinete, paciente e colaborador têm coordenação partilhada na organização. A ligação conta↔colaborador e `StaffConcurrency` preservam a agenda pessoal e impedem sobreposições/deslocações impossíveis entre gabinetes. Permitir horas extra não permite ultrapassar estes conflitos reais.

## Migração e verificação

Aplicar a migration operacional `PractitionerAvailability` antes de publicar esta versão. Não altera as marcações existentes nem cria horários automaticamente. Não foi aplicada à base de produção.

Os testes PostgreSQL usam bases descartáveis e verificam criação, reagendamento, versões, papéis, isolamento por gabinete e concorrência entre gravação de horário e criação de marcação. Os testes do módulo verificam limites, pausas, datas de ausência e mudança de hora. Os testes Angular verificam gravação, preservação do formulário perante conflitos e respostas antigas após troca de profissional.

Resultados e aceitação atual em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md); suites em [TESTES.md](TESTES.md).
