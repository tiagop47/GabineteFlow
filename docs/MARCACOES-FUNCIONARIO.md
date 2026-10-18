# Marcações do funcionário

Funcionários com perfil ativo no gabinete recebem `Agenda.ReadOwn` e `Appointments.Manage`. Esta última capacidade permite apresentar as ações na UI; a autorização efetiva é validada no servidor, por gabinete e pelo profissional associado à conta. Não implica leitura da agenda da equipa nem acesso à gestão de pacientes, finanças, equipa ou configurações.

O funcionário pode criar, reagendar, confirmar, concluir, cancelar ou marcar falta nas suas próprias consultas. Ações permitidas são enumeradas explicitamente no EmployeeAccessFilter; novos endpoints continuam bloqueados por omissão. A criação rejeita PractitionerId de colegas e o repositório limita também as alterações por esse identificador. Gabinetes não autorizados, pacientes de outra organização e serviços de outro gabinete mantêm as restrições existentes.

Para criar, a UI consulta serviços do gabinete e o seu perfil profissional. A seleção de pacientes usa `GET /api/appointments/patient-options?query=...`: mínimo dois caracteres, primeira página, até 20 resultados ativos da organização; apenas ID, nome e estado, com contactos/NIF nulos. O funcionário não recebe a ficha completa, histórico clínico ou a ação de criar pacientes. O responsável cria previamente as fichas em falta.

Criação conserva Idempotency-Key e proteção de conflitos de agenda; alterações exigem If-Match com ETag atual e recusam versões antigas. Respostas de marcações do funcionário mantêm a projeção pessoal sem campos financeiros/observações administrativas. Nenhuma ação envia SMS ou email.

Validação: 157/157 testes Application com PostgreSQL, incluindo acesso próprio, rejeição de colega/outra organização, reagendamento, cancelamento, idempotência e versão antiga; 77/77 testes frontend. Lint dos ficheiros alterados e compilação/publicação Angular local concluídos. O backend operacional deve ser reiniciado pelo utilizador para carregar as novas capacidades; não foi iniciada outra instância em segundo plano.
