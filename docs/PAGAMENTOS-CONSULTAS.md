# Contactos e recebimento único por consulta

`GET /api/appointments/{id}` acrescenta `contact: { phone, email }` ao detalhe autorizado. Os contactos são lidos do paciente da consulta, na organização/gabinete da sessão. O funcionário continua limitado aos detalhes das próprias consultas; a resposta pessoal recebe contacto, mas não recebe `payment`, preço, notas ou XD. Não alarga acesso ao catálogo de pacientes. O detalhe usa `Cache-Control: no-store`.

Para os perfis financeiros já autorizados (Admin/Reception), o detalhe acrescenta `payment: CashMovementView | null`. É o recebimento Income mais antigo associado à consulta; permite reimprimir um talão sem escrever outro movimento. A reimpressão conserva montante, método, descrição, data e operador registados. Quando há duplicados legados, todos os movimentos permanecem no livro de caixa; esta alteração não reconcilia nem apaga registos financeiros antigos.

`POST /api/cash-register/movements` mantém o corpo existente. Para Income com AppointmentId:

1. Abre transação e valida a consulta no gabinete da sessão e a correspondência do PatientId, quando fornecido.
2. Executa UPDATE condicional na chave da consulta (`PaymentRecorded=false` e ausência de Income existente), marcando PaymentRecorded=true. O bloqueio de linha PostgreSQL serializa os pedidos de todas as instâncias da API. Só um pedido pode reclamar o recebimento.
3. Grava movimento e auditoria na mesma transação. Qualquer falha reverte também o marcador. O marcador não altera a versão da agenda, pois a concorrência de agenda e o recebimento são operações independentes.
4. Pedido vencedor devolve 201; concorrente/repetição devolve 409 com indicação para consultar/reimprimir (ou devolve 200 com o movimento original quando repetido com a mesma `Idempotency-Key` e dados). Consulta inexistente/fora do gabinete: 404; paciente diferente: 400. Movimentos sem consulta e os restantes tipos mantêm o fluxo anterior.
5. Se a caixa do dia de hoje já estiver fechada, o pagamento não altera o dia fechado nem é recusado: adquire `CashDayLock` por ordem crescente (hoje → amanhã), marca a consulta como paga e regista o movimento na caixa de amanhã (`CashDate = dia seguinte` no fuso do gabinete), devolvendo aviso explícito em PT-PT («Caixa de hoje já fechada: pagamento registado na caixa de amanhã, DD/MM.»). Se o dia seguinte também já estiver fechado, devolve 409. O mesmo se aplica a movimentos manuais. Repetições idempotentes devolvem o mesmo movimento, data de caixa e aviso; reabrir o dia fechado conserva os movimentos já atribuídos ao dia seguinte.

O pagamento fica persistido **antes de abrir o talão**. Fechar, usar o X, não imprimir, recarregar ou mudar de computador não elimina o recebimento nem permite outro. A UI troca Registar pagamento por Pagamento registado/Reimprimir talão e, após conflito/resposta perdida, volta a consultar o detalhe. Não depende de localStorage ou de guardar ao clicar Fechar. Um pagamento por consulta; fracionamento/estornos exigiriam um fluxo de domínio próprio.

Migration `20261018182204_AppointmentPaymentRecorded`: coluna booleana com default false; backfill marca true onde existe Income associado, preservando todos os movimentos, inclusive duplicados. Aplicar antes da nova API. Só foi aplicada nas bases descartáveis de testes. Esta guarda abrange os fluxos da API; não é uma promessa de impedir SQL administrativo direto.

Verificação PostgreSQL: cinco pedidos concorrentes → um 201/quatro 409, um movimento/uma auditoria; pagamento recuperável noutra sessão; falha SQL reverte marcador e permite retry; backfill conserva dois movimentos legados e bloqueia um terceiro. Angular/E2E cobrem contacto, fechar/reabrir e reimprimir sem novo POST.

O ecrã O meu gabinete passa a oferecer ferramentas por capacidade (agenda, pacientes, caixa, equipa, gabinetes, horários e configuração), acesso claro à troca de gabinete e horário pessoal/ausências quando há um perfil ativo. Não consulta disponibilidade sem perfil, nem inventa métricas ou alarga permissões.
