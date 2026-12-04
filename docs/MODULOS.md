# Módulos e licenciamento

O catálogo de produto é `GabineteFlow.Domain/Commercial/ModuleCatalog.cs`. O Admin e a API usam a mesma definição. As licenças pertencem à organização inteira; as permissões individuais continuam a limitar quem pode utilizar cada operação.

## Contrato comercial

| Código | Dependências |
| --- | --- |
| Core | Nenhuma |
| Communications | Core |
| Reports | Core |
| XdSync | Core |
| OnlineBooking | Core |
| SmartScheduling | Core |
| Invoicing (planeado) | Core |

Ativações desconhecidas ou com dependências em falta são recusadas. A revogação de um módulo com dependentes ativos é recusada até os dependentes serem desativados. A avaliação de direitos recusa configurações incompletas, incluindo dados antigos; não atribui automaticamente licenças em falta. Ver [regras da subscrição e limite indevido no Admin](INSTALACAO-EMPRESA-UNICA.md#provisionamento-e-acesso).

`GET /api/modules` fornece o catálogo e as licenças efetivas da sessão. O frontend não concede módulos quando a sessão omite essa informação. Rotas opcionais redirecionam para a página de módulos quando falta a licença; a API mantém a decisão autoritativa. Os códigos em rotas/contratos são identificadores estáveis, não dados fictícios.

Planeamento e processamento da outbox verificam a licença `Communications`. SMS e email são canais desse módulo. A ativação e configuração de cada canal seguem o [contrato de Comunicações](COMUNICACOES.md).

## Agenda Inteligente

Mantida dentro de Scheduling. A rota `/agenda-inteligente` está ativa e exige as guardas `Patients.Manage` e `SmartScheduling`. O menu usa a mesma capacidade e licença. A API exige papel Admin ou Reception, acesso ao gabinete e licença `SmartScheduling`.

1. A receção regista paciente da organização, serviço do gabinete, preferência opcional de profissional e intervalo futuro de disponibilidade. Uma entrada em espera por paciente/serviço/gabinete é permitida de cada vez.
2. O módulo apresenta até 100 vagas de consultas canceladas nos próximos 90 dias, com profissional ativo e horário livre.
3. O matcher existente avalia até 200 candidatos por ordem de entrada e devolve até 20 sugestões compatíveis com serviço, duração, profissional e disponibilidade. Pacientes com consultas simultâneas na organização são excluídos na consulta SQL. Uma máquina exigida pelo serviço tem de estar ativa e livre.
4. A receção contacta o paciente manualmente, escolhe uma sugestão e confirma explicitamente antes de criar a consulta. Consultar/escolher sugestões não reserva nem envia mensagens.
5. A aprovação confirma o intervalo mostrado, serviço, profissional e máquina. O servidor recalcula e compara estes valores na transação e revalida a disponibilidade. Uma divergência devolve 409, conserva a entrada em espera e não cria consulta nem envia mensagens. A interface recarrega as sugestões para nova confirmação. Consulta, estado da entrada e auditoria são persistidos na mesma transação. O contexto usa os acessos e a licença atuais no servidor. Serviços de gabinetes diferentes têm identidades próprias.

Lista paginada em 30 entradas; arquivo por estado, sem eliminação física. Estados persistidos: Waiting, Booked, Cancelled. Prazo terminado é uma apresentação derivada das datas. Revogar a licença bloqueia a funcionalidade e mantém entradas e consultas existentes.

## API

Todos os endpoints seguintes exigem sessão, gabinete autorizado, papel Admin/Reception e licença SmartScheduling. Limite de 60 pedidos por utilizador/minuto, sem fila. Mutações exigem CSRF.

| Método | Caminho | Contrato |
| --- | --- | --- |
| GET | `/api/smart-scheduling/waitlist?page=1` | Lista e histórico paginados |
| POST | `/api/smart-scheduling/waitlist` | PatientId, ServiceId, PreferredPractitionerId opcional, EarliestStart e LatestEnd ISO com offset; 201 com Id/Version |
| GET | `/api/smart-scheduling/vacancies` | Cancelamentos futuros ainda livres |
| GET | `/api/smart-scheduling/vacancies/{id}/suggestions` | Sugestões, contacto e versão da entrada |
| POST | `/api/smart-scheduling/waitlist/{id}/approve` | `vacancyId`, `version`, `startsAt`, `endsAt`, `serviceId`, `practitionerId`, `equipmentId` (nulo quando não aplicável). 201 com a consulta criada. |
| POST | `/api/smart-scheduling/waitlist/{id}/cancel` | Version, 204 após arquivar a entrada |

412 significa versão desatualizada; 409 significa entrada/vaga já tratada ou concorrência. Não existem retries automáticos de mutações. Espera por locks na aprovação/retirada limitada a 3 segundos. As queries filtram por gabinete ou empresa.

## Fronteiras de código

Licença comercial e assembly são conceitos distintos. Um `.csproj` só se justifica por regras coesas e uma interface pequena; não criar quatro camadas por funcionalidade. Usamos a mesma API e base de dados. Agenda Inteligente pertence a `GabineteFlow.Scheduling/SmartScheduling`; marcações continuam a passar pelo fluxo transacional de Scheduling.
