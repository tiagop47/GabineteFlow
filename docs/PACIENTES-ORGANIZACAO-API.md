# Pacientes por organização

Estado: backend implementado e verificado em PostgreSQL descartável. Integração frontend de AGY; sem aplicação à base de utilização/VPS.

- `Patient` pertence a `OrganizationId`; os DTOs de paciente devolvem `organizationId` em vez de `clinicId`. A organização é resolvida no servidor a partir do gabinete autorizado, nunca de um campo do pedido.
- As rotas existentes `/api/patients`, `/api/patients/page`, `/api/patients/{id}` e PUT/POST mantêm os pedidos, passando a consultar/criar/editar a ficha partilhada pela empresa. Versão e conflito 409 continuam a aplicar-se. Funcionários continuam sem acesso ao catálogo global.
- NIF opcional, normalizado sem espaços/separadores e em maiúsculas, único por organização quando preenchido. Não fundir fichas automaticamente. Duas empresas podem ter pacientes com o mesmo NIF.
- Consultas, caixa, registos clínicos e referências XD mantêm o gabinete de origem. FKs compostas impedem que referenciem um paciente de outra organização. Uma ficha pode ter referências XD distintas por gabinete/ligação; não copiar nem substituir vínculos automaticamente.
- A agenda `/api/appointments` mantém o âmbito do gabinete e do funcionário. O mesmo paciente não pode ter consultas ativas sobrepostas entre gabinetes da organização.
- Novo `GET /api/patients/{id}/appointments?page=1&pageSize=20`: histórico paginado, ordenado por data descendente, com `{items:[{clinicId,clinicName,appointment}],page,pageSize,totalCount,totalPages}`. Só inclui gabinetes autorizados ao utilizador na empresa da sessão. O líder vê as unidades da sua empresa. Não alargar as permissões do funcionário.
- A timeline clínica exige Admin e só agrega registos dos gabinetes onde o utilizador tem esse papel (ou liderança da empresa). Receção e funcionários não recebem notas clínicas. Alterações a registos existentes continuam a exigir o gabinete de origem.
- Migração: backfill por ClinicOrganizations; abortar sem correspondência, perante NIFs normalizados duplicados ou consultas ativas sobrepostas que violem a nova regra. Sem atribuição por suposição, fusões ou apagamentos. Validar primeiro em PostgreSQL descartável.

## Ativação e integração

Aplicar a migration operacional `20261018121900_OrganizationPatients` só depois de validar as correspondências ClinicOrganizations e os NIFs duplicados numa cópia dos dados. O provisionamento de novos gabinetes passa a gravar Clinic e ClinicOrganizations atomicamente. A API compara a organização operacional com a organização autorizada da sessão, evitando que uma correspondência inconsistente exponha pacientes de outra empresa.

O downgrade automático é recusado: uma ficha partilhada não pode voltar a um gabinete por suposição. A recuperação exige backup revisto, não eliminação de fichas. Referências XD existentes mantêm-se no gabinete original; importações que colidam com um NIF existente devolvem conflito, exigindo selecionar a ficha e associar explicitamente o vínculo.

AGY: manter os corpos atuais de criação/edição; consumir organizationId como propriedade da ficha. A pesquisa de agendamento fica partilhada sem novo OrganizationId no pedido. Para histórico consolidado usar a rota dedicada acima e apresentar clinicName; não usar a agenda operacional para obter dados de todos os gabinetes. Mostrar o prontuário apenas a Admin/Clinical.Manage. Não alargar o perfil inicial do funcionário.
