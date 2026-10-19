# Revisão de apoio ao Claude — 2026-10-19

Revisão pedida pelo utilizador antes de retomar implementação. Base: commit `8b6b8fe` e alterações locais ainda em curso. Não substitui a implementação do Claude nem autoriza ativar envios. Nenhuma chamada externa, migration na BD em uso ou reinício de API realizado.

## Estado confirmado

- `GabineteFlow.Communications` já concentra modelos, preferências, regras, planeamento, gateways, outbox, carteira e reserva por destinatário. Implementação interna, contratos públicos limitados, sem Hangfire.
- `CommunicationDeliveryPolicy.SendingEnabled` continua `false`; o processador não é alojado para enviar e a barreira HTTP recusa transporte externo.
- Dois commits existentes: `e0c0662` (base funcional) e `8b6b8fe` (consolidação da fronteira).
- Trabalho local ativo: `SendSafeguards`, linhas/configurações de quotas e saúde do fornecedor, composição e ligação ao processador. Não editar estes ficheiros em paralelo.
- Migrações existentes preservadas. As novas tabelas de safeguards ainda não tinham migration correspondente na revisão inicial; confirmar snapshot/migration e testes antes de declarar concluída essa etapa.

## Achados para fechar antes de ativar

1. **Erro de ligação não significa necessariamente que nada saiu.** Nos gateways uSendit e Mailgun, `HttpRequestError.ConnectionError` é classificado como `NotAttempted`. Um reset depois de enviar o corpo também pode ter esse tipo. Conservar `Unknown` quando não há prova de que o pedido não chegou; não devolver créditos automaticamente nesse caso. Testar ligação que recebe o pedido e fecha antes da resposta, além de recusa de ligação inicial.

2. **Ausência em GetPartnerEvents não é confirmação definitiva de não envio.** O adaptador converte uma lista vazia em `Rejected` e o processador devolve a reserva. A especificação fornecida, secção 7, avisa que o pedido continua a ser processado após timeout e exige determinar o resultado antes de repetir. Não documenta uma garantia de consistência imediata da pesquisa. Manter `Unknown` e créditos reservados quando não houver confirmação conclusiva; testar resposta vazia seguida de evento encontrado. A mesma consulta não deve ser reenviada.

3. **Cooldown e identidade do paciente.** O processador entrega `clientId: null` ao bloqueio persistente e reagenda uma recusa do cooldown por `MarkFailed`. O contrato em `SEGURANCA-COMUNICACOES.md` exige também identidade estável do cliente quando disponível e não reagendar automaticamente uma tentativa bloqueada. Resolver o PatientId pelo servidor e alinhar explicitamente esse comportamento antes de ativação.

4. **Orçamento não deve depender de preços presumidos.** Os valores 1/4 créditos por segmento são valores exemplificativos alteráveis na especificação, não preço garantido da conta. Exigir preço/limite confirmado para autorizar envio. A carteira interna não prova o saldo do fornecedor nem deve ser apresentada como saldo sincronizado.

Estes caminhos estão atualmente inacessíveis a envios reais devido às barreiras globais; são requisitos de preparação, não evidência de SMS enviados ou custos incorridos.

## Verificação independente nesta revisão

- Build da solução com artefactos isolados: 0 avisos, 0 erros.
- Domain.Tests: 70 aprovados.
- `CommunicationsArchitectureTests`, `CommunicationsModuleTests`, `OutboxCommunicationsTests`: 26 aprovados.
- Logs: `.local/communications-review-build.log`, `.local/communications-review-domain.log`, `.local/communications-review-unit.log`.
- Não repetida a suite de integração com PostgreSQL, Angular ou E2E nesta revisão. Os testes de gateways existentes usam handlers substitutos; não provam o comportamento do transporte real nem a API uSendit em sandbox.
