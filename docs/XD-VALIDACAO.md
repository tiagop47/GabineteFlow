# Integração e validação XD

XD é opcional; a aplicação funciona sem ele. A faturação pertence ao XD. A integração lê clientes, nascimento, artigos e totais documentais; a única escrita autorizada é telemóvel/email de clientes já ligados, com `SyncStamp`. Nunca criar/apagar clientes, alterar dados fiscais, stock ou artigos.

## Configuração e transporte

Ligações geridas no Admin e cifradas com chaves de integração vinculadas à empresa/fornecedor. API e Admin partilham chaves/certificado; conservar nos backups. JSON antigo válido é convertido no arranque do Admin sem substituir edições concorrentes. Atualizar API antes do Admin; não misturar um Admin atualizado com API antiga durante a conversão.

`SslMode=Preferred` é o default de compatibilidade local/LAN decidido pelo utilizador. Não garante cifra nem autentica o servidor. Antes de VPS → XD, configurar uma rota privada e provar o transporte: `Required` exige cifra; `VerifyFull` exige também confiança no certificado e nome correspondente. O certificado HTTPS do Caddy/Admin não configura MariaDB. A escolha de SslMode por ligação no painel e a aceitação remota continuam pendentes.

Uma VPS não acede ao `localhost` do computador da clínica. Usar ligação privada/túnel e nunca publicar MariaDB na Internet. A leitura usa conta dedicada; escrita, quando autorizada, exige a conta limitada descrita abaixo, nunca root.

## Primeira ligação e leitura de contactos

- «Sincronizar XD» pré-visualiza o resultado e as fichas que só existem na aplicação. NIF correspondente liga a ficha; sem NIF, coincidência de telemóvel sugere revisão humana. Não fundir/apagar automaticamente nem criar clientes no XD.
- A importação periódica, de cerca de 15 em 15 minutos, começa depois de existir uma ficha ligada àquela ligação. Uma ligação manual também a inicia. A pesquisa local não espera pelo XD nem escreve dados num GET.
- Telemóvel: primeiro móvel utilizável em `MobilePhone1`, `MobilePhone2`, `Phone1`, `Phone2`; nos dois últimos, só um móvel português reconhecível. `ContactPhone` e `customerscontacts` ficam excluídos por poderem ser outra pessoa. Um número só no primeiro campo «Telefones» do XD não recebe SMS.
- Email: `ContactEmail`, depois `Email1`. Nascimento: `entities.DateOfBirth`; fichas ligadas não usam uma data local como alternativa ao XD indisponível.

## Sincronização e escrita limitada

`XdContactStates` guarda o último valor sincronizado de cada campo. Só o XD mudou: atualizar a ficha. Só a ficha mudou: escrever se a opção estiver ligada. Os dois mudaram: a receção decide em «Contactos do XD por rever». `SyncStamp` indica gravação da ficha, não qual campo mudou; não escolher às cegas pela última data. Um campo vazio não apaga o outro lado.

A escrita está desligada por omissão e tem de voltar a ser marcada quando se guarda a ligação. Só altera `MobilePhone1` ou `ContactEmail`, mais `SyncStamp`, se o XD ainda tiver o valor lido. A conta precisa de SELECT em `xd.entities` e UPDATE apenas nessas três colunas. Telemóvel tem de ser móvel e caber em 20 caracteres; email em 255. Não cortar valores nem apagar um fixo já existente em MobilePhone1: avisar a receção.

A intenção é persistida antes do contacto XD. Depois de timeout, o ciclo seguinte lê o XD antes de decidir, sem reenvio cego. Auditoria regista campo/ficha, nunca o valor. Ao ligar escrita pela primeira vez, contactos locais com campo XD vazio podem ser escritos no ciclo seguinte; rever a pré-visualização antes.

Gravar uma ficha que estava aberta no XD pode repor o contacto antigo. Esse comportamento foi observado na demonstração: a aplicação deve assinalar a alteração desfeita, sem aceitar silenciosamente o valor antigo nem reescrever. Propagação para vários terminais/nuvem não foi provada; risco aceite no cenário atual, a rever antes de ativar em mais postos.

## Anonimização e exportação

Ficha anonimizada não lê nem escreve contactos externos. `ErasedXdCustomers` conserva ligação/identificador do cliente sem referência ao paciente; impede reimportação automática e devolve 409 na importação/associação manual. Anonimizações anteriores à tabela não podem ser reconstruídas a partir de referências já apagadas. Recriar a ligação muda o ID e perde essa supressão; outra identidade XD nunca ligada não é detetada automaticamente.

A exportação RGPD inclui os valores de `XdContactStates`, incluindo conflitos. Estado de contacto é apagado com a ligação e na anonimização; histórico operacional mantém-se conforme [ARQUITETURA.md](ARQUITETURA.md#conservação-e-auditoria).

## Evidência e limites

Leitura pelo adaptador e nomes dos campos foram verificados na base de demonstração; leitura/escrita limitada, regras e conflitos têm testes PostgreSQL e MariaDB 10.11 isolados. Isto não prova o percurso da versão atual no programa XD real.

Falta provar com XD aberto/fechado, conta final limitada, rede da instalação e apresentação dos novos valores ao reabrir a ficha. Falha inicial do importador e condição de primeira ligação precisam de ensaios próprios. Pendências únicas em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
