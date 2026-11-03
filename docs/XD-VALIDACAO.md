# Validacao da ligacao XD real

Atualização de segurança de 31/10/2026: as configurações XD passam a ser cifradas com as chaves de integração existentes, vinculadas à empresa e ao fornecedor (`gf:xd:v1:`). O Admin converte JSON antigo válido no arranque sem alterar o estado nem sobrescrever edições concorrentes. Atualizar primeiro API e depois Admin; preservar chaves e certificado Data Protection.

Clarificação posterior do utilizador ao Gemini: manter a compatibilidade com MariaDB local/LAN sem certificados. O adaptador e o teste do painel usam `SslMode=Preferred` por omissão; o adaptador preserva a opção explícita da connection string ou `XdOptions.SslMode`. Preferred tenta TLS, mas admite texto limpo e não prova a identidade do servidor: o risco CWE-319 não fica eliminado por esta escolha.

Antes da ligação remota VPS → XD (I10), configurar e validar a política de transporte desse percurso. `Required` exige cifra; `VerifyFull` exige também certificado de confiança e SAN correspondente ao Host. O certificado HTTPS do painel/Caddy não configura o MariaDB. O percurso de configuração pelo painel ainda não expõe uma escolha de SslMode por ligação; essa integração e o teste real continuam pendentes. Não declarar TLS obrigatório com o default atual.

## Contactos (R16, 03/11/2026)

**Leitura.** O telemóvel da ficha é o primeiro número móvel em `MobilePhone1`, `MobilePhone2`, `Phone1`, `Phone2`; nos dois últimos, só um móvel português reconhecível. O email é `ContactEmail` e depois `Email1`. `ContactPhone` e `customerscontacts` ficam de fora, por poderem ser de outra pessoa. Um número escrito só no 1.º «Telefones» não recebe SMS; a sincronização indica quantos clientes estão sem telemóvel.

**Primeira importação.** «Sincronizar XD» mostra primeiro o que vai acontecer, sem escrever nada, e a lista das fichas que só existem na aplicação. A importação automática de 15 em 15 minutos só começa depois de existir uma ficha ligada nessa ligação; uma ficha ligada à mão também a inicia.

**Sincronização de fichas ligadas.** Para cada campo, compara-se a ficha e o XD com o último valor sincronizado (`XdContactStates`, apagado com a ligação, também na anonimização). Só o XD mudou: atualiza a ficha. Só a ficha mudou: escreve no XD, se a escrita estiver ligada. Os dois mudaram: a receção escolhe, em «Contactos do XD por rever», na página Pacientes. O `SyncStamp` diz que a ficha foi gravada, não que campo mudou, por isso a «última alteração» não se aplica. Um campo vazio não apaga o outro lado.

**Escrita.** Desligada por omissão; liga-se por ligação no painel Admin (Integrações), e tem de voltar a ser marcada sempre que a ligação é guardada. Só `MobilePhone1` ou `ContactEmail`, mais o `SyncStamp`, de clientes ligados, e só se o XD ainda tiver o valor lido. Usar uma conta só com `GRANT SELECT ON xd.entities` e `GRANT UPDATE (MobilePhone1, ContactEmail, SyncStamp) ON xd.entities`, nunca `root`. O telemóvel só é escrito se for móvel e couber em 20 caracteres; um fixo já em `MobilePhone1` não é apagado, e a receção é avisada. A intenção é guardada antes de contactar o XD: depois de um timeout, o ciclo seguinte lê o XD antes de decidir, e nunca escreve às cegas. A auditoria regista o campo e a ficha, nunca o valor.

**Ficha aberta no XD.** Gravar uma ficha aberta repõe o valor antigo com um `SyncStamp` mais recente (provado a 01/11/2026). Isso aparece à receção como alteração desfeita, sem reescrever nem aceitar o valor antigo.

**Ao ligar a escrita pela primeira vez:** cada ficha ligada com telemóvel ou email e o XD vazio nesse campo é escrita no ciclo seguinte. Rever a pré-visualização antes de ligar.

**Testado:** regras, decisões e percurso completo em PostgreSQL, e o adaptador em MariaDB 11.4 descartável, com a conta limitada. **Por provar:** XD de demonstração e XD real, com o programa aberto e fechado; vários terminais e nuvem do XD (risco aceite pelo utilizador); o valor no XD aparecer no ecrã depois de reabrir o programa com esta escrita. **Limite:** os valores em `XdContactStates` não entram na exportação RGPD; são cópias do telemóvel e do email do próprio, mas um valor em conflito pode não estar na ficha.

## Anonimização

Anonimização (02/11/2026): o XD conserva os dados da pessoa, por isso `ErasedXdCustomers` regista a ligação e o identificador do cliente, sem nenhuma referência ao paciente. A importação automática ignora esses clientes, e importar ou associar à mão devolve 409. Limites: anonimizações anteriores a esta tabela não ficam registadas, porque a referência já tinha sido apagada; se a ficha tiver sido recriada, anonimizá-la de novo regista o cliente. Apagar e voltar a criar a ligação no painel muda o identificador da ligação e perde este registo. O registo é por cliente XD: a mesma pessoa noutro XD, nunca ligada à ficha anonimizada, não é detetada.

Estado em 2026-10-16: **autenticacao e leitura pelo adaptador real validadas**. Importacao pela API ainda por validar de ponta a ponta.

## Evidencia recolhida

- Configuracao lida de `C:\XDSoftware\cfg\xd.ini`, sem publicar a password.
- Servidor configurado: `localhost:3308`; base: `xd`.
- Ligacao TCP e protocolo MySQL respondem. O banner identifica MariaDB `10.11.7`.
- A password fornecida pelo utilizador permitiu autenticar. A tentativa anterior com as credenciais do INI falhava em GSSAPI/SSPI.
- Catalogo real confirmado: `0 = Cliente`, `1 = Fornecedor`.
- Existem 501 clientes ativos e 50 fornecedores ativos; nao existem clientes inativos nesta amostra.
- Todas as colunas necessarias ao adaptador existem e os tipos sao compativeis.
- Passaram nove verificacoes com o `XdReadAdapter` real: primeira pagina de 30 ativos; IDs unicos e ordenados; segunda pagina sem sobreposicao; consulta individual consistente; ID ausente devolve nulo; pesquisa por nome; entrada semelhante a SQL tratada como texto; percurso dos 501 clientes sem perdas ou duplicados; nomes e chaves preenchidos.
- O verificador terminou com codigo 0. O relatorio local contem apenas metadados, contagens e resultados, sem publicar dados pessoais.
- A traducao da falha de autenticacao para `XdUnavailableException` tambem foi observada anteriormente no adaptador.
- Nao foram executados comandos de escrita, alteradas contas, nem modificado o INI.

O teste usou a credencial administrativa num perfil privado em `.local/xd-access/probe-root.json`. Este perfil nao e carregado pela aplicacao nem incluido nos pacotes distribuidos. A password do INI nao foi alterada.

## Proximo passo

O SQL local `.local/xd-access/criar-conta-leitura.sql` continua por executar. Cria uma conta dedicada restrita a `localhost`, com autenticacao por password e permissao `SELECT` na base `xd`. Nao altera `root` nem dados funcionais. O SQL e a password gerada ficam fora do Git e dos pacotes distribuidos.

O perfil correspondente esta em `.local/xd-access/settings.json`. Ainda nao foi ativado na aplicacao. Usar o tipo confirmado `CustomerEntityType=0` quando configurar a ligacao definitiva e manter um `ConnectionId` estavel.

Falta validar:

1. Importacao e associacao pela API numa base GabineteFlow isolada, repeticao/duplicados e enriquecimento. A ligacao TCP ao PostgreSQL local na porta 55432 falhou nesta sessao.
2. Clientes inativos: nao existem nesta base; nao foram criados registos de teste no XD.
3. Indisponibilidade do XD atraves da API, preservando o acesso ao historico local.
4. Ligacao definitiva com conta dedicada de leitura e rota privada para a VPS.

Uma VPS nao consegue aceder ao `localhost` deste computador. A ligacao futura ao XD do gabinete requer uma rota privada, como VPN ou tunel SSH; a porta MariaDB nao deve ser publicada na Internet.

Referencia: [autenticacao GSSAPI do MariaDB](https://mariadb.com/docs/server/reference/plugins/authentication-plugins/authentication-plugin-gssapi).
