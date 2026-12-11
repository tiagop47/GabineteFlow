# Modelo de funcionários, equipa e agenda

Ler antes de alterar equipa, permissões, horários ou perfis de agenda. Contratos HTTP em [EQUIPA-E-AGENDA-API.md](EQUIPA-E-AGENDA-API.md).

| Entidade                | Responsabilidade                                                              |
| ----------------------- | ----------------------------------------------------------------------------- |
| `AspNetUsers`           | Conta de acesso: ID, username, password e contacto; não é o nome profissional |
| `StaffMember`           | Pessoa na empresa: nome, atividade, permissões e deslocação                   |
| `EstablishmentAccess`   | Acesso e papel no gabinete                                                    |
| `Practitioner`          | Recurso de agenda de um gabinete                                              |
| `PractitionerStaffLink` | Associação entre pessoa e recurso de agenda                                   |

Associar sempre por ID, nunca por nomes ou username. Um colaborador pode ter perfis distintos em vários gabinetes. `SessionView.Name` é usado como username no desbloqueio: antes de mudar o significado, introduzir um campo explícito e adaptar todos os consumidores.

## Contagens e atividade

- Líder e receção não ganham perfil clínico automaticamente. O líder pode ativar a própria agenda; receção sem perfil não aparece como profissional marcável.
- Equipa conta pessoas; agenda conta perfis. As contagens podem ser diferentes e corretas.
- Perfil antigo sem ligação a pessoa ativa não é elegível para marcações novas, mas consultas e perfil históricos não são apagados.
- Guardar a pessoa sincroniza o nome de todos os perfis ligados na empresa, em todos os gabinetes, na mesma transação e com auditoria. Também corrige divergências antigas quando o nome da pessoa fica igual. A API recusa nomes divergentes alterados só no perfil. Não duplicar pessoas para sincronizar nomes. Em modo organização, `POST /api/practitioners` devolve 400. O perfil é atribuído pelo percurso de equipa.
- O seletor de perfil permite manter o atual, usar um perfil sem funcionário ou criar um novo com o nome da pessoa. A troca exige que o perfil atual nunca tenha sido usado em marcações, registos clínicos ou horários.
- Revogar um acesso, desativar a pessoa, bloquear a conta e retirar o perfil são ações distintas. Preservar IDs/histórico e não alargar permissões para esconder falhas de associação.
- Desativar um colaborador permite reativá-lo depois e voltar a atribuir acessos. Removê-lo conserva o histórico, desativa os perfis de agenda e bloqueia a conta. A remoção fica registada em `StaffMember.RemovedAtUtc` e impede editar, alterar permissões, alterar atribuições ou reativar o colaborador (409), mesmo após a purga da auditoria. Para remoções anteriores à migração, a coluna é preenchida a partir dos eventos `Team.MemberDeleted` ainda conservados na empresa.
- Ao trocar gabinete, limpar seleção/listas anteriores e ignorar respostas tardias. Um resultado do gabinete anterior não pode substituir o atual.

## Horários e permissões

Ver [horários](SCHEDULING.md), [permissões](EQUIPA-E-AGENDA-API.md#permissões-por-funcionário) e [aceitação do percurso de equipa](ESTADO-PRODUTO.md).
