# Revisão de fiabilidade dos SMS — 29/10/2026

## Conclusão

Há problemas concretos a corrigir antes de confiar nos automáticos em produção. Dois foram reproduzidos com PostgreSQL descartável e gateway falso, sem comunicações reais. Não foi encontrado um caminho normal de reenvio ilimitado ao fornecedor: Pending é reclamado atomicamente e Unknown não volta ao caminho de envio. Isso não garante entrega nem ausência de custos indevidos na carteira interna.

Revisão do estado atual dos ficheiros, incluindo trabalho concorrente. Nenhum ficheiro funcional foi alterado nesta revisão. O formulário Admin uSendit em curso do AGY não foi tratado como integração concluída.

## P1 — Lembrete reclamado pode sair com data antiga depois de reagendar

Referências: `Delivery/AppointmentNotificationInterceptor.cs:210–216`, `Delivery/OutboxProcessor.cs:85–102` e `:427–453`.

O processador coloca até dez mensagens em Processing antes de as enviar. O reagendamento só retira mensagens Pending. Se ocorrer depois de o lote ser reclamado, o lembrete antigo escapa à retirada. Na preparação do envio, ResolveAsync verifica estado/início atual da consulta, mas não compara o horário/evento planeado com o conteúdo já renderizado. Se o novo início continua no futuro, o texto antigo passa.

Reprodução: confirmation e reminder são reclamados no mesmo lote; durante o envio da primeira mensagem, a API reagenda de 01/07 para 02/07. O lembrete antigo passa pelo adiamento do cooldown; depois de terminar o intervalo, é enviado com texto de 01/07. O teste que exige que esse MessageId não saia falha. Há ainda mensagens novas para a nova versão, pelo que o paciente pode receber comunicações contraditórias e consumos adicionais.

Correção recomendada: persistir a identidade/horário planeado do evento e revalidar antes do envio, coordenando com a mutação da consulta. Não comparar cegamente Version: chegada/autorização também podem incrementá-la sem alterar a validade do lembrete. Tratar explicitamente a corrida com o envio já iniciado; não prometer recolher uma mensagem já aceite pelo fornecedor.

## P1 — Cancelar SMS adiado pode deixar créditos internos retidos sem envio

Referências: `Delivery/OutboxProcessor.cs:235–273`, `Delivery/AppointmentNotificationInterceptor.cs:210–216`, `Credits/SmsCreditService.cs:18–65`.

Quando um aviso encontra o destinatário em cooldown, a carteira já foi debitada pela reserva. A mensagem volta a Pending e mantém a reserva para tentar depois. Se a consulta for cancelada/reagendada antes dessa tentativa, WithdrawPendingAsync marca Cancelled mas não devolve a reserva. A mensagem terminal deixa de ser processada; a retenção pode apagá-la posteriormente sem acertar créditos.

Reprodução: carteira inicial 20; confirmação enviada consome 1, ficando 19; aviso de reagendamento é adiado pelo cooldown e reserva mais 1, ficando 18; cancelar a consulta cancela o aviso, mas o saldo continua 18. O saldo esperado para este cenário é 19. Não foi enviado esse aviso: isto prova retenção indevida na **carteira interna**, não cobrança desse SMS pela uSendit.

O mesmo padrão merece revisão em saídas definitivas anteriores ao gateway (por exemplo, preferências revogadas ou contacto alterado numa tentativa posterior): MarkRejected não devolve automaticamente uma reserva prévia. Usar compensação idempotente, garantindo que não se devolvem créditos de mensagens já submetidas/Unknown.

## P2 — Uma falha comprovadamente anterior ao envio é tornada definitiva

**Atualização durante a revisão:** Claude registou e começou a corrigir este caminho, incluindo ReleaseAsync/backoff e tratamento de exceções. O achado descreve a versão que foi lida/compilada para os probes; não deve ser apresentado como ainda aberto depois da integração sem voltar a testar. Não revalidei a alteração concorrente nesta revisão. Os dois P1 reproduzidos acima são cenários distintos e continuam a exigir validação específica.

Referências: `Delivery/UsenditSmsGateway.cs:196–203`, `Delivery/OutboxProcessor.cs:298–324` e `Model/OutboxMessage.cs:193–210`.

O gateway distingue NotAttempted para DNS/ligação recusada e outros casos em que nada saiu. Mas o switch do processador só separa Accepted e Unknown; NotAttempted cai em MarkRejected, estado Failed, e reembolso. MarkFailed com backoff existe, mas não é usado neste resultado. Assim, uma indisponibilidade transitória pode perder definitivamente o lembrete após uma única tentativa sem envio.

Evidência: leitura do caminho completo, sem probe específico desta falha. Separar NotAttempted de Rejected e aplicar tentativas limitadas até à validade do lembrete. Rever também a reserva do destinatário: é adquirida antes do gateway e não deve impedir a repetição segura de uma tentativa comprovadamente não submetida. Unknown continua sem reenvio cego.

## P1 — Ativar/configurar SMS não recupera lembretes das consultas já existentes

Referências: `Delivery/AppointmentNotificationInterceptor.cs:35–46`, `:169–176`, `:219–248` e `CommunicationsModule.cs:95–98`.

As mensagens são criadas no interceptor ao adicionar/reagendar/aceitar/cancelar consultas e apenas com delivery/canal prontos. Consultas criadas enquanto os envios estão Off ou o canal está incompleto não geram filas para enviar mais tarde. Alterar as credenciais/definições não é uma alteração de Appointment, e o processador só consome filas existentes: não há rotina de recuperação de lembretes elegíveis encontrada na revisão.

Impacto: configurar o gateway hoje não basta para dar lembretes às consultas futuras já marcadas. Requer planeamento idempotente de recuperação, com janela de validade e regra explícita para consultas marcadas com menos de 24h. Não criar confirmação retroativa nem SMS depois do início.

Evidência: leitura de código; não foi alterada a instalação nem executada uma ativação real.

## Lacunas e limites

- Aniversários XD continuam sem rotina implementada/validada no estado revisto; os requisitos registados não são prova de envio automático. Exigir deduplicação persistente por empresa/cliente XD/ano antes de ligar o default.
- Recovery converte qualquer Processing antigo em Unknown, mesmo que o processo tenha caído antes de chamar o fornecedor. É conservador contra duplicados, mas pode deixar mensagens nunca enviadas à espera de reconciliação indefinida. Requer observabilidade/revisão e eventualmente uma fase persistente de submissão mais precisa.
- ReconcileAsync consulta Unknown de cinco em cinco minutos sem prazo máximo. Isso não é um ciclo de reenvio SMS, mas pode acumular trabalho indefinidamente e precisa de alertas/revisão operacional.
- Accepted na reconciliação não executa SettleAsync. A reserva estimada permanece, sem acerto com custo real; o gateway atual de reconciliação não obtém CreditsSpent. Não apresentar esse consumo como preço real confirmado sem suporte do fornecedor.
- Não houve teste real de saldo, remetente, receção no telemóvel, relatório de entrega ou utilizadores subordinados uSendit.

## Verificação executada

Foram executados **14 testes**: **12 existentes passaram**, **2 probes novos falharam**, **0 ignorados**. Falhas correspondem aos dois primeiros achados e demonstram a divergência entre comportamento esperado e observado. Asserções esperadas: não enviar o MessageId antigo; devolver o saldo a 19 após cancelar o aviso que não saiu.

Probes fora da suite versionada, em `.local/SmsReliabilityReviewProbes.cs` e `.local/SmsRescheduleReviewProbes.cs`. Importados apenas nesta execução por `.local/sms-review-probes.targets`, sem editar o projeto. Artefactos `.local/sms-review-build`. Usam fixtures que criam/apagam bases próprias e gateways locais falsos; não chamam uSendit/Mailgun nem mexem na demonstração. Ficheiros produtivos permanecem intactos.

Repetir a revisão depois das correções e da integração Admin. Os testes existentes de carteira/concorrência/proteções são úteis, mas os dois cenários em falta mostram que passar essa suite não basta para garantir fiabilidade.
