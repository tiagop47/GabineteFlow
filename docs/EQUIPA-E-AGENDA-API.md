# Contratos de equipa e agenda — Codex → AGY

## Extensão de gestão — 2026-10-18

Funcionários são uma funcionalidade base da empresa, independente de tipos/especialidades e de módulos opcionais. `POST /api/team/members/self` garante de forma idempotente o registo do líder autenticado como colaborador da organização selecionada; não cria outra conta, outro lugar faturável, nem atribui atividade clínica automaticamente. Exige liderança ativa e subscrição operacional, com lock da organização; não reativa silenciosamente colaboradores inativos. A UI inicializa este registo antes de listar a equipa. Categorias `Practitioner` do catálogo representam apenas especialidades opcionais.

`POST /api/team/members` aceita `establishmentId?`: quando indicado, cria conta, colaborador, perfil de agenda e acesso `Practitioner` (Funcionário) numa única transação. Apenas gabinete ativo da organização da sessão; password nunca devolvida. Sem este campo conserva o contrato anterior.

`GET /api/organization/establishments` lista todos os gabinetes da empresa, incluindo suspensos. `PUT /api/organization/establishments/{id}` recebe `{name,timeZone,active,previousName,previousTimeZone,previousActive}`. Exige líder ativo, bloqueio da organização e comparação do estado anterior (412 se desatualizado); atualiza também os dados operacionais na mesma transação. Suspender não apaga dados nem consultas. Não permite suspender o gabinete em uso: selecionar primeiro outro gabinete ativo, mantendo um ponto de acesso para reativação. Recursos de outra empresa devolvem 404. A escolha de login continua a listar apenas gabinetes ativos.

Estado: **endpoints e DTOs implementados; testes de integração em curso**. Os contratos abaixo estão publicados para integração do AGY. Ainda não são uma declaração de verificação completa. O backend é de Codex; frontend de AGY.

## Sessão e autorização

`GET /api/auth/me` conserva os campos existentes e acrescenta `organizationId`, `organizationRole` (`Leader` ou `Member`), `staffMemberId`, `practitionerId`, `capabilities` (array de strings) e `staffProfileRequired`.

Capacidades previstas: `Agenda.ReadOwn`, `Agenda.ReadTeam`, `Appointments.Manage`, `Availability.ReadOwn`, `Availability.Manage`, `Team.Manage`, `Patients.Manage`, `Finance.Read`, `Clinical.Manage` e `Slots.Search`. A UI usa estas capacidades para navegação e ações. A autorização é sempre repetida no backend. Empregados sem ligação válida não veem a agenda de outros profissionais.

Os GET existentes de marcações são automaticamente limitados ao profissional do empregado, antes da paginação/limites. Empregados são inicialmente de consulta: não podem criar/reagendar/cancelar marcações, consultar caixa/relatórios/integrações ou o catálogo global de pacientes. As ações adicionais exigem outro papel explícito. `GET /api/practitioners/{id}/availability` permite consultar o próprio horário; PUT continua reservado ao responsável autorizado.

## Empresa e gabinetes internos

### Área de funcionário — implementada e verificada localmente (2026-10-18)

A UI usa capacidades da sessão para menus e rotas; uma lista explícita de capacidades prevalece sobre o papel. Funcionário consulta a agenda própria, o gabinete selecionado e a área pessoal de avisos. Não acede a pacientes globais, finanças, relatórios, equipa, configurações ou campanhas. Acesso por URL direto é recusado. Sem perfil ativo, a agenda explica que é necessária associação pelo líder e não consulta agendas.

Os GET de agenda pessoal omitem `expectedPrice` e `administrativeNotes`, e o detalhe devolve XD indisponível sem dados de cliente ou verificação. `/api/services` fica indisponível para o funcionário; consulta dos próprios horários e vagas mantém as restrições anteriores. Admin recebe a capacidade adicional `Communications.Manage`. O perfil inicial de funcionário continua de consulta, sem ações de marcação/pagamento.

`/minhas-comunicacoes` é apenas uma área pessoal com indicação de indisponibilidade: ainda não existe inbox interna nem mensagens persistidas. Não reutiliza a página de campanhas/demonstração nem apresenta registos de outros pacientes. SMS/email mantêm o bloqueio global. Comunicações com pacientes exigem definição e autorização adicionais; não são concedidas por esta alteração.

A organização representa uma única empresa/cliente no painel Admin, com subscrição e limite de utilizadores comuns. Os estabelecimentos (gabinetes/espaços de trabalho) são unidades internas dessa empresa. O líder gere os gabinetes e associa colaboradores a um ou vários deles; um responsável de gabinete não recebe automaticamente liderança da empresa.

Contrato **implementado e verificado em HTTP/PostgreSQL local**: `POST /api/organization/establishments`, com `{name,timeZone?}` (Europe/Lisbon por omissão), exige líder ativo e subscrição operacional. A empresa vem da sessão selecionada, nunca do corpo. Cria o estabelecimento e o gabinete operacional na mesma transação, sem criar outra empresa, subscrição ou conta. Resposta 201: `{id,organizationId,name,timeZone,active,createdAt}`. O líder encontra o gabinete em `GET /api/auth/establishments` e pode associar funcionários pelos endpoints de equipa existentes. Não copiar funcionários nem integrações automaticamente. Erros: 400 para dados inválidos, 403 sem liderança/subscrição operacional. Formulário Angular integrado e verificado por AGY em 2026-10-18.

## Gestão de equipa

Exige modo multi-organização e líder da organização selecionada. Não aceitar OrganizationId no corpo. A primeira liderança é atribuída pela API administrativa da plataforma, nunca pelo próprio empregado.

- `GET /api/team/members?query=&page=1&pageSize=20`: resultado paginado `{items,page,pageSize,totalCount,totalPages}`.
- `POST /api/team/members`: `{name,username,password,existingUserId?,transferBufferMinutes}`. Criar conta com username/password, ou associar uma conta já explicitamente autorizada nesta organização usando existingUserId. Não há envio de convites fictício. A password só entra no pedido HTTPS e nunca é devolvida.
- `PUT /api/team/members/{id}`: `{name,active,transferBufferMinutes,version}`. Desativar revoga acessos nesta organização, conservando outras organizações e histórico.
- `PUT /api/team/members/{id}/assignments/{establishmentId}`: `{role,practitionerId?,version}`. Papéis: `Admin` (responsável de gabinete), `Reception`, `Practitioner`. Versão 0 para acesso novo. Para Practitioner, practitionerId nulo cria um profissional com o nome do colaborador. Uma conta pode ter papéis diferentes em gabinetes diferentes.
- `DELETE /api/team/members/{id}/assignments/{establishmentId}?version=N`: revoga o acesso indicado, sem apagar o profissional nem marcações.

Membro: `{id,userId,name,username,active,transferBufferMinutes,version,assignments:[{establishmentId,establishmentName,role,active,practitionerId,version}]}`. Um colaborador pode ter um profissional por gabinete. Reatribuições com consultas futuras devem ser resolvidas explicitamente, sem alterar silenciosamente o histórico.

## Permissões por funcionário — 2026-10-29

Por omissão um funcionário (papel `Practitioner`) vê e gere apenas a própria agenda. O líder concede extras **por pessoa**: ficam no registo de colaborador (`StaffMembers.Permissions`) e valem em todos os gabinetes da organização. Receção e Responsável do gabinete não dependem destas permissões.

- `PUT /api/team/members/{id}/permissions`: `{permissions:[...], version}`. Só o líder ativo; substitui a lista inteira (`[]` revoga tudo). Resposta: o membro com `permissions`. 400 permissão desconhecida, 404 fora da organização, 409 para o próprio líder (tem acesso total), 412 versão obsoleta. Auditoria `Team.PermissionsChanged`. Efeito no pedido seguinte do funcionário, sem novo login.
- Catálogo (`StaffPermissions` no domínio): `Agenda.Team` — ler `GET /api/agenda/team` (agenda de toda a equipa) e registar a chegada de clientes de colegas. Sem ela, `/api/agenda/team` devolve 403, a sessão não anuncia `Agenda.ReadBoard` e a chegada só é aceite nas próprias consultas (404 nas dos colegas). Os restantes endpoints do funcionário continuam limitados à própria agenda.
- `Agenda.TeamBilled` — `GET /api/agenda/team` com **todas** as consultas do próprio e, dos colegas, só as faturadas no XD: o paciente tem `CustomerReferences` para a ligação XD do gabinete e o XD tem, nesse dia local do gabinete, um documento FT/FR/FS com `Deleted = 0` para essa chave de cliente (sem distinguir maiúsculas). O XD não liga faturas a marcações; duas consultas do mesmo paciente no mesmo dia contam ambas. Se o XD falhar ou não estiver configurado, só aparecem as próprias (falha fechada, registada em log). A sessão anuncia `Agenda.ReadBoard` + `Agenda.ReadBoardBilledOnly`. Com `Agenda.Team` também concedida, vale a agenda completa. Não dá a chegada de clientes de colegas.
- Novas permissões acrescentam-se ao catálogo e a uma `EmployeeOperation` própria no `EmployeeAccessFilter`; nunca alargar `Read` existente.

## Vagas

`GET /api/availability/slots?practitionerId=UUID&serviceId=UUID&from=ISO&to=ISO&stepMinutes=15`.

Máximo 7 dias, passo 5–60 minutos em múltiplos de 5. Duração vem do serviço. Resposta `{items:[{practitionerId,startsAt,endsAt}],timeZone,truncated}` com máximo 200 vagas. A pesquisa respeita horários, ausências, consultas e deslocações entre gabinetes. Não reserva a vaga; a criação continua a exigir Idempotency-Key e pode devolver 409 se alguém ocupar entretanto. Um empregado só pesquisa vagas do próprio profissional.

## Erros e concorrência

401 sem sessão; 403 sem capacidade; 404 para recursos fora do âmbito; 409 para conflitos de horários/limites/identidade; 412 para versões obsoletas; 400 para entradas inválidas. Preservar formulário em erros. Não repetir mutações automaticamente. Manter `X-Establishment-Id`, CSRF e os contratos atuais de ETag/If-Match.
