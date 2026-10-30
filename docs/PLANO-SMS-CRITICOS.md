# SMS prioritários — lembretes e aniversários

Pedido do utilizador em 29/10/2026: estas duas funções têm de funcionar de forma fiável. Este documento define o trabalho e a evidência em falta; não certifica envios em produção.

**Clarificação do utilizador: aniversários só para clientes XD, com data de nascimento proveniente do XD.** O XD é a fonte deste dado, em modo só de leitura. Não incluir pacientes sem ligação XD válida nem substituir o dado por uma data preenchida manualmente na app. Se a ligação/data estiver ausente ou inválida, não enviar; mostrar o motivo ao operador. A restrição aplica-se a aniversários e não altera a elegibilidade dos lembretes de consulta de 24h. Identificar o campo real e estender o contrato de leitura XD com testes antes de implementar a rotina; eventual cache local tem de manter origem e atualização do XD.

## Estado confirmado por leitura do código

- `CommunicationSettings.ReminderHoursBefore` inicia em 24. `AppointmentNotificationPlanner.AddReminder` calcula `StartsAt - ReminderHoursBefore`. A configuração permite outros valores: garantir 24 no produto/instalação alvo para satisfazer o requisito.
- Há interceptor de alterações da consulta, outbox persistente, processador, reservas de créditos, quotas, cooldown e reconciliação de resultados desconhecidos. O processador só arranca com modo de entrega configurado. Existirem estes componentes não prova que a instalação esteja configurada ou que o telemóvel receba SMS.
- Quando a consulta é criada depois da hora do lembrete, o planner atual salta esse lembrete. Decidir uma regra explícita para marcações com menos de 24h; nunca enviar lembrete depois do início.
- Não encontrado campo de data de nascimento no modelo atual nem rotina de aniversários. É trabalho por implementar: obter a data do cliente XD, estender o contrato de leitura/sincronização e testar a rotina. A ausência do campo local não implica criar um formulário de nascimento na app; a fonte é o XD.

## Trabalho dividido sem sobreposição

**Comportamento por defeito aprovado pelo utilizador:** incluir «SMS de aniversário — clientes XD» nos Automáticos, com a automação ativada por defeito e sem criação manual de campanhas. O processamento é diário e idempotente. O default não altera preferências/autorização de contacto dos clientes, não ignora dados XD em falta e não muda sozinho o gateway para Live. A interface deve distinguir automação ativada de envio operacional/configuração em falta. Implementação e testes deste default fazem parte do trabalho pendente.

1. Reservar responsáveis/ficheiros na coordenação. Backend: agendamento e modelo; integração: fornecedor/créditos; UI: configuração, preferências, saldo e estado compreensível; testes: percurso real com relógio controlado e fornecedor simulado antes de envio controlado.
2. Fechar contrato funcional: 24h exatas para consultas, regra abaixo de 24h, aniversários no fuso do gabinete, hora apropriada, 29/02 e deduplicação por organização/paciente/ano.
3. Validar reinícios e concorrência: várias instâncias não podem reclamar a mesma mensagem; sem envio duplicado após timeout; cancelamento/reagendamento retiram o plano antigo e enviam só o que ainda é válido.
4. Observar falhas: saldo insuficiente, fornecedor indisponível, remetente recusado, contacto inválido, autorização revogada e paciente inativo/anonimizado devem aparecer com estado/ação claros. Não adiar silenciosamente um lembrete para depois da consulta.
5. Verificar caminho real em sandbox. Só depois executar envio explicitamente autorizado para destinatário de teste confirmado, com registo do identificador do fornecedor e confirmação no telemóvel. Entrega final requer suporte do DR Forwarder/contrato do fornecedor; «Accepted» não é «Delivered».

## Utilizadores e créditos uSendit

### Modelo comercial confirmado

Guia v2.3.2 fornecido pelo utilizador e condições do teste registados em `USENDIT-SUBUTILIZADORES.md`. O guia esclarece que as credenciais são definidas manualmente no formulário de utilizador e que criação de subutilizadores/transferências se fazem no portal. A pendência já não é gerar uma API key: é configurar o Utilizador Básico e validar a autenticação, saldo e remetente desse utilizador na API real.

Um subutilizador por cliente/empresa, com X créditos que o administrador atribui conforme o pagamento desse cliente. A organização envia pelas credenciais do seu subutilizador e com o remetente configurado/autorizado na uSendit. Saldo insuficiente bloqueia os envios dessa organização e deve ser visível no produto; não consumir automaticamente o saldo principal. A recarga/transferência exige ação administrativa ou pagamento validado e referência idempotente para impedir crédito duplo. A conta principal é separada das credenciais de envio de cada cliente. Confirmar que as permissões desse tipo de utilizador não permitem comprar/transferir créditos ou consumir o saldo principal por outro percurso.

O nome visível no SMS é o remetente autorizado pelo fornecedor, não o username do subutilizador nem uma etiqueta livre que a app inventa. Guardar e validar a associação organização ↔ subutilizador ↔ remetente para impedir envio com a identidade de outro cliente. Se não existir operação API para criar subutilizadores/transferir saldo, admitir provisionamento administrativo na uSendit sem apresentar a automatização como implementada.

Objetivo clarificado pelo utilizador: utilizar um subutilizador da conta do seu patrão, com créditos que lhe sejam atribuídos, e apresentar o nome da empresa no remetente. Confirmar que esse subutilizador tem acesso API, saldo próprio e autorização para o remetente. Não presumir acesso ao saldo global da conta principal. Validar autenticação/saldo antes de qualquer envio controlado; criar/transferir créditos só por instrução concreta. A Sendit documenta remetentes alfanuméricos em https://sendit.pt/portfolio/send-bulk-sms-online/; a API pública autentica por utilizador e informa os créditos disponíveis em https://usendit.pt/apiusendit. Isso não prova os privilégios da conta concreta.

A captura mostra uma lista de créditos de utilizadores e ações de transferência. Não demonstra como se criam utilizadores ou se as operações estão disponíveis por API. O endpoint de página fornecido exige sessão e não foi possível inspecioná-lo através da ferramenta web.

A [documentação pública oficial](https://usendit.pt/apiusendit) lista `CreateAccount`, confirmação por código SMS, autenticação com saldo, compra de créditos e operações de envio/reconciliação. Não documenta nessa página a criação de subutilizadores ligados a uma conta principal nem transferência de créditos entre eles. É necessário confirmar contrato e permissões da conta com a documentação técnica/Sendit antes de automatizar. A descoberta pública Orbit não encontrou uma operação uSendit relevante; resultados de outros fornecedores não são prova de compatibilidade.

Implementação atual do projeto: conta única da plataforma, carteira/ledger por organização. O modelo pretendido foi entretanto confirmado acima: subutilizador por cliente/empresa, não por trabalhador. A migração para credenciais de envio por organização ainda requer implementação e validação. Saldo do fornecedor e carteira interna são conceitos diferentes e não podem ser somados ou apresentados como o mesmo saldo.

## Configuração no Painel Admin (Integrações & Gateways)

Instrução explícita do utilizador em 29/10/2026: a configuração do Gateway SMS (uSendit) deve ser feita diretamente no painel de administração (`/admin/integrations`), e não por edição manual de `.env` na VPS.

1. **Interface Admin (`/admin/integrations`):**
   - Adicionar aba e formulário **SMS · uSendit** ao lado do formulário existente de faturação XD.
   - Campos de configuração:
     - Credenciais da conta principal para gestão, separadas de `Username` e `Password` do subutilizador de envio de cada organização;
     - `SenderName` (Remetente por omissão, alfanumérico até 11 carateres);
     - `DeliveryMode` (`Sandbox` para testes, `Live` para produção);
     - `CreditsPerSegmentPortugal` e `CreditsPerSegmentInternational` (custo confirmado por segmento);
     - `Limits` (tetos diários de segurança de créditos por organização e global);
     - Botão de ação **«Testar Credenciais / Saldo»**: contacta o serviço uSendit e devolve o estado da conta e saldo atual antes de gravar.
2. **Persistência e Integração:**
   - Persistir a configuração protegida com âmbito explícito: plataforma para gestão, organização para credenciais/remetente de envio. Não gravar passwords em claro nem devolvê-las ao navegador.
   - O módulo `GabineteFlow.Communications` resolve as credenciais ativas para a organização da mensagem na base de dados, aplicando alterações sem reiniciar a VPS. Ausência de subutilizador/saldo não autoriza fallback para a conta principal. Eventual modo legado por `IConfiguration` exige configuração explícita, sem contornar o isolamento do novo modelo.

## Critério de fecho

Não marcar esta frente como concluída sem evidência separada de: contrato/configuração; testes persistentes e concorrentes; envio controlado aceite; recebimento no telemóvel; tratamento de falhas e créditos; aniversário sem duplicados. Até lá, reportar com precisão o que existe, foi testado e falta ativar. Nenhuma mensagem real ou operação financeira foi efetuada nesta investigação.
