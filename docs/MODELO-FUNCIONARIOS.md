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
- Renomear a pessoa propaga aos perfis ligados; a API recusa nomes divergentes alterados só no perfil. Não duplicar pessoas para sincronizar nomes.
- Revogar um acesso, desativar a pessoa, bloquear a conta e retirar o perfil são ações distintas. Preservar IDs/histórico e não alargar permissões para esconder falhas de associação.
- Ao trocar gabinete, limpar seleção/listas anteriores e ignorar respostas tardias. Um resultado do gabinete anterior não pode substituir o atual.

## Horários e permissões

Horário habitual é opcional. Conta, acesso e perfil ativos bastam para trabalho manual; são permitidas horas extra, pausas e ausências, com auditoria. Sobreposição, deslocação, atividade e autorização continuam obrigatórias. Vagas e marcação pública usam disponibilidade publicada: [SCHEDULING.md](SCHEDULING.md).

Um funcionário gere as próprias consultas conforme as operações explícitas do backend. Licença ou capacidade anunciada na sessão não concede acesso à agenda de colegas, finanças ou dados clínicos globais. Novos endpoints ficam bloqueados por omissão.

O percurso completo criar → atribuir → renomear → desativar/reativar → revogar → voltar a entrar faz parte da aceitação em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md); não dar a sincronização como provada apenas porque cada entidade existe.
