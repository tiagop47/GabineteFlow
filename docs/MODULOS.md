# Módulos e licenciamento

O catálogo de produto é `GabineteFlow.Domain/Commercial/ModuleCatalog.cs`. O Admin e a API usam a mesma definição. As licenças pertencem à organização inteira; as permissões individuais continuam a limitar quem pode utilizar cada operação.

## Contrato comercial

| Código          | Dependências         |
| --------------- | -------------------- |
| Core            | Nenhuma              |
| Communications  | Core                 |
| Sms             | Core, Communications |
| Email           | Core, Communications |
| Reports         | Core                 |
| XdSync          | Core                 |
| OnlineBooking   | Core                 |
| SmartScheduling | Core                 |

Ativações desconhecidas ou com dependências em falta são recusadas. A revogação de um módulo com dependentes ativos é recusada até os dependentes serem desativados. A avaliação de direitos recusa configurações incompletas, incluindo dados antigos; não atribui automaticamente licenças em falta. Não há prazo nem limite de utilizadores. Suspensão, cancelamento e início futuro da subscrição continuam a impedir o acesso operacional.

`GET /api/modules` fornece o catálogo e as licenças efetivas da sessão. O frontend não concede módulos quando a sessão omite essa informação. Rotas opcionais redirecionam para a página de módulos quando falta a licença; a API mantém a decisão autoritativa. Os códigos em rotas/contratos são identificadores estáveis, não dados fictícios.

Planeamento e processamento da outbox verificam Communications e a licença do canal concreto. Uma licença SMS não ativa email nem o inverso. As barreiras globais de transporte continuam desligadas; esta entrega não autoriza nem executa SMS/email real.

## Agenda Inteligente

Mantida dentro de Scheduling, sem novo projeto ou microserviço. A interface encontra-se em `/agenda-inteligente`; acesso exclusivo a Admin/Reception com licença SmartScheduling. Funcionários conservam a agenda partilhada e a receção de clientes, sem ganhar gestão de listas de outros profissionais.

1. A receção regista paciente da organização, serviço do gabinete, preferência opcional de profissional e intervalo futuro de disponibilidade. Uma entrada em espera por paciente/serviço/gabinete é permitida de cada vez.
2. O módulo apresenta até 100 vagas de consultas canceladas nos próximos 90 dias, com profissional ativo e horário livre.
3. O matcher existente avalia até 200 candidatos por ordem de entrada e devolve até 20 sugestões compatíveis com serviço, duração, profissional e disponibilidade. Pacientes com consultas simultâneas na organização são excluídos na consulta SQL.
4. A receção contacta o paciente manualmente, escolhe uma sugestão e confirma explicitamente antes de criar a consulta. Consultar/escolher sugestões não reserva nem envia mensagens.
5. Aprovação verifica novamente licença e disponibilidade. A criação usa as validações, locks, constraints e idempotência existentes. Consulta, estado da entrada e auditoria são persistidos na mesma transação. Conflitos deixam a entrada em espera.

Lista paginada em 30 entradas; arquivo por estado, sem eliminação física. Estados persistidos: Waiting, Booked, Cancelled. Prazo terminado é uma apresentação derivada das datas. Revogar a licença bloqueia a funcionalidade e mantém entradas e consultas existentes.

## API

Todos os endpoints seguintes exigem sessão, gabinete autorizado, papel Admin/Reception e licença SmartScheduling. Limite de 60 pedidos por utilizador/minuto, sem fila. Mutações exigem CSRF.

| Método | Caminho                                            | Contrato                                                                                                             |
| ------ | -------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------- |
| GET    | `/api/smart-scheduling/waitlist?page=1`            | Lista e histórico paginados                                                                                          |
| POST   | `/api/smart-scheduling/waitlist`                   | PatientId, ServiceId, PreferredPractitionerId opcional, EarliestStart e LatestEnd ISO com offset; devolve Id/Version |
| GET    | `/api/smart-scheduling/vacancies`                  | Cancelamentos futuros ainda livres                                                                                   |
| GET    | `/api/smart-scheduling/vacancies/{id}/suggestions` | Sugestões, contacto e versão da entrada                                                                              |
| POST   | `/api/smart-scheduling/waitlist/{id}/approve`      | VacancyId e Version; devolve consulta criada                                                                         |
| POST   | `/api/smart-scheduling/waitlist/{id}/cancel`       | Version; arquiva a entrada                                                                                           |

412 significa versão desatualizada; 409 significa entrada/vaga já tratada ou concorrência. Não existem retries automáticos de mutações. Espera por locks na aprovação/retirada limitada a 3 segundos. Toda a rota filtra explicitamente por gabinete/empresa; não existem filtros globais de empresa nem RLS.

Aplicar migrations e permissões pelo procedimento de atualização, com backup validado antes de alterar a base em uso.

Os E2E compilam frontend/API e utilizam uma base descartável. O executor já não substitui o wwwroot da instância em uso durante os testes.

## Fronteiras de código

Licença comercial e assembly são conceitos distintos. Um `.csproj` só se justifica por regras coesas e uma interface pequena; não criar quatro camadas por funcionalidade. Usamos a mesma API e base de dados. Agenda Inteligente pertence a `GabineteFlow.Scheduling/SmartScheduling`; marcações continuam a passar pelo fluxo transacional de Scheduling.

`SmartSchedulingContext` é construído no servidor a partir de acessos/licenças atuais, nunca desserializado do pedido. Uma sugestão não reserva, não cria consulta e não envia mensagens. A confirmação revalida disponibilidade, autorização e licença na transação. Revogar preserva dados e impede operações novas. Serviços de gabinetes diferentes não são equivalentes só por terem o mesmo nome.
