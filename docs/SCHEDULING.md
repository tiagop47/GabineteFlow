# Módulo de horários e marcações

`backend/src/GabineteFlow.Scheduling/GabineteFlow.Scheduling.csproj` é um módulo interno da aplicação. Referencia apenas Domain e não depende de ASP.NET, EF, Identity ou integrações externas. Contém a coordenação das marcações (`AppointmentApplication`), o contrato `IAppointmentRepository` e as regras de disponibilidade (`PractitionerAvailability`).

Application referencia Scheduling e mantém os métodos públicos de `ClinicApplication` como fachada. Os DTOs de marcação foram movidos para Scheduling, conservando o namespace CLR anterior por compatibilidade. Os endpoints, payloads e chaves de idempotência existentes mantêm-se. As entidades operacionais existentes continuam em Domain; persistência, locks e auditoria continuam em Infrastructure, na mesma transação da marcação.

## Utilização

Em **Configuração → Profissionais → Horário**, um administrador autorizado do gabinete pode definir vários intervalos por dia, pausas entre intervalos e ausências de dia inteiro. Os horários usam o fuso horário do gabinete no momento da gravação; esse fuso fica guardado com o horário. Há um preenchimento rápido para dias úteis, 09–13 e 14–18.

A restrição é explícita: sem horário configurado ou com `enforced=false`, mantém-se o comportamento anterior. Com `enforced=true`, dias sem intervalos ficam fechados, assim como as datas de ausência. Um horário ativo sem intervalos fecha toda a disponibilidade. Para atravessar a meia-noite, definir intervalos em ambos os dias; `endMinute=1440` representa o fim do dia.

Uma alteração que torne incompatível uma marcação Scheduled/Confirmed ainda não terminada é recusada com 409. A marcação e o horário anterior mantêm-se. Não há cancelamentos ou reagendamentos automáticos. Marcações concluídas, canceladas ou faltas não bloqueiam alterações de disponibilidade futura.

## Contrato HTTP

Ambas as operações exigem a política Admin do gabinete selecionado. No modo multi-organização, o contexto vem da membership e de `X-Establishment-Id`; o corpo não aceita OrganizationId ou ClinicId. Não cria um papel de líder de organização nem concede acesso a outros gabinetes.

| Método | Caminho | Contrato |
| --- | --- | --- |
| GET | `/api/practitioners/{id}/availability` | `{ practitionerId, timeZone, enforced, windows, closedDates, version }`; sem configuração, versão 0 |
| PUT | `/api/practitioners/{id}/availability` | `{ enforced, windows, closedDates, version }`; devolve a versão incrementada |

Cada intervalo contém `{ dayOfWeek, startMinute, endMinute }`. Os dias usam 0=domingo até 6=sábado. Os minutos vão de 0 a 1440; início estritamente anterior ao fim. Máximo: 56 intervalos semanais e 400 ausências. `closedDates` contém datas ISO `YYYY-MM-DD`, entre 2000 e 2100. Intervalos do mesmo dia não se podem sobrepor; intervalos contíguos são permitidos.

PUT exige CSRF e a versão obtida por GET, incluindo 0 para a primeira gravação. Versão obsoleta devolve 412; intervalos inválidos devolvem 400; profissional de outro gabinete devolve 404. Esta operação usa uma versão no corpo, enquanto as alterações de marcação continuam a usar ETag/If-Match.

## Concorrência

Criações adquirem locks transacionais PostgreSQL na ordem: intenção idempotente → profissional → paciente. Alterações de marcação adquirem profissional → paciente. Alterações de disponibilidade adquirem o mesmo lock de profissional. A ordem fixa evita ciclos e coordena várias instâncias da API sem locks de memória.

Assim, fechar um horário enquanto chega uma marcação incompatível só permite um vencedor: se a marcação gravar primeiro, a alteração de horário é recusada; se o horário gravar primeiro, a marcação é recusada. Uma tentativa recusada não deixa auditoria nem dados parcialmente gravados. As exclusões PostgreSQL de paciente/profissional continuam a ser a garantia final contra sobreposição; não foram substituídas por uma consulta prévia de disponibilidade.

As regras verificam todo o intervalo em instantes UTC, incluindo pausas, meia-noite e a hora repetida na mudança de hora de Lisboa. Horas locais inexistentes/ambíguas continuam a ser tratadas pelo editor existente, e a API de marcações exige offset explícito.

Os locks e a exclusão são por gabinete e identificador de profissional/paciente. Ainda é necessário criar uma identidade partilhada de colaborador para impedir sobreposição da mesma pessoa registada em gabinetes diferentes. A ligação conta↔colaborador, a agenda pessoal e o papel de líder ao nível da organização são trabalho separado; este módulo não os implementa.

## Migração e verificação

Aplicar a migration operacional `PractitionerAvailability` antes de publicar esta versão. Não altera as marcações existentes nem cria horários automaticamente. Não foi aplicada à base de produção.

Os testes PostgreSQL usam bases descartáveis e verificam criação, reagendamento, versões, papéis, isolamento por gabinete e concorrência entre gravação de horário e criação de marcação. Os testes do módulo verificam limites, pausas, datas de ausência e mudança de hora. Os testes Angular verificam gravação, preservação do formulário perante conflitos e respostas antigas após troca de profissional.

Validação local: 190 testes backend passaram, sem ignorados (36 Admin, 119 Application, 35 Domain); a suite Angular completa passou com 30 testes. TypeScript, compilação de templates, ESLint, formatação dos ficheiros verificados e build de produção Angular passaram. O editor foi inspecionado em desktop e a 390 px com respostas de API sintéticas, sem overflow horizontal. Esta verificação visual não usou dados de clientes nem substitui os testes HTTP/PostgreSQL.
