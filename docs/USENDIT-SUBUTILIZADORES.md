# Contrato de subutilizadores uSendit — guia fornecido pelo utilizador

## Configuração no Admin e isolamento

**Admin → Integrações → uSendit** abre a configuração da empresa da instalação. `AuthenticateUser` verifica autenticação e saldo sem enviar SMS e usa o binding HTTP POST da [descrição oficial](https://api.usendit.pt/v2/remoteusendit.asmx?op=AuthenticateUser). Ver [configuração e ensaio](SMS-ATIVACAO.md).

A API resolve a conta guardada por organização no planeamento, envio e reconciliação. Alterações de credenciais são lidas sem reiniciar. Quando a conta fica indisponível ou inválida, o processador adia as mensagens já planeadas, sem fallback global ou para a conta principal. Para conta inválida ou exceções na leitura, ver [planeamento e estados](COMUNICACOES.md#planeamento-e-estados).

`AuthenticateUser` não prova o tipo Básico nem a autorização do remetente. O Admin bloqueia a alteração do utilizador ou modo, a substituição e o arquivo da ligação enquanto a empresa tiver SMS em processamento (`Processing`) ou com resultado por confirmar (`Unknown`). Aguarde o processamento e reconcilie os envios na conta original. A palavra-passe pode ser atualizada para o mesmo utilizador e ambiente. O Admin não conserva credenciais de contas anteriores para reconciliação.

O Admin cifra a configuração uSendit completa com ASP.NET Core Data Protection vinculada à organização. Chaves incompatíveis, conteúdo corrompido ou outra organização impedem a leitura. A password fica fora da resposta do formulário.

No arranque, o Admin converte configurações JSON antigas válidas, incluindo arquivadas, preservando o estado e edições concorrentes. Configurações malformadas ficam disponíveis para diagnóstico sem registar o conteúdo.

Em desenvolvimento no repositório, ambos os processos usam `.local/integration-keys`; no Windows as chaves são protegidas por DPAPI do utilizador. Se `DataProtection:Path` estiver definido, o caminho por omissão passa a ser a sua subpasta `integrations`. Pode definir explicitamente `IntegrationSecrets:Path`, um caminho absoluto partilhado. Fora de desenvolvimento é obrigatório o certificado `DataProtection:CertificatePath`, com a password já usada pela instalação; não há fallback para chaves sem proteção. As chaves e o certificado têm de ser conservados nos backups/restauros. A VPS já inclui recursivamente `/data/keys` nos backups.

O guia recebido descreve a API v2.3.2. A prova da conta real está em [SMS-ATIVACAO.md](SMS-ATIVACAO.md).

## Provisionamento e isolamento

- Criar no portal um **Utilizador Básico** e definir username/password próprios. A captura do formulário tem **Gestor de Conta** por omissão; escolher explicitamente o tipo limitado adequado, sem reutilizar credenciais da conta principal.
- Associar remetente autorizado e atribuir X créditos no portal. Segundo o guia, a API v2.3.2 não disponibiliza criação de subutilizadores nem transferência de créditos; CreateAccount é uma conta independente.
- O utilizador autenticado determina a conta debitada. `sender` identifica o remetente.
- Resolver por organização: username, password protegida e remetente exato (respeitar maiúsculas/minúsculas). O remetente tem de estar autorizado para o utilizador autenticado.

## Autenticação e saldo antes do teste

Operação informada: `AuthenticateUser(username, password)`, resultado `AuthenticateResultStatus`, `AuthenticateResultMessage`, `UserCredits`.

| Estado informado                  | Significado                  |
| --------------------------------- | ---------------------------- |
| SUCCESS / 0                       | Autenticado; ler UserCredits |
| USER_UNKNOWN / 1                  | Credenciais inválidas        |
| PENDING_SMS_CONFIRMATION_CODE / 2 | Confirmação pendente         |
| GENERIC_ERROR / 3                 | Falha do fornecedor          |

Uma resposta HTTP 200 ou um elemento XML isolado não comprova sucesso. Usar `AuthenticateUser` para verificar saldo.

## Envio único

- Produção: `https://api.usendit.pt/v2/remoteusendit.asmx`.
- Sandbox: `https://apitest.usendit.pt/v2/remoteusendit.asmx`; segundo o guia, não entrega aos operadores/telemóveis. Não usar resultado sandbox como prova de receção.
- `SendMessage`: preferir HTTPS POST `application/x-www-form-urlencoded`; evitar GET, que expõe credenciais e destinatário em URLs/logs.
- Parâmetros: username/password do subutilizador, partnerEventId e partnerMsgId persistentes, timezone, sender, msisdn internacional só com dígitos (sem +/00), mobileOperator=-1, priority=0, expirationDatetime, messageText, scheduleDatetime, beginTime, endTime, workingDays=false, isFlash=false. Campos de agendamento podem ir vazios para envio imediato.
- Guia indica remetente alfanumérico até 11 caracteres, ou numérico até 16; msisdn até 15 dígitos. Confirmar tarifa efetiva; exemplos do guia indicam Portugal 1 crédito/segmento e internacional 4, sem substituir preço confirmado da conta.
- GSM-7: 160 caracteres no primeiro caso e 153 por segmento numa mensagem concatenada. UCS-2: 70 e 67. A operação uSendit `SmsCharCounter` permite cotejar o estimador local.
- Validar tanto ScheduleStatus como ScheduleMessageStatus. Guia: ScheduleStatus 5=INSUFFICIENT_CREDITS, 2=USER_UNKNOWN, 4=USER_NOT_ALLOWED; ScheduleMessageStatus 9=SENDER_NOT_ALLOWED e 8=SENDER_EXCEEDS_MAX_LENGTH. Interpretar os dois enums separadamente. Ler CreditsSpent, EventId e MsgGuid.
- Para timeout e reconciliação, seguir as [regras de produto](SMS-REGRAS-PRODUTO.md#conta-saldo-e-segurança).
