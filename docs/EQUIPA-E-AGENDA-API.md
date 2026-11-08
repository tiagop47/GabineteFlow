# API de equipa, gabinetes e agenda

Modelo das cinco entidades em [MODELO-FUNCIONARIOS.md](MODELO-FUNCIONARIOS.md). Há uma empresa por instalação. A empresa vem do gabinete autorizado; nunca aceitar OrganizationId escolhido no corpo. Não há limite de utilizadores nem bloqueio por prazo da subscrição.

## Sessão e âmbito

`GET /api/auth/me` devolve identidade, empresa/gabinete, `organizationRole` (Leader/Member), `staffMemberId`, `practitionerId`, `capabilities` e `staffProfileRequired`. Capacidades controlam apresentação; o backend revalida autorização por pedido.

Funcionários com perfil ativo veem e gerem as próprias consultas. Podem criar, reagendar, confirmar, concluir, cancelar e marcar falta nas próprias; não escolher o profissional de um colega. A UI usa o catálogo de serviços e o perfil autorizado para preparar a marcação. A seleção usa `GET /api/appointments/patient-options?query=...`, mínimo dois caracteres e até 20 pacientes ativos, com projeção mínima, sem ficha clínica/financeira completa.

Dados pessoais/financeiros do detalhe e acesso clínico são projetados conforme o papel e a operação. A criação de uma marcação não concede por si só acesso clínico; o responsável autoriza explicitamente esse acesso. Consultas próprias e permissões adicionais não concedem gestão global de pacientes, finanças ou equipa. Novos endpoints exigem uma operação explícita no `EmployeeAccessFilter`.

## Gabinetes e equipa

Exige líder ativo e subscrição operacional, salvo leituras próprias expressamente autorizadas. Uma conta pode ter papéis diferentes em gabinetes diferentes.

| Operação                                                                | Contrato                                                                                                                                  |
| ----------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------- |
| `GET /api/organization/establishments`                                  | Lista gabinetes da empresa, incluindo inativos para gestão                                                                                |
| `POST /api/organization/establishments`                                 | `{name,timeZone?}`; cria gabinete e associação operacional atomicamente                                                                   |
| `PUT /api/organization/establishments/{id}`                             | `{name,timeZone,active,previousName,previousTimeZone,previousActive}`; 412 para estado anterior obsoleto; não suspender o gabinete em uso |
| `GET /api/team/members?query=&page=1&pageSize=20`                       | Lista paginada da equipa                                                                                                                  |
| `POST /api/team/members/self`                                           | Garante colaborador do líder sem criar conta ou perfil clínico automático; não reativa silenciosamente                                    |
| `POST /api/team/members`                                                | Nome, username/password ou conta existente autorizada, deslocação e `establishmentId?`; password não é devolvida                          |
| `PUT /api/team/members/{id}`                                            | `{name,active,transferBufferMinutes,version}`; preserva histórico e revoga acessos ao desativar                                           |
| `PUT /api/team/members/{id}/assignments/{establishmentId}`              | `{role,practitionerId?,version}`; versão 0 para acesso novo; Practitioner sem perfil cria-o com o nome do colaborador                     |
| `DELETE /api/team/members/{id}/assignments/{establishmentId}?version=N` | Revoga o acesso sem apagar perfil/consultas                                                                                               |

Papéis de gabinete: Admin, Reception, Practitioner. Membro inclui ID, UserId, nome, username, atividade, permissões, versão e associações com gabinete/papel/perfil. Reatribuições com consultas futuras exigem resolução explícita, sem mover histórico silenciosamente. Reposição de password em [RECUPERACAO-CONTA.md](RECUPERACAO-CONTA.md).

Na equipa, «Revogar acesso» pede confirmação com a pessoa e o gabinete antes de enviar o DELETE. «Manter acesso» cancela sem escrever. A confirmação conserva os identificadores e a versão da associação escolhida; durante o pedido bloqueia cliques repetidos e apresenta falhas no próprio diálogo, sem repetição automática. Revogar uma associação não remove a pessoa da equipa nem apaga o perfil ou o histórico; a liderança mantém o seu acesso próprio.

## Permissões por funcionário

Por omissão um funcionário (papel `Practitioner`) vê e gere apenas a própria agenda. O líder concede extras **por pessoa**: ficam no registo de colaborador (`StaffMembers.Permissions`) e valem em todos os gabinetes da organização. Receção e Responsável do gabinete não dependem destas permissões.

- `PUT /api/team/members/{id}/permissions`: `{permissions:[...], version}`. Só o líder ativo; substitui a lista inteira (`[]` revoga tudo). Resposta: o membro com `permissions`. 400 permissão desconhecida, 404 fora da organização, 409 para o próprio líder (tem acesso total), 412 versão obsoleta. Auditoria `Team.PermissionsChanged`. Efeito no pedido seguinte do funcionário, sem novo login.
- Catálogo (`StaffPermissions` no domínio): `Agenda.Team` — ler `GET /api/agenda/team` (agenda de toda a equipa) e registar a chegada de clientes de colegas. Sem ela, `/api/agenda/team` devolve 403, a sessão não anuncia `Agenda.ReadBoard` e a chegada só é aceite nas próprias consultas (404 nas dos colegas). Os restantes endpoints do funcionário continuam limitados à própria agenda.
- `Agenda.TeamBilled` — `GET /api/agenda/team` com **todas** as consultas do próprio e, dos colegas, só as faturadas no XD: o paciente tem `CustomerReferences` para a ligação XD do gabinete e o XD tem, nesse dia local do gabinete, um documento FT/FR/FS com `Deleted = 0` para essa chave de cliente (sem distinguir maiúsculas). O XD não liga faturas a marcações; duas consultas do mesmo paciente no mesmo dia contam ambas. Se o XD falhar ou não estiver configurado, só aparecem as próprias (falha fechada, registada em log). A sessão anuncia `Agenda.ReadBoard` + `Agenda.ReadBoardBilledOnly`. Com `Agenda.Team` também concedida, vale a agenda completa. Não dá a chegada de clientes de colegas.
- Novas permissões acrescentam-se ao catálogo e a uma `EmployeeOperation` própria no `EmployeeAccessFilter`; nunca alargar `Read` existente.

## Dia de hoje (`GET /api/today`)

Uma leitura para o ecrã inicial **Hoje**. Exige sessão de gabinete e passa por `EmployeeAccess(EmployeeOperation.Read)`; responde com `Cache-Control: no-store`. Não cria, altera nem envia nada.

```text
{ date, timeZone, now,
  agenda: { total, pendingConfirmation, confirmed, completed, remaining, appointments[] },
  attention: [ { kind, count } ] }
```

- `appointments` usa uma projeção mínima própria (`id`, nome do paciente/serviço/profissional, `practitionerId`, início/fim e estado), sem preço, notas administrativas ou contactos. Para um funcionário, `AgendaAccessContext` limita a lista à própria agenda. Os limites `date`/`timeZone` vêm do horário do gabinete e `now` é o instante do servidor. Sem contexto de gabinete autorizado, a operação é recusada.
- `remaining` conta as consultas cujo estado ainda não é final (`Completed`, `Cancelled`, `NoShow`) e cujo `endsAt` ainda não passou. `pendingConfirmation` conta as `Scheduled`.
- `attention` só inclui itens com contagem positiva e permitidos ao papel/módulos; a ordem é estável e os códigos são técnicos (a UI escolhe o texto e o destino):
  - `online-requests` — Admin/Reception com o módulo `OnlineBooking`; pedidos online por aceitar.
  - `appointments-to-confirm` — qualquer papel com agenda; consultas de hoje ainda `Scheduled`.
  - `communication-problems` — Admin com o módulo `Communications`; mensagens falhadas nas últimas 24 h, atrasadas e por confirmar.
  - `xd-contacts` — Admin/Reception; contactos de pacientes ligados ao XD por resolver.
  - `cash-not-open` — Admin/Reception; a caixa de hoje ainda não foi aberta (`Opened=false`).
- Um funcionário sem perfil ativo recebe 403 `StaffProfileRequired`, como nos restantes endpoints de funcionário. Recusa de acesso não devolve dados parciais.

## Vagas

`GET /api/availability/slots?practitionerId=UUID&serviceId=UUID&from=ISO&to=ISO&stepMinutes=15`.

Máximo 7 dias, passo 5–60 minutos em múltiplos de 5. Duração vem do serviço. Resposta `{items:[{practitionerId,startsAt,endsAt}],timeZone,truncated}` com máximo 200 vagas. A pesquisa respeita horários, ausências, consultas e deslocações entre gabinetes. Não reserva a vaga; a criação continua a exigir Idempotency-Key e pode devolver 409 se alguém ocupar entretanto. Um empregado só pesquisa vagas do próprio profissional.

## Erros e concorrência

401 sem sessão; 403 sem capacidade; 404 para recursos fora do âmbito; 409 para conflitos de horários/limites/identidade; 412 para versões obsoletas; 400 para entradas inválidas. Preservar formulário em erros. Não repetir mutações automaticamente. Manter `X-Establishment-Id`, CSRF e os contratos atuais de ETag/If-Match.
