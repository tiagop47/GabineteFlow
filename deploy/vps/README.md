# GabineteFlow numa VPS

O utilizador abre apenas um endereco HTTPS no navegador, em Windows, macOS ou telemovel. O servidor executa a interface Angular e a API ASP.NET Core em modo Production, PostgreSQL e Caddy. Nao e necessario instalar .NET ou Node.js na VPS: a compilacao ocorre em Docker.

## Instalar

Use uma VPS Ubuntu 24.04 LTS ou Debian 12/13 com acesso root/sudo e systemd. Como ponto de partida para compilar no proprio servidor: 2 vCPU, 4 GB de RAM e 20 GB livres; a necessidade real depende dos dados e da utilizacao. Aponte o registo DNS A do dominio para a VPS e, se existir um AAAA, confirme que o IPv6 tambem chega ao servidor. Permita entrada TCP 80/443 e conserve o acesso SSH; UDP 443 e opcional para HTTP/3. As portas devem estar livres.

Copie o projeto para uma pasta permanente, por exemplo `/opt/gabineteflow`, e execute:

```bash
cd /opt/gabineteflow
sudo bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

O instalador instala Docker pelo repositorio oficial quando necessario, compila a aplicacao, gera configuracao e credenciais, aplica migrations, cria o primeiro admin apenas se nao existem utilizadores, inicia os servicos e verifica HTTPS. A password inicial aparece no final da primeira instalacao. A configuracao fica em `deploy/vps/.env`, legivel apenas por root. Se uma instalacao for interrompida depois de criar o ficheiro, as credenciais continuam la; para consultar apenas a conta inicial:

```bash
sudo sed -n '/^ADMIN_USERNAME=/p; /^ADMIN_PASSWORD=/p' deploy/vps/.env
```

Estes valores sao para a criacao inicial; nao substituem uma password alterada posteriormente. Nao copie o `.env` de desenvolvimento para a VPS. A instalacao cria uma base nova; nao transfere os pacientes, marcacoes ou conta admin do computador local.

## Atualizar e operar

Atualize os ficheiros do projeto, conservando `deploy/vps/.env`, `deploy/vps/secrets/`, `.local/` e os volumes Docker. Execute novamente:

```bash
sudo bash deploy/vps/instalar.sh
```

O instalador compila primeiro, faz backup se PostgreSQL ja esta em execucao, para a API durante as migrations e inicia-a novamente. Conserva o ID do gabinete, contas e passwords. Nao tente reverter migrations automaticamente: depois de uma alteracao incompativel, use o backup e a versao de codigo correspondente.

```bash
cd deploy/vps
sudo docker compose ps
sudo docker compose logs --tail 100 app proxy
sudo docker compose restart app
```

Os contentores regressam apos reiniciar a VPS. Apenas Caddy publica portas na Internet; a API fica na rede Docker e PostgreSQL disponibiliza a porta `55432` exclusivamente no localhost da VPS, para administracao por SSH. A API aceita os cabecalhos HTTPS/IP apenas do IP fixo do proxy, para conservar cookies seguros, redirecionamentos e limite de login por cliente. A rede usa `172.30.74.0/24`: se colidir com uma rede existente, ajuste o subnet, ip_range, IP do proxy e `Proxy__KnownProxies__0` no Compose antes de instalar.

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

Teste o tunel e depois a ligacao no DBeaver. Se a porta local da VPS estiver ocupada, defina `POSTGRES_LOCAL_PORT=55433` no `.env`, execute novamente o instalador e use essa porta no separador Principal. Conserve a validacao da identidade SSH do servidor. A conta de base de dados atual tem permissoes administrativas; para investigacoes, prefira consultas de leitura e faca backup antes de correcoes.

Referencias: [tunel SSH no DBeaver](https://github.com/dbeaver/dbeaver/wiki/SSH-Configuration) e [publicacao de portas apenas em localhost no Docker](https://docs.docker.com/engine/network/port-publishing/).

## Backups e restauro

O instalador configura backup diario as 03:00, na hora do servidor, com retencao de 30 dias em `deploy/vps/.local/backups/`. Para executar manualmente:

```bash
sudo bash deploy/vps/backup.sh
```

Cada arquivo inclui o dump PostgreSQL, configuracao, certificado privado e chaves Data Protection. Contem dados e segredos: guarde-o protegido e copie-o para armazenamento fora da VPS. O backup local, sozinho, nao protege contra perda do servidor. O certificado cifra as chaves Data Protection persistidas; quem tem o backup completo tambem tem os elementos necessarios para as decifrar. Os certificados publicos HTTPS sao geridos separadamente pelo Caddy.

Ensaie o restauro numa VPS isolada antes de usar dados reais. Num destino com o codigo correspondente e Docker preparado:

1. Extraia o arquivo de backup para uma pasta root com permissoes `700`.
2. Reponha `config.env` como `deploy/vps/.env` com modo `600`, e `data-protection.pfx` em `deploy/vps/secrets/` com dono `root:1654` e modo `640`.
3. Execute os comandos seguintes a partir de `deploy/vps`, substituindo `/root/restauro` pela pasta extraida. O comando `pg_restore --clean` substitui os dados da base de destino: use apenas a base reservada para este restauro.

```bash
sudo docker compose build app
sudo docker compose stop proxy app
sudo docker compose up -d --wait postgres
sudo sh -c 'docker compose exec -T postgres pg_restore --clean --if-exists --no-owner -U gabineteflow -d gabineteflow < /root/restauro/database.dump'
sudo sh -c 'docker compose run --rm -T --no-deps --no-build --entrypoint tar app -xzf - -C /data/keys < /root/restauro/data-protection-keys.tar.gz'
sudo docker compose up -d app proxy
```

Confirme login, pacientes e agenda no dominio de destino. Nao execute `docker compose down -v`: elimina os volumes de dados.

## Limites desta entrega

A instalacao simplifica o piloto, mas nao resolve as funcionalidades ainda pendentes da aplicacao. A conta PostgreSQL usada pela API e tambem a conta de migrations; antes de uma operacao com dados reais, separar essas permissoes e ensaiar o restauro. O adaptador XD permanece desativado sem configuracao e a ligacao a um XD numa rede de gabinete exige conectividade privada autorizada, por exemplo VPN. Nao publique a base XD na Internet.

A instalacao em VPS, emissao de certificado e backup/restauro completos precisam de validacao no servidor de destino. A compilacao .NET e a estrutura do Compose podem ser verificadas sem uma VPS.

Referencias de implementacao: [repositorio apt oficial do Docker](https://docs.docker.com/engine/install/ubuntu/), [HTTPS automatico do Caddy](https://caddyserver.com/docs/automatic-https), [proxy e forwarded headers do ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0).
