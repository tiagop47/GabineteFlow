# GabineteFlow numa VPS

O utilizador abre apenas um endereco HTTPS no navegador, em Windows, macOS ou telemovel. O servidor executa a interface Angular e a API ASP.NET Core em modo Production, PostgreSQL e Caddy. Nao e necessario instalar .NET ou Node.js na VPS: a compilacao ocorre em Docker.

## Instalar

Use uma VPS Ubuntu 24.04 LTS ou Debian 12/13 com acesso root/sudo e systemd. Como ponto de partida para compilar no proprio servidor: 2 vCPU, 4 GB de RAM e 20 GB livres; a necessidade real depende dos dados e da utilizacao. Aponte o registo DNS A do dominio para a VPS e, se existir um AAAA, confirme que o IPv6 tambem chega ao servidor. Permita entrada TCP 80/443 e conserve o acesso SSH; UDP 443 e opcional para HTTP/3. As portas devem estar livres.

Aponte o DNS **antes** de instalar: a Let's Encrypt valida o dominio no momento da instalacao. Depois, copie o projeto para uma pasta permanente, por exemplo `/opt/gabineteflow`, e execute:

```bash
cd /opt/gabineteflow
sudo bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

Antes de instalar o Docker ou criar o `.env`, o instalador verifica o DNS, as portas 80/443, a memoria, o disco e o systemd, e lista tudo o que tiver de ser corrigido. Se o registo DNS nao corresponder a um endereco desta maquina, consulta `api.ipify.org` para saber o IP publico. Com um proxy como a Cloudflare, acrescente `--sem-verificar-dns`.

### Testar numa VM, sem dominio publico

`sudo bash deploy/vps/instalar.sh --teste` instala com o nome `gabineteflow.home.arpa` (ou outro `.home.arpa`, `.internal` ou `.test` indicado a seguir) e um certificado interno do Caddy. Acrescente ao ficheiro `hosts` do seu computador a linha indicada no fim da instalacao e aceite o aviso do navegador. Este modo nao prova a emissao de certificados publicos e nao deve receber dados reais.

Na primeira instalacao o instalador pede a password do utilizador `admin` (5+ caracteres, com uma maiuscula e 3 numeros, sem espacos nem plicas); carregar Enter gera uma aleatoria. Sem terminal interativo (por exemplo, num script), indique-a no comando, sabendo que fica no historico da shell:

```bash
sudo ADMIN_USERNAME=admin ADMIN_PASSWORD='Admin123' bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

O instalador instala Docker pelo repositorio oficial quando necessario, compila a aplicacao, gera configuracao e credenciais, aplica migrations, cria o primeiro admin apenas se nao existem utilizadores, inicia os servicos e verifica HTTPS. A password inicial aparece no final da primeira instalacao. A configuracao fica em `deploy/vps/.env`, legivel apenas por root. Se uma instalacao for interrompida depois de criar o ficheiro, as credenciais continuam la; para consultar apenas a conta inicial:

```bash
sudo sed -n '/^ADMIN_USERNAME=/p; /^ADMIN_PASSWORD=/p' deploy/vps/.env
```

Estes valores sao para a criacao inicial; nao substituem uma password alterada posteriormente. Nao copie o `.env` de desenvolvimento para a VPS. A instalacao cria uma base nova; nao transfere os pacientes, marcacoes ou conta admin do computador local.

## Contas PostgreSQL

A API em execucao liga com `gabineteflow_app`, uma conta sem permissoes de schema e sujeita a row-level security: cada pedido so ve linhas da organizacao autenticada, mesmo que uma consulta da aplicacao se esqueca de filtrar. As migrations, a criacao do primeiro admin e o backup usam o proprietario `gabineteflow` (`POSTGRES_PASSWORD`). O instalador gera `APP_DB_PASSWORD` no `.env` (tambem em instalacoes antigas, uma unica vez) e executa `permissoes-runtime.sh` depois de cada migration. Esse script e idempotente: volte a executa-lo depois de um restauro.

Esta instalacao e de gabinete unico (`Tenancy__Enabled=false` no Compose); o modo multiempresa exige provisionamento administrativo separado.

## Atualizar e operar

O pipeline também pode publicar uma revisão Git exata, com verificação estrita da chave SSH e confirmação da versão HTTP. Requer o secret `VPS_KNOWN_HOSTS`, além das credenciais de publicação existentes. Consulte [contratos e operação da revisão](../../docs/CONTRATOS-REVISAO-2026-10-19.md) para os requisitos, a migration e o procedimento.

Para aplicar patches numa instalação existente com checkout Git, obtenha a nova revisão e execute o atualizador dedicado:

```bash
cd /opt/gabineteflow
git pull --ff-only
sudo bash deploy/vps/atualizar.sh
```

O atualizador conserva PostgreSQL, proxy, volumes, configuração, certificados, contas e dados. Compila primeiro com o serviço atual ligado, verifica as migrations e cria um backup validado. Sem migrations, substitui apenas a aplicação, com uma interrupção breve durante o arranque. Com migrations, pausa a aplicação e o agente de backup, faz uma segunda cópia com as últimas gravações, aplica as alterações e valida a nova aplicação. O comando não reinstala o sistema nem executa o provisionamento de contas. Use `instalar.sh` na primeira instalação.

Para aceitar apenas patches que não precisam de migrations, use `sudo bash deploy/vps/atualizar.sh --sem-migracoes`: se houver alterações de esquema pendentes, recusa a atualização e mantém a versão atual ligada. O atualizador também recusa código com migrations desconhecidas perante uma base de dados mais recente.

Uma VPS com uma só instância não garante interrupção zero: o tempo depende do arranque, do backup final e das migrations. Para eliminar a pausa em atualizações compatíveis são necessárias duas instâncias e troca de tráfego, além de migrations compatíveis com ambas as versões.

Se falhar antes de iniciar migrations, o script mantém ou repõe a imagem anterior sem restaurar a base de dados, preservando as gravações recentes. Depois de iniciar migrations, não tenta um downgrade automático que possa ser incompatível: conserva os dados e backups para diagnóstico. O resultado e a etapa ficam em `deploy/vps/.local/updates/`. Uma falha de migração pode exigir intervenção para retomar a aplicação.

Para publicações pelo pipeline, `publicar.sh` usa o mesmo atualizador sobre uma release isolada. Nas releases, `.release-revision` identifica a versão sem depender de um checkout Git. Os ficheiros de configuração e backups são os mesmos da instalação original. Mudanças ao proxy, PostgreSQL ou infraestrutura exigem um procedimento próprio; este comando atualiza os serviços da aplicação.

```bash
cd deploy/vps
sudo docker compose ps
sudo docker compose logs --tail 100 app proxy
sudo docker compose restart app
```

Os contentores regressam apos reiniciar a VPS. Apenas Caddy publica portas na Internet; a API fica na rede Docker e PostgreSQL disponibiliza a porta `55432` exclusivamente no localhost da VPS, para administracao por SSH. A API aceita os cabecalhos HTTPS/IP apenas do IP fixo do proxy, para conservar cookies seguros, redirecionamentos e limite de login por cliente. A rede usa `172.30.74.0/24`: se colidir com uma rede existente, ajuste o subnet, ip_range, IP do proxy e `Proxy__KnownProxies__0` no Compose antes de instalar.

## Saúde, retenção e alertas

- `app` tem healthcheck interno em `/health/internal-ready` (API a responder e PostgreSQL acessível); `docker compose ps` mostra `unhealthy` e o `proxy` só arranca com a app pronta. O Docker não reinicia sozinho um contentor `unhealthy`: ver `docker compose logs app`.
- A API apaga em lotes, de 6 em 6 horas, chaves de idempotência com mais de 30 dias e mensagens do outbox entregues/falhadas com mais de 180 dias. A auditoria é mantida para sempre. Variáveis: `Retention__IdempotencyDays`, `Retention__OutboxDays`, `Retention__AuditDays` (0 = manter), `Retention__IntervalHours`, `Retention__Enabled`.
- O painel Admin mostra em todas as páginas «Requer atenção» quando o agente de backup não dá sinal, quando não há cópia fora da VPS há mais de 36 h ou quando houve erros da aplicação nas últimas 24 h. O espaço em disco da VPS não é medido pelo painel (corre no computador, pelo túnel): `df -h` na VPS.

## Comunicações (SMS/email)

Os envios ligam-se por configuração (guia completo em `docs/COMUNICACOES.md`, «Ligar SMS e email»): `Communications__Delivery__Mode=Sandbox` (teste) ou `Live`, mais, no `.env`/`environment` da app: `USendit__Username`, `USendit__Password`, `USendit__Endpoint` (por omissão o sandbox `https://apitest.usendit.pt/v2/remoteusendit.asmx`), `Mailgun__ApiKey`, `Mailgun__Domain`, `Communications__RecipientHashKey` (segredo estável, 32+ caracteres), `USendit__CreditsPerSegmentPortugal` e `USendit__CreditsPerSegmentInternational` (preço confirmado da conta; sem eles nenhum SMS sai) e os destinatários de teste `Communications__AllowedRecipients__0`, `__1`… (por omissão só estes recebem; abrir a todos exige `Communications__RestrictRecipients=false`). Limites diários **obrigatórios** (ausentes valem 0 e nada sai) e bloqueio por falhas do fornecedor: `Communications__Limits__*`, ver `docs/COMUNICACOES.md`. Nesta instalação de gabinete único a conta uSendit é a destas variáveis e pertence ao gabinete: o saldo é o da própria conta uSendit, sem carteira interna (em multiempresa cada empresa usa a conta configurada no painel Admin, em **Integrações**). As tabelas de comunicações ficam na mesma base, no esquema `communications`; `permissoes-runtime.sh` dá-lhe as permissões de runtime (execute-o depois das migrations, como sempre).

As variáveis já estão ligadas no Compose. Referência: [`comunicacoes.env.example`](comunicacoes.env.example).
Acrescentar entradas em falta, conservando a RecipientHashKey. Verificação sem envio:
`docker compose run --rm --no-deps app --check-communications` (ou `--check-sms`/`--check-email`).
Para email, preencher `Mailgun__WebhookSigningKey` e registar Delivered e Permanent failure
em `https://<DOMAIN>/webhooks/communications/mailgun`. Aplicar a migration
`CommunicationDeliveryReports` e `permissoes-runtime.sh` antes de recriar a API.
Alterações ao `.env` exigem recriação, não apenas `restart`.
SMS envia e reconcilia aceitação; DR Forwarder ainda exige o contrato da Sendit.

## Configurar ou trocar o IP do XD (noutra VPS ou servidor)

Se a base de dados do XD estiver noutro servidor, VPS ou computador do cliente com MariaDB/MySQL, pode definir ou alterar o IP em segundos:

### Opção 1: Via script interativo (Recomendado)

```bash
cd deploy/vps
sudo bash configurar-xd.sh
```

Ou diretamente numa única linha:
```bash
sudo bash deploy/vps/configurar-xd.sh <IP_OU_HOST> [PORTA] [UTILIZADOR] [PASSWORD] [BASE_DADOS]
# Exemplo:
sudo bash deploy/vps/configurar-xd.sh 203.0.113.10 3308 leitura_gabinete Segredo123! xd
```

O script testa a ligação TCP de rede, atualiza o `.env` e reinicia o contentor da aplicação automaticamente. Para desativar a integração: `sudo bash deploy/vps/configurar-xd.sh --desativar`.

### Opção 2: Manualmente via `.env`

Adicione ou altere as seguintes linhas em `deploy/vps/.env`:
```bash
XD_HOST=203.0.113.10
XD_PORT=3308
XD_DATABASE=xd
XD_USER=leitura_gabinete
XD_PASSWORD=Segredo123!
```

Depois aplique a alteração reiniciando o serviço:
```bash
sudo docker compose -f deploy/vps/compose.yaml restart app
```

## Aceder pelo DBeaver a partir do computador

Use o tunel SSH incorporado do DBeaver. Nao abra as portas PostgreSQL no firewall da VPS nem no painel do fornecedor. O Compose publica `127.0.0.1:55432`, acessivel na VPS e atraves do tunel, sem publicar a base de dados no IP publico.

Crie uma ligacao PostgreSQL no DBeaver, por campos de host/porta:

| Separador | Campo | Valor |
|---|---|---|
| Principal | Host | `127.0.0.1` |
| Principal | Porta | `55432` |
| Principal | Base de dados | `gabineteflow` |
| Principal | Utilizador | `gabineteflow` |
| Principal | Password | Valor `POSTGRES_PASSWORD` do `.env` da VPS |
| SSH | Usar tunel SSH | Ativado |
| SSH | Host | IP ou dominio da VPS |
| SSH | Porta | Porta SSH da VPS, normalmente `22` |
| SSH | Utilizador | A sua conta SSH da VPS |
| SSH | Autenticacao | A sua chave privada SSH, ou agente SSH |

A password PostgreSQL da VPS e gerada na instalacao e e diferente da password de login `admin` da aplicacao. Para a consultar no servidor:

```bash
sudo sed -n '/^POSTGRES_PASSWORD=/p' deploy/vps/.env
```

Teste o tunel e depois a ligacao no DBeaver. Se a porta local da VPS estiver ocupada, defina `POSTGRES_LOCAL_PORT=55433` no `.env`, execute novamente o instalador e use essa porta no separador Principal. Conserve a validacao da identidade SSH do servidor. A conta `gabineteflow` indicada acima e o proprietario, com permissoes administrativas e sem row-level security; para investigacoes, prefira consultas de leitura e faca backup antes de correcoes.

Referencias: [tunel SSH no DBeaver](https://github.com/dbeaver/dbeaver/wiki/SSH-Configuration) e [publicacao de portas apenas em localhost no Docker](https://docs.docker.com/engine/network/port-publishing/).

## Backups e restauro

O servico `backup` faz uma copia diaria (03:00 Europe/Lisbon por omissao, e uma ao arrancar) com o dump PostgreSQL, configuracao, certificado privado e chaves Data Protection, guardada em `deploy/vps/.local/backups/`. Tudo se configura no painel Admin, em **Backups**: hora, fuso, retencao local e remota, teste de restauro automatico, chaves de cifra e destinos SFTP (IP ou nome, porta, utilizador, pasta). O botao **Fazer backup agora** pede uma copia imediata. Para uma copia manual na VPS continua disponivel `sudo bash deploy/vps/backup.sh`.

Nada sai da VPS sem cifra. Cada copia enviada e cifrada com as chaves publicas `age` indicadas no painel; a chave privada fica com o proprietario, fora da VPS, e e a unica forma de a abrir. Sem chave de cifra o servico guarda so copias locais, como antes.

### Abrir o painel Admin ligado a VPS

O painel corre no seu computador e liga a base da VPS por tunel SSH; nada fica publicado na Internet. No Windows, na pasta do projeto:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 -Servidor root@gabinete.exemplo.pt -Migrar -CriarAdministrador
```

`-Migrar` cria/atualiza as tabelas do painel na VPS e `-CriarAdministrador` cria a conta do painel (so na primeira vez). Depois basta `-Servidor ...`. O script pede a `POSTGRES_PASSWORD` da VPS (`sudo sed -n '/^POSTGRES_PASSWORD=/p' deploy/vps/.env`) e abre `https://localhost:7241/admin/backups`.

### Configurar uma copia fora da VPS

1. No seu computador, gere a chave de cifra: `age-keygen -o gabineteflow-backup.key` ([age](https://github.com/FiloSottile/age/releases)). Guarde este ficheiro num local seguro e numa segunda copia offline. Cole no painel apenas a linha publica `age1...`.
2. No servidor de destino (NAS, outro servidor ou PC com OpenSSH), crie um utilizador so para backups e acrescente a chave SSH mostrada no painel ao `~/.ssh/authorized_keys`, de preferencia com `restrict,command="internal-sftp"` antes da chave.
3. No painel, acrescente o destino (IP/nome, porta, utilizador, pasta). O servidor da VPS testa a ligacao e mostra a impressao digital da chave do destino. Compare-a com a do destino (`ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`) e carregue em **Confiar nesta chave**. So entao comecam os envios. Se a chave do destino mudar, os envios param e o painel avisa.
4. Confirme no historico um backup com estado `Succeeded` e o destino como `enviado`. O painel avisa quando nao ha copia fora da VPS ha mais de 36 horas.

Cada copia remota tem um ficheiro `.sha256` ao lado. A retencao remota so apaga ficheiros `gabineteflow-*.tar.gz.age` criados pelo servico.

### Restaurar

Para abrir uma copia cifrada, no computador onde esta a chave privada:

```bash
age -d -i gabineteflow-backup.key -o gabineteflow.tar.gz gabineteflow-AAAAMMDDTHHMMSSZ.tar.gz.age
mkdir restauro && tar -xzf gabineteflow.tar.gz -C restauro
```

O arquivo extraido tem o mesmo conteudo de uma copia local; siga os passos seguintes com essa pasta.

Ensaie o restauro numa VPS isolada antes de usar dados reais. Num destino com o codigo correspondente e Docker preparado:

1. Extraia o arquivo de backup para uma pasta root com permissoes `700`.
2. Reponha `config.env` como `deploy/vps/.env` com modo `600` (se for de uma versao sem `APP_DB_PASSWORD`, acrescente `APP_DB_PASSWORD=` seguido de `openssl rand -hex 32`), e `data-protection.pfx` em `deploy/vps/secrets/` com dono `root:1654` e modo `640`.
3. Execute os comandos seguintes a partir de `deploy/vps`, substituindo `/root/restauro` pela pasta extraida. As permissoes nao vem do dump (`--no-privileges`): `permissoes-runtime.sh` reaplica-as. O comando `pg_restore --clean` substitui os dados da base de destino: use apenas a base reservada para este restauro.

```bash
sudo docker compose build app
sudo docker compose stop proxy app backup
sudo docker compose up -d --wait postgres
sudo sh -c 'docker compose exec -T postgres pg_restore --clean --if-exists --no-owner --no-privileges -U gabineteflow -d gabineteflow < /root/restauro/database.dump'
sudo sh -c 'docker compose run --rm -T --no-deps --no-build --entrypoint tar app -xzf - -C /data/keys < /root/restauro/data-protection-keys.tar.gz'
sudo docker compose run --rm --no-deps --no-build migrate
sudo bash permissoes-runtime.sh
sudo docker compose up -d app proxy backup
```

Confirme login, pacientes e agenda no dominio de destino. Nao execute `docker compose down -v`: elimina os volumes de dados.

## Limites desta entrega

A instalacao simplifica o piloto, mas nao resolve as funcionalidades ainda pendentes da aplicacao. A API e as migrations ja usam contas PostgreSQL separadas; antes de uma operacao com dados reais, ensaie o restauro. O adaptador XD permanece desativado sem configuracao e a ligacao a um XD numa rede de gabinete exige conectividade privada autorizada, por exemplo VPN. Nao publique a base XD na Internet.

A instalacao em VPS, emissao de certificado e backup/restauro completos precisam de validacao no servidor de destino. A compilacao .NET e a estrutura do Compose podem ser verificadas sem uma VPS.

Referencias de implementacao: [repositorio apt oficial do Docker](https://docs.docker.com/engine/install/ubuntu/), [HTTPS automatico do Caddy](https://caddyserver.com/docs/automatic-https), [proxy e forwarded headers do ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0).
