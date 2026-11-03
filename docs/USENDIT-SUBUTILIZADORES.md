# Contrato de subutilizadores uSendit — guia fornecido pelo utilizador

## Configuração no Admin e isolamento

Selecionar a empresa carrega a sua configuração. Para uma empresa já configurada, basta substituir username/password; remetente, modo e limites ficam preservados. A primeira configuração exige remetente autorizado e parâmetros da empresa. O teste AuthenticateUser mostra saldo sem enviar SMS. O binding HTTP POST foi confirmado na [descrição pública oficial](https://api.usendit.pt/v2/remoteusendit.asmx?op=AuthenticateUser), sem autenticar uma conta real.

A API resolve a conta por organização no planeamento, envio e reconciliação. Conta ausente/inválida adia mensagens já planeadas, sem fallback global ou para uma ligação antiga inválida. O modo SMS da empresa não ativa email. O saldo uSendit é a autoridade neste percurso: não exige atribuir também créditos na carteira interna do GabineteFlow. Mantém quotas, cooldown e proteção contra reenvios ambíguos. A primeira utilização desta versão requer reiniciar API/Admin; trocas posteriores de credenciais são lidas sem reiniciar.

AuthenticateUser não prova o tipo Básico nem a autorização do remetente. Antes de trocar a conta de uma empresa, reconciliar os envios Unknown na conta original. A prova real de receção fica no estado de aceitação, não é inferida do teste de credenciais.

**Cifragem implementada:** gravações uSendit no Admin cifram a configuração completa com ASP.NET Core Data Protection, vinculada à organização. A API e o Admin usam o mesmo diretório de chaves e uma aplicação de proteção dedicada, sem alterar as sessões. Ciphertext corrompido, chaves erradas ou outra organização impedem a leitura, sem fallback para a conta principal. O formulário continua sem devolver a password.

No arranque normal do Admin, o serviço de conversão cifra configurações JSON antigas válidas, incluindo ligações arquivadas. É idempotente, conserva estado/datas de verificação e não substitui uma edição concorrente. Configurações antigas malformadas são conservadas para diagnóstico sem registar o seu conteúdo. A conversão não altera preferências, modos de envio ou saldo, nem contacta o fornecedor.

Em desenvolvimento no repositório, ambos os processos usam `.local/integration-keys`; no Windows as chaves são protegidas por DPAPI do utilizador. Se `DataProtection:Path` estiver definido, o caminho por omissão passa a ser a sua subpasta `integrations`. Pode definir explicitamente `IntegrationSecrets:Path`, um caminho absoluto partilhado. Fora de desenvolvimento é obrigatório o certificado `DataProtection:CertificatePath`, com a password já usada pela instalação; não há fallback para chaves sem proteção. As chaves e o certificado têm de ser conservados nos backups/restauros. A VPS já inclui recursivamente `/data/keys` nos backups.

Para aplicar localmente: reiniciar primeiro a API e depois o Admin com esta versão; o Admin converte os registos antigos ao arrancar. Não misturar um Admin atualizado com uma API antiga durante a conversão. Nenhum processo do utilizador foi reiniciado por esta implementação e nenhuma credencial real foi introduzida.

Referência de implementação recebida em 29/10/2026, identificada como API v2.3.2. Não constitui prova de acesso/permissões/saldo da conta real; validar com documentação técnica do fornecedor e teste controlado. Nenhuma password, key ou contacto real deve ser acrescentado a este ficheiro.

## Provisionamento e isolamento

- Criar no portal um **Utilizador Básico** e definir username/password próprios. A captura do formulário tem **Gestor de Conta** por omissão; escolher explicitamente o tipo limitado adequado, sem reutilizar credenciais da conta principal.
- Associar remetente autorizado e atribuir X créditos no portal. Segundo o guia, a API v2.3.2 não disponibiliza criação de subutilizadores nem transferência de créditos; CreateAccount é uma conta independente.
- Autenticação determina de quem é o saldo debitado. O parâmetro sender é só o remetente e não escolhe a carteira do subutilizador. Nunca usar credenciais principais como fallback quando o cliente tem saldo insuficiente.
- Resolver por organização: username, password protegida e remetente exato (respeitar maiúsculas/minúsculas). O remetente tem de estar autorizado para o utilizador autenticado.

## Autenticação e saldo antes do teste

Operação informada: `AuthenticateUser(username, password)`, resultado `AuthenticateResultStatus`, `AuthenticateResultMessage`, `UserCredits`.

| Estado informado                  | Significado                  |
| --------------------------------- | ---------------------------- |
| SUCCESS / 0                       | Autenticado; ler UserCredits |
| USER_UNKNOWN / 1                  | Credenciais inválidas        |
| PENDING_SMS_CONFIRMATION_CODE / 2 | Confirmação pendente         |
| GENERIC_ERROR / 3                 | Falha do fornecedor          |

O binding HTTP POST de AuthenticateUser foi confirmado na descrição pública indicada acima. Usar esta operação para o teste de saldo, não GetPartnerEvents com um identificador inventado. Uma resposta HTTP 200 ou a presença de um elemento XML não comprova sucesso.

## Envio único

- Produção: `https://api.usendit.pt/v2/remoteusendit.asmx`.
- Sandbox: `https://apitest.usendit.pt/v2/remoteusendit.asmx`; segundo o guia, não entrega aos operadores/telemóveis. Não usar resultado sandbox como prova de receção.
- `SendMessage`: preferir HTTPS POST `application/x-www-form-urlencoded`; evitar GET, que expõe credenciais e destinatário em URLs/logs.
- Parâmetros: username/password do subutilizador, partnerEventId e partnerMsgId persistentes, timezone, sender, msisdn internacional só com dígitos (sem +/00), mobileOperator=-1, priority=0, expirationDatetime, messageText, scheduleDatetime, beginTime, endTime, workingDays=false, isFlash=false. Campos de agendamento podem ir vazios para envio imediato.
- Guia indica remetente alfanumérico até 11 caracteres, ou numérico até 16; msisdn até 15 dígitos. Confirmar tarifa efetiva; exemplos do guia indicam Portugal 1 crédito/segmento e internacional 4, sem substituir preço confirmado da conta.
- GSM7: 160 caracteres em um segmento/153 concatenado; UCS2: 70/67. Usar SmsCharCounter para cotejar o estimador quando necessário.
- Validar tanto ScheduleStatus como ScheduleMessageStatus. Guia: ScheduleStatus 5=INSUFFICIENT_CREDITS, 2=USER_UNKNOWN, 4=USER_NOT_ALLOWED; ScheduleMessageStatus 9=SENDER_NOT_ALLOWED e 8=SENDER_EXCEEDS_MAX_LENGTH. Interpretar os dois enums separadamente. Ler CreditsSpent, EventId e MsgGuid.
- Resultado ambíguo/timeout: reconciliar, sem repetir o envio cegamente.

## Critério do teste solicitado

Credenciais guardadas de forma protegida; subutilizador com saldo pequeno; remetente autorizado; destinatário próprio confirmado. Consultar saldo antes, enviar exatamente um SMS curto de um segmento, guardar identificadores sem PII e consultar saldo depois. Verificar débito apenas no subutilizador e confirmar receção/nome no telemóvel. Não ativar automáticos nem transferir créditos por este teste. Sem credenciais/destinatário, o teste real permanece pendente.
