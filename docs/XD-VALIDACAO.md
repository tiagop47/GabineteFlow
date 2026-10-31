# Validacao da ligacao XD real

Atualização de segurança de 31/10/2026: as configurações XD passam a ser cifradas com as chaves de integração existentes, vinculadas à empresa e ao fornecedor (`gf:xd:v1:`). O Admin converte JSON antigo válido no arranque sem alterar o estado nem sobrescrever edições concorrentes. Atualizar primeiro API e depois Admin; preservar chaves e certificado Data Protection.

Clarificação posterior do utilizador ao Gemini: manter a compatibilidade com MariaDB local/LAN sem certificados. O adaptador e o teste do painel usam `SslMode=Preferred` por omissão; o adaptador preserva a opção explícita da connection string ou `XdOptions.SslMode`. Preferred tenta TLS, mas admite texto limpo e não prova a identidade do servidor: o risco CWE-319 não fica eliminado por esta escolha.

Antes da ligação remota VPS → XD (I10), configurar e validar a política de transporte desse percurso. `Required` exige cifra; `VerifyFull` exige também certificado de confiança e SAN correspondente ao Host. O certificado HTTPS do painel/Caddy não configura o MariaDB. O percurso de configuração pelo painel ainda não expõe uma escolha de SslMode por ligação; essa integração e o teste real continuam pendentes. Não declarar TLS obrigatório com o default atual.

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
