# Fronteiras técnicas e módulos comerciais

Um módulo comercial é uma capacidade licenciada por organização. Um projeto `.csproj` é uma fronteira de código e dependências; não cria por si só uma licença, uma aplicação ou um serviço independente.

Criar um projeto quando há regras próprias, casos de uso que evoluem em conjunto e uma interface pequena com o resto do sistema. A quantidade de linhas ou de ecrãs não determina esta decisão. Uma melhoria de pesquisa, um filtro, um campo ou uma exportação pontual pode ficar numa pasta do projeto responsável. Um conjunto grande de alterações à agenda básica também pode continuar em `Scheduling` se pertencer às mesmas regras. Uma capacidade pequena e vendida separadamente não precisa obrigatoriamente de assembly próprio.

Não criar quatro projetos de camadas por funcionalidade. Nesta fase usamos uma aplicação, a mesma API e a mesma base de dados. Os módulos não referenciam a API nem Infrastructure. O host regista serviços; Infrastructure implementa os acessos a dados e mantém as migrations. Evitar referências circulares e escritas diretas nas tabelas de outro módulo: as marcações continuam a passar pelo fluxo transacional de Scheduling.

## Agenda Inteligente — base implementada

- Localização: `backend/src/GabineteFlow.Scheduling/SmartScheduling`, namespace `GabineteFlow.Scheduling.SmartScheduling`. Faz parte do assembly Scheduling, que referencia apenas Domain; Application continua a referenciar Scheduling e o host regista `WaitlistMatcher`. O módulo comercial não exige outro `.csproj`.
- Código comercial estável: `SmartScheduling`. Nome: Agenda Inteligente. O painel central permite atribuir/revogar uma licença piloto por organização, sem licença automática em novas empresas nem alterações a subscrições existentes.
- Licenciamento usa `SubscriptionModule` existente, com `Scope=Organization` e sem `EstablishmentId`. Não precisa de nova tabela/migration para o código comercial. Todos os gabinetes recebem o módulo; as permissões individuais continuam separadas.
- Motor puro `WaitlistMatcher.FindMatches`: recebe contexto autorizado do servidor, vaga, candidatos, instante atual e limite (1–100). Bloqueia sem licença ou fora da organização/gabinetes/profissional autorizados antes de enumerar candidatos. Só sugere entradas ativas da organização, com serviço, gabinete, profissional, duração e disponibilidade compatíveis. Ordena pelo pedido mais antigo e devolve cada paciente uma vez. Não devolve contactos.
- As datas são instantes com offset. A conversão de preferências semanais/fusos fica no adaptador futuro. Os serviços atuais pertencem ao gabinete: não assumir equivalência de serviços de gabinetes diferentes pelo nome.
- Uma sugestão não reserva nem cria uma marcação, não garante que o horário continua livre e não envia comunicações.

`SmartSchedulingContext` é interno ao fluxo de aplicação: construir a partir de entitlements atuais e permissões de agenda, nunca desserializar de um corpo HTTP. Revalidar em cada operação. Para funcionários, preencher obrigatoriamente `RestrictedPractitionerId` com o perfil obtido no servidor; se não houver perfil, recusar acesso. Uma licença não concede acesso às agendas dos colegas. Sem contexto comercial válido, falhar fechado, incluindo modo standalone.

## Trabalho necessário para o MVP operacional

Esta base não é um módulo acabado para vender. Falta persistência da lista de espera com auditoria/arquivo, API e UI, obtenção de vagas reais, reservas temporárias concorrentes e métricas de resultados. O motor e o licenciamento podem ser desenvolvidos/testados já; a licença piloto não apresenta essas funcionalidades como entregues.

Antes de expor endpoints, obter os candidatos e preferências no servidor com filtros EF/RLS por organização e restringir gabinetes/profissional à sessão. Proteger endpoints com licença e permissões; a guarda de HTTP tem de recusar a ausência de tenant (não confiar apenas no comportamento standalone atual de `RequireModule`). Traduzir `SmartSchedulingAccessException` para 403 e nunca devolver detalhes dos candidatos recusados. Desativação preserva dados/histórico e impede operações novas; definir a política de reservas em curso antes do MVP.

A confirmação deve voltar a validar disponibilidade, suspensão, licença e autorização dentro da transação existente de marcações. As métricas distinguem valor estimado de marcações de pagamentos recebidos. Email/SMS são opcionais e continuam bloqueados pelo contrato de [segurança de comunicações](SEGURANCA-COMUNICACOES.md).
