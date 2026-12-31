# Integração e validação XD

XD é opcional; a aplicação funciona sem ele. A faturação pertence ao XD. A integração lê clientes, nascimento, artigos e totais documentais; a única escrita autorizada é telemóvel/email de clientes já ligados, com `SyncStamp`. Nunca criar/apagar clientes, alterar dados fiscais, stock ou artigos.

## Configuração e transporte

O Admin gere as ligações. API e Admin usam [chaves de integração partilhadas](USENDIT-SUBUTILIZADORES.md#configuração-no-admin-e-isolamento). Os timeouts de ligação e de comando do adaptador são de 3 segundos.

Uma ligação arquivada deixa de disponibilizar capacidades, leituras e escritas, mesmo quando conserva a associação ao gabinete. Importar ou associar pacientes pelo XD exige a licença `XdSync`. Se a licença for revogada, o detalhe da consulta pedido com `enrichXd=true` devolve o estado XD `NotAvailable`.

`SslMode=Preferred` é o default de compatibilidade local/LAN decidido pelo utilizador. Não garante cifra nem autentica o servidor. Antes de VPS → XD, configurar uma rota privada e provar o transporte: `Required` exige cifra; `VerifyFull` exige também confiança no certificado e nome correspondente. O certificado HTTPS do Caddy/Admin não configura MariaDB. A escolha de SslMode por ligação no painel e a aceitação remota continuam pendentes.

Uma VPS não acede ao `localhost` do computador da clínica. Usar ligação privada/túnel e nunca publicar MariaDB na Internet. A leitura usa conta dedicada; escrita, quando autorizada, exige a conta limitada descrita abaixo, nunca root.

Quem instancia `XdReadAdapter` fora da aplicação deve configurar em `XdOptions.ConnectionId`
o GUID que o adaptador usava antes da atualização, incluindo quando era derivado da ligação.
Antes de atualizar, confirme que as ligações XD e os respetivos registos associados
(referências, registos de eliminação e leases de sincronização) não têm GUIDs vazios.
Mantenha o mesmo GUID ao alterar os dados da ligação; gerar outro mudaria a identidade usada
pelos registos existentes. As ligações criadas no painel Admin já recebem um GUID explícito.

## Primeira ligação e leitura de contactos

- «Sincronizar XD» pré-visualiza o resultado e as fichas que só existem na aplicação. NIF correspondente liga a ficha; sem NIF, coincidência de telemóvel sugere revisão humana. Não fundir/apagar automaticamente nem criar clientes no XD.
- **Colisões de chaves e idempotência:** a comparação de `CustomerKey` ignora maiúsculas/minúsculas. Nunca se fabricam chaves artificiais para contornar colisões: se dois clientes XD partilharem o mesmo identificador ou a mesma chave, se a chave estiver vazia/inválida ou se já existir uma ligação para esse identificador/chave no gabinete, a sincronização em lote ignora esses registos e contabiliza-os em `NeedsReview` (e a camada de persistência ignora também colisões concorrentes sob `XdErasureLock`). Na importação manual (`POST /api/patients/import-from-xd`) e na associação manual (`PUT /api/patients/{id}/xd-reference`), um identificador ou chave já ligados a outra ficha (ou uma ficha já ligada a outro cliente XD) devolvem **409 Conflict**; repetir a mesma associação `(ligação, cliente XD, chave)` na mesma ficha é idempotente (204).
- A importação periódica, configurada por `Xd:CustomerImportMinutes` (15 por omissão), começa depois de existir uma ficha ligada àquela ligação. Uma ligação manual também a inicia. A pesquisa local não espera pelo XD nem escreve dados num GET.
- A base de dados exige uma chave de cliente XD única por gabinete e ligação, segundo `lower(CustomerKey)` do PostgreSQL. Colisões já existentes fazem a migração parar com um erro explícito, para revisão das associações pela equipa.
- Telemóvel: primeiro móvel utilizável em `MobilePhone1`, `MobilePhone2`, `Phone1`, `Phone2`; nos dois últimos, só um móvel português reconhecível. `ContactPhone` e `customerscontacts` ficam excluídos por poderem ser outra pessoa. Um número só no primeiro campo «Telefones» do XD não recebe SMS.
- Email: `ContactEmail`, depois `Email1`. Nascimento: `entities.DateOfBirth`; fichas ligadas não usam uma data local como alternativa ao XD indisponível.

## Sincronização e escrita limitada

`XdContactStates` guarda o último valor sincronizado de cada campo. Só o XD mudou: atualizar a ficha. Só a ficha mudou: escrever se a opção estiver ligada. Os dois mudaram: a receção decide em «Contactos do XD por rever». `SyncStamp` indica gravação da ficha, não qual campo mudou; não escolher às cegas pela última data. Um campo vazio não apaga o outro lado.

Na sincronização manual, a pré-visualização calcula as alterações previstas de contactos em cada direção, sem gravar na aplicação nem no XD. A confirmação envia o identificador opaco do plano. O servidor volta a calcular o plano sob o lease de sincronização e devolve `409 XdSyncPlanChanged` se a previsão mudar, mesmo quando as contagens coincidem. A interface apresenta o plano atualizado para nova confirmação. O resultado indica as alterações efetivamente aplicadas. A sincronização periódica segue as regras de reconciliação da ligação.

A escrita está desligada por omissão e tem de voltar a ser marcada quando se guarda a ligação. Só altera `MobilePhone1` ou `ContactEmail`, mais `SyncStamp`, se o XD ainda tiver o valor lido. A conta precisa de SELECT em `xd.entities` e UPDATE apenas nessas três colunas. Telemóvel tem de ser móvel e caber em 20 caracteres; email em 254. Um fixo em `MobilePhone1` e um valor preenchido em `ContactEmail` que não seja um único endereço válido são preservados. A receção pode rever esses casos.

A intenção é persistida antes do contacto XD. Depois de timeout, o ciclo seguinte lê o XD antes de decidir, sem reenvio cego. Auditoria regista campo/ficha, nunca o valor. Ao ligar escrita pela primeira vez, contactos locais com campo XD vazio podem ser escritos no ciclo seguinte; rever a pré-visualização antes.

Gravar uma ficha que estava aberta no XD pode repor o contacto antigo. Esse comportamento foi observado na demonstração: a aplicação deve assinalar a alteração desfeita, sem aceitar silenciosamente o valor antigo nem reescrever. Propagação para vários terminais/nuvem não foi provada; risco aceite no cenário atual, a rever antes de ativar em mais postos.

## Anonimização e exportação

Ficha anonimizada não lê nem escreve contactos externos. `ErasedXdCustomers` conserva ligação/identificador do cliente sem referência ao paciente; impede reimportação automática e devolve 409 na importação/associação manual. Anonimizações anteriores à tabela não podem ser reconstruídas a partir de referências já apagadas. Recriar a ligação muda o ID e perde essa supressão; outra identidade XD nunca ligada não é detetada automaticamente.

A exportação RGPD inclui os valores de `XdContactStates`, incluindo conflitos. Estado de contacto é apagado com a ligação e na anonimização; histórico operacional mantém-se conforme [ARQUITETURA.md](ARQUITETURA.md#conservação-e-auditoria).

## Evidência e limites

A filtragem de faturação na agenda usa documentos `FT`, `FR` ou `FS`. Ver [permissões](EQUIPA-E-AGENDA-API.md#permissões-por-funcionário) e [aceitação XD](ESTADO-PRODUTO.md).
