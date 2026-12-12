# SMS — regras de produto

Decisões vigentes do utilizador. Configuração e prova de entrega em [SMS-ATIVACAO.md](SMS-ATIVACAO.md); implementação em [COMUNICACOES.md](COMUNICACOES.md); conta/protocolo em [USENDIT-SUBUTILIZADORES.md](USENDIT-SUBUTILIZADORES.md).

## Automações obrigatórias

- Lembrete **24 horas antes** da consulta para pacientes com telemóvel, exceto recusas. Consulta marcada a menos de 24 horas recebe só a confirmação, sem lembrete separado.
- Aniversário às **12:00 no fuso do gabinete**, no próprio dia, mesmo dentro do silêncio para campanhas; 29/02 envia a 28/02 em anos comuns. Um SMS por empresa/paciente/ano, mesmo com vários gabinetes. Reiniciar não duplica; recuperar uma indisponibilidade só permite envio no próprio dia.
- Uma correção da data para um dia posterior no mesmo ano permite reagendar o aniversário falhado com prova gravada de que a submissão ainda não tinha começado. Aplicam-se as verificações de envio e a [proteção da carteira legada](COMUNICACOES.md#aniversários).
- Antes de ter XD, a data pode ser preenchida na ficha. Com ligação válida ao XD, prevalece a data XD; a data local não substitui uma data XD ausente ou indisponível. Sem data válida, não enviar.
- Sem registo de preferências, lembretes e aniversários são permitidos por decisão do utilizador; um valor falso num registo existente é recusa e nunca é ultrapassado. O aniversário tem opção própria na ficha («Permitir SMS de aniversário», ativa por omissão), independente do consentimento para campanhas: guardar a ficha sem esse consentimento não o desliga, e um pedido que omita a opção conserva o valor anterior. Campanhas promocionais mantêm exigência própria de consentimento. Pacientes inativos/anonimizados não recebem.
- Os dados inseridos num SMS (nome, gabinete, profissional, serviço) perdem os acentos fora do GSM-7 (ã, ç, õ, á…) para não passar a mensagem a UCS-2, que custa o dobro; o texto escrito no modelo fica como o gabinete o escreveu. O aniversário usa o primeiro nome.
- Limite diário atingido adia a mensagem para o dia UTC seguinte, nunca fora das 08:00–21:00 locais do gabinete. Resposta HTTP 429/401/403 do fornecedor não é falha definitiva (nada foi agendado; nova tentativa com intervalo crescente); 408 e 5xx ficam por reconciliar, sem reenvio.
- Revalidar o contacto atual, horário/estado da consulta, preferências, atividade, licença e configuração antes de enviar. Reagendamentos/cancelamentos retiram mensagens antigas que ainda possam ser impedidas.
- Escolher «Não enviar» numa automação de consultas impede o envio de mensagens pendentes que ainda não tenham chegado ao ponto de submissão; trocar para outro modelo mantém o envio dos lembretes já planeados enquanto o modelo anterior permanecer ativo. A opção de aniversário é independente.
- A automação de aniversário aparece ativa por defeito; isso não configura o gateway nem autoriza testes em pacientes reais.

## Conta, saldo e segurança

- Um subutilizador uSendit **Utilizador Básico por empresa**, com remetente autorizado e créditos atribuídos no portal. Não confundir remetente com conta nem API key com username/password.
- Configurar credenciais, remetente, preços, limites e modo Off/Sandbox/Live em **Admin → Integrações**. Trocar só as credenciais deve preservar os outros parâmetros. `AuthenticateUser` verifica autenticação e saldo sem enviar. As [divergências do Admin](ESTADO-PRODUTO.md) têm correção pendente.
- O Admin aceita tarifas inteiras de 1 a 1000 créditos por segmento. Um custo fora da gama inteira representável é recusado antes de reservar quota ou créditos.
- O saldo real do subutilizador é a autoridade no percurso atual. Não exigir duplicação numa carteira interna nem recorrer à conta/saldo principal quando acaba, não pode ser lido ou a configuração falha.
- Saldo esgotado torna a mensagem falhada, sem nova tentativa; a receção vê a falha para contactar à mão. Avisar antes de esgotar, com limiar configurável, saldo real, data da leitura e aviso persistente, sem SMS de alerta nem notificações repetidas em ciclo. Saldo desconhecido não é zero; créditos não são quantidade garantida de mensagens.
- Em Comunicações, o saldo da conta guardada é atualizado ao abrir a página quando a última tentativa tem pelo menos dois minutos. Também pode ser atualizado pelo botão «Atualizar saldo». Após um lote com SMS aceites, fica agendada uma leitura em segundo plano. Todas as origens partilham uma só leitura em curso por empresa e o intervalo mínimo de dois minutos entre tentativas da mesma revisão. Uma troca de conta começa sem saldo conhecido. Uma falha conserva o último valor dessa revisão e indica quando foi lido.
- Não comprar/transferir créditos nem criar contas reais automaticamente sem instrução concreta. O contrato recebido não prova acesso ou permissões da conta real.
- **Timeout com possível aceitação fica desconhecido:** nunca reenviar às cegas. Conciliar por identificador persistente; se não houver prova, manter por reconciliar/revisão.
- **SMS desconhecido que bloqueia a troca de conta** (por exemplo, após restauro): em **Admin → Integrações → uSendit**, «Encerrar sem reenvio» fecha os SMS com resultado desconhecido da empresa, com confirmação e auditoria (`Integration.SmsClosedWithoutResend`: operador, hora, identificadores). Continuam «resultado desconhecido» (nunca entregue nem falhado), com o mesmo identificador, e não voltam a ser enviados nem reconciliados; deixam de bloquear a substituição. Passado o prazo de retenção da outbox, o contacto, o nome, o texto e o erro são apagados; a linha e os identificadores ficam. Só o operador o decide, depois de verificar no portal uSendit; SMS em processamento continuam a bloquear.
- Reverter para uma revisão anterior a `SmsOperatorDisposition` exige reconciliar primeiro todos os SMS encerrados pelo operador; o downgrade é recusado enquanto existir `OperatorClosedAt`. Reverter para antes de `BirthdaySubmissionEvidence` é recusado enquanto um aniversário com submissão anterior (pendente, em processamento ou falhado reagendável) pudesse voltar a ser enviado. A auditoria guarda todos os identificadores em blocos de 20, ligados pelo mesmo identificador de decisão, na transação do fecho. A confirmação no servidor abrange a empresa e o conjunto exato revisto; alterações exigem nova confirmação.
- A resposta de agendamento só confirma aceitação com estado explícito da mensagem. Estados em falta ou desconhecidos ficam para reconciliação com um código interno fixo.
- Cifrar a configuração por empresa e preservar chaves dedicadas e certificado nos backups. Só substituir chaves/certificado com migração. Falha de leitura impede o fallback para configuração antiga/global. Ver [proteção e restauro](USENDIT-SUBUTILIZADORES.md#configuração-no-admin-e-isolamento).
- Nunca registar contactos, credenciais, NIF, conteúdo clínico ou passwords em logs/Git. Preservar recusas e as autorizações do backend.

## Aceitação e testes

Nunca enviar testes a pacientes reais. Um envio Live controlado exige autorização explícita e destinatário próprio de teste. Não declarar pronto apenas por existirem classes/testes: provar agendamento persistente, recuperação após reinício, reagendamento/cancelamento, ausência de duplicados, saldo/créditos, timeout e aceitação/receção no fornecedor.

«Planeado», «aceite pelo fornecedor» e «entregue» são estados diferentes. A prova real e a confirmação da base legal antes de abrir a todos continuam registadas em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
