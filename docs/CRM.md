# CRM e seguimento de clientes

Contrato por implementar. O CRM enriquece a ficha partilhada da empresa e ajuda a receção a acompanhar os clientes após um serviço ou quando se aproxima uma data relevante.

## Fases e invariantes

1. **Fase 1.** Introduzir os módulos `ClinicalRecords` e `Crm`, ambos dependentes de `Core`. O primeiro protege o separador clínico e as operações clínicas existentes, mantendo as permissões individuais. O segundo disponibiliza notas administrativas, etiquetas, ativos e tarefas. A tarefa diária idempotente gera apenas tarefas para a receção. Nesta fase, o CRM funciona sem `Communications`.
2. **Fase 2.** SMS promocional com `Crm` e `Communications` ativos, consentimento, subquota diária de créditos CRM por empresa e pausa automática por saldo baixo. Lembretes de 24 h e aniversários mantêm prioridade. Aplicam-se as [regras de SMS](SMS-REGRAS-PRODUTO.md) e a respetiva [aceitação](SMS-ATIVACAO.md).
3. **Fase 3.** Recolher satisfação após uma visita concluída por email ou na Área de cliente. Uma resposta por visita, com controlo de titularidade ou ligação individual de uso único.

A revogação de uma licença bloqueia o respetivo acesso operacional e o trabalho automático. Conserva o histórico e permite os percursos autorizados de exportação e anonimização. Todas as consultas delimitam explicitamente a empresa e, nas operações de gabinete, o gabinete autorizado. Uma ficha partilhada pode ter histórico em vários gabinetes.

## Entidades

| Entidade | Dados e regras |
| --- | --- |
| `ClientNote` | Empresa, paciente, gabinete de origem, autor, data, texto administrativo e versão. Dados clínicos pertencem ao registo clínico. |
| `ClientTag` / `PatientTag` | Catálogo da empresa com nome normalizado único e associação única entre etiqueta e paciente da mesma empresa. |
| `ClientAsset` | Empresa, paciente, `Kind` de enumeração fechada, identificação, campos descritivos limitados, data relevante, estado ativo e versão. Uma consulta só pode escolher um ativo ativo da própria ficha. |
| `FollowUpTask` | Empresa, gabinete responsável, paciente, origem (consulta, ativo ou regra de inatividade), data, estado, chave de deduplicação, versão e eventual nota de resultado. |
| Fase 2 · `OutboxMessage.PatientId` | Referência direta à ficha para cada mensagem CRM, usada na validação de envio e na anonimização. |
| Fase 3 · `VisitFeedback` | Empresa, gabinete, paciente, consulta concluída, avaliação, comentário opcional e data. Unicidade por consulta. |

A tarefa diária considera retornos de serviço, datas de ativos e inatividade. Exclui fichas inativas ou anonimizadas e considera consultas da empresa inteira. Uma consulta futura para o mesmo serviço/ativo evita uma tarefa de retorno. Para inatividade, qualquer consulta futura basta. A chave por empresa identifica a ocorrência da regra (por exemplo, o retorno da mesma consulta). A unicidade persistida assegura que reinícios, repetições e execuções concorrentes criam, no máximo, uma tarefa por ocorrência.

## API e acesso

As rotas novas abaixo identificam os percursos do contrato. O backend valida sessão ativa, papel, capacidade, gabinete e licença. Mutações autenticadas exigem CSRF. Dados pessoais usam `Cache-Control: no-store`.

| Operação | Papel e resultado |
| --- | --- |
| `GET/POST /api/patients/{id}/clinical-records` e `PUT /api/patients/{id}/clinical-records/{recordId}` | Líder (`Admin`) ou profissional com `OwnPatientsClinical` e acesso clínico autorizado. Exigem `ClinicalRecords` em adição às guardas existentes. |
| `GET/POST /api/patients/{id}/notes` e `DELETE /api/patients/{id}/notes/{noteId}` | Líder e receção com `Crm`. Lista, cria e remove com auditoria. |
| `GET/POST /api/crm/tags`, `PUT /api/crm/tags/{tagId}` e `PUT /api/patients/{id}/tags` | Líder e receção com `Crm`. Gerem catálogo e atribuição de etiquetas. |
| `GET/POST /api/patients/{id}/assets` e `PUT /api/patients/{id}/assets/{assetId}` | Líder e receção com `Crm`. Gerem os ativos da ficha. |
| `GET /api/crm/tasks` e `POST /api/crm/tasks/{id}/complete\|snooze\|dismiss` | Fila de trabalho para a receção com `Crm`. O líder pode acompanhar a operação. Transições com versão. |
| `GET /api/crm/segments` (Fase 2) | Líder e receção com `Crm`. Projeção paginada para os filtros autorizados. |
| `GET/PUT /api/patients/{id}/communication-preferences` | Percurso interno do líder, já protegido por `Admin`. A receção pode consultar o estado promocional em projeção CRM só de leitura. |
| `POST /api/public/communications/opt-out` (Fase 2) | Titular com token assinado ligado à empresa, ficha e finalidade. Revogação idempotente e limitada em frequência. |
| `GET/PUT /api/patient-portal/session/{slug}/marketing-preferences` e consentimento no [tablet](ASSINATURAS.md) | O próprio cliente após comprovar o vínculo à ficha ou pela sessão de assinatura individual. |
| `POST /api/public/feedback/{token}` (Fase 3) ou submissão na Área de cliente | O próprio cliente da consulta concluída. Limite de frequência e comprovação da titularidade. |

Leitura e atualização devolvem 200, criação 201, remoção ou transição sem corpo 204. Erros: 400 dados inválidos, 401 sessão necessária, 403 capacidade ou licença em falta, 404 recurso inexistente ou fora de âmbito, 409 conflito de estado e 412 versão obsoleta nas escritas versionadas. Ligações inválidas ou expiradas devolvem 404, sem revelar a ficha.

## Consentimento, SMS e RGPD

- Só o líder e o próprio cliente podem mudar `PromotionalSmsConsent` ou `PromotionalEmailConsent`. O cliente pode revogar por ligação de opt-out, gerir na Área de cliente com vínculo verificado ou consentir ao assinar no tablet. A receção pode iniciar a recolha da assinatura. O backend só grava a opção confirmada pelo titular. Toda a alteração é auditada, distinguindo o ator e o canal. Coincidências de email ou telefone e a titularidade de um pedido de marcação são insuficientes para dar acesso à ficha.
- Consentimento promocional por canal é opt-in, independente das preferências transacionais e de aniversário. Verificar consentimento, contacto, licença e atividade ao planear e antes de enviar. Uma revogação retira os envios CRM ainda evitáveis.
- Distinguir SMS CRM por `MessageType` próprio. `Purpose = "promotional"` também é usado pelo aniversário. Reservar de forma atómica os créditos da subquota CRM por dia UTC, subordinada aos limites existentes. Dar prioridade aos envios de lembrete e aniversário no processamento e proteger os respetivos créditos e intervalos por destinatário.
- Pausar CRM automaticamente se o saldo da conta da empresa for baixo ou se a leitura estiver indisponível, tiver erro ou estiver desatualizada. Retomar com leitura válida acima do limiar e quota disponível. Sem recurso a outra conta ou reenvio perante aceitação incerta.
- Exportação da ficha inclui notas, ativos, etiquetas atribuídas, tarefas e, nas fases respetivas, mensagens CRM e respostas de satisfação. A operação continua disponível ao líder após revogação das licenças.
- Anonimização limpa as notas e os dados dos ativos, incluindo identificação, descrição e datas de seguimento. Desativa os ativos e conserva apenas as referências estritamente necessárias às consultas. Remove associações de etiquetas, encerra tarefas pendentes e limpa texto livre das tarefas e respostas de satisfação. Abrange cópias CRM na outbox, com os mesmos locks e garantias do [percurso da ficha](PACIENTES-ORGANIZACAO-API.md#alcance-da-anonimização). Dados identificadores ficam fora de logs, auditoria técnica e caches.

## Pontos de entrada e regressões obrigatórias

- Ficha em `/pacientes/:id` com separador clínico condicionado pela licença e acesso a notas, etiquetas e ativos. `/crm` dá acesso à fila e, na Fase 2, aos segmentos autorizados. Consentimento para a receção em leitura. Preferências e satisfação na Área de cliente quando existir vínculo verificado.
- Provar revogação de licença e de acessos, isolamento entre empresas/gabinetes, autorização clínica, negação de escritas promocionais pela receção e ausência de associação por contacto coincidente.
- Provar uma única tarefa por ocorrência com duas execuções PostgreSQL simultâneas e após reinício, supressão por consulta noutro gabinete e zero mensagens CRM na Fase 1.
- Provar exportação e anonimização dos dados CRM com licença revogada, referências históricas intactas e ausência de reidentificação por trabalho atrasado.
- Com fornecedor simulado, provar pausa por saldo baixo, erro e leitura antiga, retoma com saldo válido, subquota concorrente e lembretes/aniversários sem bloqueio pelo CRM. Cobrir retirada do consentimento e resultado desconhecido sem reenvio. Na Fase 3, provar resposta única e rejeição de ligação expirada ou de outro titular.

## Questões em aberto

- Ativar `ClinicalRecords` automaticamente nas instalações de saúde existentes ou por decisão no Admin?
- Fechar os valores de `Kind`, os períodos das regras de seguimento e a atribuição de tarefas entre gabinetes.
- Fechar valor/configuração da subquota, limiar de saldo e validade da leitura, mecanismo de vínculo verificado ao portal e calendário de disponibilização dos percursos de consentimento.
- Validar base legal, texto, retenção e canal de convite de satisfação antes da respetiva ativação.
