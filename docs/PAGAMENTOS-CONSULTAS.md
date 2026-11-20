# Contactos e recebimento único por consulta

`GET /api/appointments/{id}` acrescenta `contact: { phone, email }` ao detalhe autorizado. Os contactos são lidos do paciente da consulta, na organização/gabinete da sessão. O funcionário continua limitado aos detalhes das próprias consultas; a resposta pessoal recebe contacto, mas não recebe `payment`, preço, notas ou XD. Não alarga acesso ao catálogo de pacientes. O detalhe usa `Cache-Control: no-store`.

Para os perfis financeiros já autorizados (Admin/Reception), o detalhe acrescenta `payment: CashMovementView | null`. É o recebimento Income mais antigo associado à consulta; permite reimprimir um talão sem escrever outro movimento. A reimpressão conserva montante, método, descrição, data e operador registados. Quando há duplicados legados, todos os movimentos permanecem no livro de caixa; esta alteração não reconcilia nem apaga registos financeiros antigos.

`POST /api/cash-register/movements` mantém o corpo existente. Para Income com AppointmentId:

1. Valida a consulta no gabinete da sessão, o `PatientId` quando fornecido e o montante exato de `ExpectedPrice`. Um montante diferente devolve 400.
2. Executa UPDATE condicional na chave da consulta (`PaymentRecorded=false` e ausência de Income existente), marcando PaymentRecorded=true. O bloqueio de linha PostgreSQL serializa os pedidos de todas as instâncias da API. Só um pedido pode reclamar o recebimento.
3. Grava movimento e auditoria na mesma transação. Uma falha reverte o marcador. Nesta operação, `PaymentRecorded` muda sem incrementar a versão da agenda.
4. Pedido vencedor devolve 201; concorrente/repetição devolve 409 com indicação para consultar/reimprimir. Consulta inexistente/fora do gabinete: 404; paciente diferente: 400. Movimentos sem consulta e os restantes tipos mantêm o fluxo anterior.

O pagamento fica persistido **antes de abrir o talão**. Fechar, usar o X, não imprimir, recarregar ou mudar de computador não elimina o recebimento nem permite outro. A UI troca Registar pagamento por Pagamento registado/Reimprimir talão e, após conflito/resposta perdida, volta a consultar o detalhe. Não depende de localStorage ou de guardar ao clicar Fechar. Um pagamento por consulta; fracionamento/estornos exigiriam um fluxo de domínio próprio.

Para consultas de preço previsto zero, `POST /api/appointments/{id}/settle-free` exige Admin ou Reception, CSRF e `If-Match`. Devolve a consulta com o ETag atualizado. Consultas já liquidadas, canceladas ou ainda por aprovar são recusadas com 400. Marca `PaymentRecorded`, incrementa `Version` e audita `Appointment.SettledFree`, sem criar movimento de caixa. A coluna `PaymentRecorded` conserva o valor inicial das consultas que já tinham um recebimento em caixa antes da sua introdução.
