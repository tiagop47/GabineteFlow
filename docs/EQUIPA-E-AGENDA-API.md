# API de equipa, gabinetes e agenda

Ver o [modelo de funcionários](MODELO-FUNCIONARIOS.md) e o [âmbito da instalação](INSTALACAO-EMPRESA-UNICA.md).

## Sessão e âmbito

`GET /api/auth/me` inclui identidade, empresa/gabinete, `mustChangePassword`, `activeModules`, `organizationRole` (Leader/Member), `staffMemberId`, `practitionerId`, `capabilities`, `staffProfileRequired` e, só para o líder e responsáveis de gabinete com contacto configurado no Admin, `supportContact` (`displayName`, `phone`, `whatsapp`, `email`, `schedule`; ver [instalação](INSTALACAO-EMPRESA-UNICA.md#provisionamento-e-acesso)). As capacidades controlam a UI e o backend revalida a autorização por pedido.

Funcionários com perfil ativo veem e gerem as próprias consultas. Podem criar, reagendar, confirmar, concluir, cancelar e marcar falta nas próprias; não escolher o profissional de um colega. A UI usa o catálogo de serviços e o perfil autorizado para preparar a marcação. A seleção usa `POST /api/appointments/patient-options/search` (`{ query }`, `EmployeeOperation.SearchPatientOptions`, mantendo `GET /api/appointments/patient-options?query=...` apenas por compatibilidade/desaconselhado), mínimo dois caracteres e até 20 pacientes ativos, com projeção mínima, sem ficha clínica/financeira completa.

Admin e Reception concedem acesso clínico ao criar marcações ou aprovar pedidos online. A criação por Practitioner exige autorização posterior através de `POST /api/appointments/{id}/authorize-clinical-access` por Admin ou Reception, com CSRF e `If-Match`. A operação devolve o novo ETag e audita `Appointment.ClinicalAccessAuthorized`. As projeções dependem do papel e da operação. Practitioner pode criar pacientes por `POST /api/patients` (`CreatePatient`). Novos endpoints de funcionário exigem uma operação explícita no `EmployeeAccessFilter`.

## Gabinetes e equipa

Exige líder ativo e subscrição operacional, salvo leituras próprias expressamente autorizadas. Uma conta pode ter papéis diferentes em gabinetes diferentes.

| Operação | Contrato |
| --- | --- |
| `GET /api/organization/establishments` | Lista gabinetes da empresa, incluindo inativos para gestão |
| `POST /api/organization/establishments` | `{name,timeZone?}`; cria gabinete e associação operacional atomicamente |
| `PUT /api/organization/establishments/{id}` | `{name,timeZone,active,previousName,previousTimeZone,previousActive}`; 412 para estado anterior obsoleto; não suspender o gabinete em uso; alterar `timeZone` devolve 409 se o gabinete já tiver horários (`PractitionerAvailability`) ou marcações futuras ativas (`Scheduled`/`Confirmed`), indicando para contactar o suporte |
| `GET /api/team/members?query=&page=1&pageSize=20&active=` | Lista paginada, com filtro de atividade opcional |
| `POST /api/team/members/self` | Garante colaborador do líder sem criar conta ou perfil clínico automático; não reativa silenciosamente |
| `POST /api/team/members` | Nome, username/password ou conta existente autorizada, deslocação, `establishmentId?`, `email?` e `role?` (`Practitioner` por omissão, `Reception` ou `Admin`; `role` explícito exige `establishmentId`; apenas `Practitioner` cria perfil de agenda automaticamente). A password fica fora da resposta |
| `PUT /api/team/members/{id}` | `{name,active,transferBufferMinutes,version}`; preserva histórico e revoga acessos ao desativar |
| `PUT /api/team/members/{id}/assignments/{establishmentId}` | `{role,practitionerId?,version,createNewProfile?}`. Versão 0 para acesso novo. `Practitioner` sem perfil mantém o atual ou cria um se não houver. `createNewProfile: true` exige `Practitioner`, sem `practitionerId`, e substitui o perfil atual apenas se estiver sem marcações, registos clínicos e horários. |
| `DELETE /api/team/members/{id}/assignments/{establishmentId}?version=N` | Revoga o acesso e conserva perfil e consultas |
| `DELETE /api/team/members/{id}` | Desativa colaborador e perfis, revoga acessos e bloqueia permanentemente a conta associada |
| `GET /api/team/establishments/{establishmentId}/agenda-profiles` | Lista perfis de agenda do gabinete para atribuição |

Papéis de gabinete: Admin, Reception, Practitioner. Membro inclui ID, UserId, nome, username, atividade, permissões, versão e associações com gabinete/papel/perfil. Reatribuições com consultas futuras exigem resolução explícita, sem mover histórico silenciosamente. Reposição de password em [RECUPERACAO-CONTA.md](RECUPERACAO-CONTA.md).

A revogação de uma associação exige confirmação da pessoa, gabinete e versão. A liderança conserva o acesso próprio.

## Permissões por funcionário

Por omissão um funcionário (papel `Practitioner`) vê e gere apenas a própria agenda. O líder concede extras **por pessoa**: ficam no registo de colaborador (`StaffMembers.Permissions`) e valem em todos os gabinetes da organização. Receção e Responsável do gabinete não dependem destas permissões.

- `PUT /api/team/members/{id}/permissions`: `{permissions:[...], version}`. Só o líder ativo; substitui a lista inteira (`[]` revoga tudo). Resposta: o membro com `permissions`. 400 permissão desconhecida, 404 fora da organização, 409 para o próprio líder (tem acesso total), 412 versão obsoleta. Auditoria `Team.PermissionsChanged`. Efeito no pedido seguinte do funcionário, sem novo login.
- `Agenda.Team` permite ler a agenda completa em `GET /api/agenda/team` e registar a chegada em consultas de colegas com `POST /api/appointments/{id}/arrival`. A leitura do quadro exige `Agenda.Team` ou `Agenda.TeamBilled` e anuncia `Agenda.ReadBoard`. Sem `Agenda.Team`, a chegada devolve 404 nas consultas dos colegas.
- `Agenda.TeamBilled` — `GET /api/agenda/team` com **todas** as consultas do próprio e, dos colegas, só as faturadas no XD: o paciente tem `CustomerReferences` para a ligação XD do gabinete e o XD tem, nesse dia local do gabinete, um documento FT/FR/FS com `Deleted = 0` para essa chave de cliente (sem distinguir maiúsculas). O XD não liga faturas a marcações; duas consultas do mesmo paciente no mesmo dia contam ambas. Se o XD falhar, estiver por configurar ou faltar a licença `XdSync`, só aparecem as consultas próprias. A sessão anuncia `Agenda.ReadBoard` + `Agenda.ReadBoardBilledOnly`. Com `Agenda.Team` também concedida, vale a agenda completa. Não dá a chegada de clientes de colegas.
- Novas permissões acrescentam-se ao catálogo e a uma `EmployeeOperation` própria no `EmployeeAccessFilter`; nunca alargar `Read` existente.

## Dia de hoje (`GET /api/today`)

Uma leitura para o ecrã inicial **Hoje**. Exige sessão de gabinete e passa por `EmployeeAccess(EmployeeOperation.Read)`; responde com `Cache-Control: no-store`. Não cria, altera nem envia nada.

```text
{ date, timeZone, now,
  agenda: { total, pendingConfirmation, confirmed, completed, remaining, appointments[] },
  attention: [ { kind, count } ] }
```

- `appointments` usa uma projeção mínima própria (`id`, nome do paciente/serviço/profissional, `practitionerId`, início/fim, estado e `attendance` — `Expected`, `Arrived` ou `InService`, como na Agenda), sem preço, notas administrativas ou contactos. Para um funcionário, `AgendaAccessContext` limita a lista à própria agenda. Os limites `date`/`timeZone` vêm do horário do gabinete e `now` é o instante do servidor. Sem contexto de gabinete autorizado, a operação é recusada.
- `remaining` conta as consultas cujo estado ainda não é final (`Completed`, `Cancelled`, `NoShow`) e cujo `endsAt` ainda não passou. `pendingConfirmation` conta as `Scheduled`.
- `attention` só inclui itens com contagem positiva e permitidos ao papel/módulos; a ordem é estável e os códigos são técnicos (a UI escolhe o texto e o destino):
  - `online-requests` — Admin/Reception com o módulo `OnlineBooking`; pedidos online por aceitar.
  - `appointments-to-confirm` — qualquer papel com agenda; consultas de hoje ainda `Scheduled`.
  - `communication-problems` — Admin com o módulo `Communications`; mensagens falhadas nas últimas 24 h, atrasadas e por confirmar.
  - `xd-contacts` — Admin/Reception; contactos de pacientes ligados ao XD por resolver.
  - `cash-not-open` — Admin/Reception; a caixa de hoje ainda não foi aberta (`Opened=false`).
- Um funcionário sem perfil ativo recebe 403 `StaffProfileRequired`, como nos restantes endpoints de funcionário. Recusa de acesso não devolve dados parciais.

Em «O meu gabinete», as ferramentas dependem das capacidades da sessão. A UI permite trocar de gabinete e consulta o horário pessoal e ausências só com perfil ativo.

## Vagas

`GET /api/availability/slots?practitionerId=UUID&serviceId=UUID&from=ISO&to=ISO&stepMinutes=15`.

Máximo 7 dias, passo 5–60 minutos em múltiplos de 5. Duração vem do serviço. Resposta `{items:[{practitionerId,startsAt,endsAt}],timeZone,truncated}` com máximo 200 vagas. A pesquisa respeita horários, ausências, consultas e deslocações entre gabinetes. Não reserva a vaga; a criação continua a exigir Idempotency-Key e pode devolver 409 se alguém ocupar entretanto. Um empregado só pesquisa vagas do próprio profissional.

## Erros e concorrência

401 sem sessão, 403 sem capacidade, 404 fora do âmbito, 409 por conflito e 400 por entrada inválida. Versões obsoletas devolvem 412 nestas operações de equipa. Ver as exceções de [catálogo](SCHEDULING.md#serviços-e-tipos-de-catálogo) e [pacientes](PACIENTES-ORGANIZACAO-API.md). Manter `X-Establishment-Id`, CSRF e ETag/If-Match aplicáveis. Conservar o formulário em erro e evitar repetir mutações automaticamente.
