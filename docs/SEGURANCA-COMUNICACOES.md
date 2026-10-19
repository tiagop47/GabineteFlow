# Segurança de SMS, email e APIs externas

## Contrato desta entrega

Envios reais de SMS/email estão bloqueados em todos os ambientes, incluindo produção. Configurar gateways, credenciais ou contratar o módulo não ativa envios. Tudo o que envia está no módulo `GabineteFlow.Communications` (ver [COMUNICACOES.md](COMUNICACOES.md#onde-está-cada-coisa)); não existe envio, teste de envio nem campanha fora dele.

`CommunicationDeliveryPolicy` mantém o bloqueio independente da configuração: o repositório recusa enqueue antes de escrever, os adaptadores devolvem falha sem criar cliente HTTP e o worker devolve zero antes de abrir scope ou consultar mensagens. O worker não está registado como serviço alojado. Não devolver sucesso simulado nem um identificador de entrega quando não houve envio.

O esquema da outbox tem unicidade de organização/canal/evento, FK composta para organização/gabinete e filtro EF/RLS por organização. A unicidade não substitui o cooldown de destinatário: eventos diferentes continuam a exigir a reserva persistente descrita abaixo. A migration `OutboxIntegrity` complementa `TransactionalOutbox`; nenhuma deve ser aplicada à BD de utilização como parte da execução dos testes.

O algoritmo de envio/retry existente no rascunho permanece inacessível e não está aprovado para ativação: não integra ainda a reserva por destinatário, orçamento e reconciliação de resultados ambíguos. Uma futura implementação tem de abrir `TenantDataScope.BeginOrganization` para cada organização antes de ler ou alterar as suas mensagens; contexto sem pedido HTTP é contexto de sistema.

Não há endpoint de envio manual nem de campanhas (`send-test` e campanhas foram removidos). Alterar modelos e definições exige Admin do gabinete, sessão, módulo e CSRF, com limite próprio. `GET /api/communications/summary` indica explicitamente o bloqueio; saldos e contagens de fornecedores não consultados são nulos.

A conta uSendit é central da plataforma (credenciais só em configuração); o painel Admin já não configura uSendit/Mailgun por empresa e mostra registos antigos como sem efeito.

Como segunda barreira (`ExternalHttpSafety`, composta por `AddCommunications`), todos os clientes HTTP criados por `IHttpClientFactory`, em ambas as APIs, rejeitam pedidos antes de chegar ao transporte. Inclui clientes nomeados e tipados, todos os métodos e destinos. Esta barreira não cobre `new HttpClient()`, SMTP, sockets ou acessos SQL XD; não introduzir caminhos alternativos. Uma integração HTTP futura exige alterar deliberadamente esta política e rever os custos. Não foram alteradas operações XD existentes.

## Requisitos antes de permitir envios reais

### Bloqueio por destinatário — implementado e verificado localmente

Reserva persistente antes de qualquer futura chamada de envio: empresa + canal + contacto normalizado, e também identificador estável do cliente quando disponível. Janela mínima de 60 segundos partilhada por todos os gabinetes/instâncias. O mesmo evento de negócio fica bloqueado permanentemente por destinatário/canal, mesmo depois da janela. A reserva é independente da transação de negócio e nunca é libertada por falha/timeout. O identificador do cliente é o `PatientId` da consulta, resolvido pelo servidor no envio (mudar o contacto não contorna o intervalo). Decisão explícita (2026-10-19) sobre tentativas bloqueadas: uma mensagem bloqueada **não cria** mensagens nem eventos novos; a mesma linha da outbox volta a ser tentada com espera crescente (1, 4, 16, 64 min) até `MaxAttempts` (5) e depois fica `Failed`. Isto deixa sair, por exemplo, o aviso de remarcação feito segundos depois da confirmação, e nunca duplica: a reserva do mesmo evento é permanente, por isso um evento já reservado falha em todas as tentativas.

SMS exige número internacional explícito (`+` ou `00`), removendo espaços, parênteses e hífen; não adivinhar o país. Email é normalizado para minúsculas; não remover aliases `+` nem pontos. Os identificadores persistidos são HMAC-SHA256; `Communications:RecipientHashKey` é segredo estável de pelo menos 32 caracteres e tem de ser igual em todas as instâncias. Não rodar esta chave sem um plano de migração, pois isso altera os identificadores usados no bloqueio. Cliente e evento são resolvidos pelo servidor; o cliente HTTP não escolhe uma identidade nova para contornar o bloqueio.

O limitador HTTP de comunicações permite 30 pedidos por minuto por utilizador (por instância), devolvendo 429/Retry-After. Não substitui o bloqueio persistente. Enquanto os envios estão desativados, o endpoint continua a devolver 503 e não cria reservas. O mecanismo de reserva é testado diretamente com PostgreSQL local, sem fornecedores.

O envio real mantém-se bloqueado até uma entrega específica integrar o mecanismo acima no transporte e implementar/testar os restantes requisitos:

- Usar obrigatoriamente a reserva persistente implementada no percurso real de envio, com evento e cliente derivados de registos autorizados no servidor. A reserva não é um comprovativo de entrega. Sem base de dados, segredo ou migration, falhar fechado; nunca recorrer a um lock apenas em memória. A migration `CommunicationRecipientSafety` foi aplicada apenas em bases de testes descartáveis nesta entrega.
- Eventos de entrega, falha, callback ou webhook só atualizam estado; nunca geram novos envios. Origem e causalidade são controladas no servidor, sem confiar em cabeçalhos ou campos enviados pelo cliente.
- Limites transacionais de volume e despesa por empresa, canal e período, mais teto global. Contabilizar segmentos SMS e reservar orçamento antes da chamada. Sem limite/preço conhecido, bloquear.
- Kill switch global e por empresa, ambiente de teste com destinatários permitidos e credenciais distintas, autorização explícita para produção.
- Uma tentativa por envio. Timeout após possível aceitação = estado desconhecido, sem retry automático; reconciliar com o fornecedor antes de qualquer nova tentativa. Falhas não disparam SMS/email de alerta pelo mesmo canal.
- Bloqueio temporário após falhas sucessivas, limites de concorrência, auditoria sem conteúdo/contactos/segredos e testes de recursão, concorrência, reinício e indisponibilidade com fornecedores simulados locais.

Não se promete entrega exatamente uma vez através de uma rede externa. A política deve privilegiar evitar custos duplicados, mesmo que alguns envios fiquem pendentes de reconciliação.

## Estado da integração (2026-10-19)

O percurso real de envio existe, sempre atrás de `CommunicationDeliveryPolicy.SendingEnabled => false`: reserva por destinatário, carteira de créditos com reserva antes da chamada, uma tentativa, `Unknown` sem reenvio e reconciliação uSendit por `GetPartnerEvents`. O que está feito e o que ainda bloqueia a ativação está em [COMUNICACOES.md](COMUNICACOES.md#antes-de-ligar-envios-reais).
