# GabineteFlow numa VPS

O utilizador abre apenas um endereco HTTPS no navegador, em Windows, macOS ou telemovel. O servidor executa a interface Angular e a API ASP.NET Core em modo Production, PostgreSQL, Caddy e o painel Admin, este so em loopback. Nao e necessario instalar .NET ou Node.js na VPS: a compilacao ocorre em Docker.

Cada instalação tem uma única empresa e vários gabinetes. Para várias instalações na mesma VPS, siga [Plataforma partilhada](#plataforma-partilhada). As restantes secções anteriores à plataforma partilhada descrevem a instalação única. Consulte [o modelo operacional](../../docs/INSTALACAO-EMPRESA-UNICA.md).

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

Na primeira instalacao o instalador pede a password inicial do **painel Admin** (15+ caracteres, com uma maiuscula e 3 numeros, sem espacos nem plicas); carregar Enter gera uma aleatoria. Sem terminal interativo, o instalador gera-a:

```bash
sudo ADMIN_USERNAME=dono bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

Numa instalacao automatizada, passe `ADMIN_PASSWORD` a partir de um gestor de segredos (variavel de ambiente do processo), nunca escrita no comando nem copiada de um exemplo.

O instalador instala Docker pelo repositorio oficial quando necessario, compila a aplicacao e o painel, gera configuracao, credenciais e o certificado TLS do painel, aplica migrations e permissoes, cria a conta do painel se ainda nao existir, inicia os servicos e verifica HTTPS. A configuracao fica em `deploy/vps/.env`, legivel apenas por root, e guarda so o hash da password do painel. A password aparece no final da primeira instalacao e fica em `deploy/vps/secrets/painel-admin-inicial.txt`, para nao se perder se a instalacao for interrompida:

```bash
sudo cat deploy/vps/secrets/painel-admin-inicial.txt
```

Este ficheiro nao entra nos backups. Apague-o depois de mudar a password no painel; o instalador nao o recria. Nao copie o `.env` de desenvolvimento para a VPS. A instalacao cria uma base nova; nao transfere os pacientes, marcacoes ou contas do computador local.

### Depois de instalar

A aplicacao fica sem contas ate criar a empresa, porque a API nao cria utilizadores ao arrancar:

1. Abra o painel Admin pelo tunel SSH ([instrucoes](#abrir-o-painel-admin-ligado-a-vps)) e entre com a conta do instalador.
2. Em **Organizacoes**, registe o cliente: ficam criados a empresa, o gabinete `Sede` e o lider. Entregue por um canal privado a password temporaria, que so e mostrada uma vez.
3. O lider entra em `https://<dominio>`, escolhe a sua password, cria os funcionarios em Equipa e acrescenta os outros gabinetes.
4. No painel, em **Integracoes**, configure a conta uSendit e a ligacao ao XD da empresa.

## Contas PostgreSQL

| Conta                                                    | Quem a usa                        | Acesso                                                                                    |
| -------------------------------------------------------- | --------------------------------- | ----------------------------------------------------------------------------------------- |
| `gabineteflow` (`POSTGRES_PASSWORD`)                     | Migrations, painel Admin e backup | Proprietario da base                                                                      |
| `gabineteflow_app` (`APP_DB_PASSWORD`)                   | API em execucao                   | Dados operacionais; no schema `admin`, so o que esta em `app-runtime-admin-role.sql`      |
| `gabineteflow_entitlements` (`ENTITLEMENTS_DB_PASSWORD`) | Decisoes de acesso da API         | So leitura de empresas, gabinetes, acessos e subscricoes; nunca credenciais de integracao |

O instalador gera as passwords no `.env` e executa `permissoes-runtime.sh` depois das migrations. Esse script e idempotente: volte a executa-lo depois de um restauro. Nao ha row-level security nem filtros globais de empresa: uma VPS tem uma so empresa, as consultas filtram explicitamente por gabinete ou empresa e estas permissoes limitam o que a API pode ler e alterar.

## Atualizar e operar

O GitHub Actions foi retirado em 31/10/2026; push já não publica na VPS. Executar a validação local (`scripts/Validar.ps1`) antes de enviar código e atualizar a instalação explicitamente pelo procedimento abaixo. O publicador de revisões exatas continua disponível para operação manual, conforme o procedimento seguinte.

Para aplicar patches numa instalação existente com checkout Git, obtenha a nova revisão e execute o atualizador dedicado:

```bash
cd /opt/gabineteflow
git pull --ff-only
sudo bash deploy/vps/atualizar.sh
```

O atualizador conserva PostgreSQL, proxy, volumes, configuração, certificados (incluindo o TLS do painel), contas e dados. Compila primeiro com o serviço atual ligado, verifica as migrations da aplicação e do painel e cria um backup validado. Sem migrations, substitui apenas a aplicação e o painel, com uma interrupção breve durante o arranque. Com migrations, pausa a aplicação, o painel e o agente de backup, faz uma segunda cópia com as últimas gravações, aplica as alterações e valida a nova aplicação. O comando não reinstala o sistema nem executa o provisionamento de contas. Use `instalar.sh` na primeira instalação.

**Retenção.** As limpezas periódicas leem `Retention__*` do `.env`. A API usa `IdempotencyDays` (30), `PreIntakeDays` (30), `OutboxDays` (180) e `AuditDays` (0, sem limite); o painel usa `PlatformErrorDays` (90). Ambos usam `Enabled` e `IntervalHours` (6); `Retention__Enabled=false` suspende as limpezas dos dois. Os valores entre parênteses são os do código quando a variável não está definida.

A migração de Infrastructure tem de correr primeiro. O Admin escreve em `public."Clinics"."Version"`, criada por `20261120010948_ConcurrencyGuards`. O instalador e o atualizador executam `migrate` antes de `admin-migrate`, que recusa avançar se a coluna estiver em falta. Para desfazer a normalização de dados, restaure a cópia validada. Reverter o esquema do Admin não repõe associações duplicadas nem reativa contas uSendit arquivadas pela migração.

Para aceitar apenas patches que não precisam de migrations, use `sudo bash deploy/vps/atualizar.sh --sem-migracoes`: se houver alterações de esquema pendentes, recusa a atualização e mantém a versão atual ligada. O atualizador também recusa código com migrations desconhecidas perante uma base de dados mais recente.

Uma VPS com uma só instância não garante interrupção zero: o tempo depende do arranque, do backup final e das migrations. Para eliminar a pausa em atualizações compatíveis são necessárias duas instâncias e troca de tráfego, além de migrations compatíveis com ambas as versões.

Se falhar antes de iniciar migrations, o script mantém ou repõe as imagens anteriores da aplicação e do painel, sem restaurar a base de dados, preservando as gravações recentes. Depois de iniciar migrations, não tenta um downgrade automático que possa ser incompatível: conserva os dados e backups para diagnóstico. O resultado e a etapa ficam em `deploy/vps/.local/updates/`. Uma falha de migração pode exigir intervenção para retomar a aplicação. Interrupções por sinal (Ctrl+C, SIGTERM, SIGHUP) seguem a mesma recuperação por fase: antes das migrations os contentores anteriores são retomados; depois de as migrations começarem, a aplicação, o painel e o backup ficam parados — se o sinal chegar depois de a nova API arrancar, a recuperação para-os do mesmo modo. Nesse caso verifique o esquema e os logs: `sudo bash deploy/vps/atualizar.sh` retoma a atualização em segurança, deteta os contentores parados e conclui as migrations pendentes, as permissões e a validação da nova revisão. Enquanto uma atualização que aplicou migrations não for verificada (marcador `.schema-change-pending` junto do `.env`), qualquer repetição reaplica as permissões e não repõe imagens anteriores, mesmo que o esquema já esteja atualizado.

Para publicações manuais de uma revisão exata, `publicar.sh` usa o mesmo atualizador sobre uma release isolada. Nas releases, `.release-revision` identifica a versão sem depender de um checkout Git. Os ficheiros de configuração e backups são os mesmos da instalação original. Mudanças ao proxy, PostgreSQL ou infraestrutura exigem um procedimento próprio; este comando atualiza os serviços da aplicação.

```bash
cd deploy/vps
sudo docker compose ps
sudo docker compose logs --tail 100 app proxy
sudo docker compose restart app
```

Os contentores regressam apos reiniciar a VPS. Apenas Caddy publica portas na Internet; a API fica na rede Docker e PostgreSQL disponibiliza a porta `55432` exclusivamente no localhost da VPS, para administracao por SSH. A API aceita os cabecalhos HTTPS/IP apenas do IP fixo do proxy, para conservar cookies seguros, redirecionamentos e limite de login por cliente. A rede usa `172.30.74.0/24`: se colidir com uma rede existente, ajuste o subnet, ip_range, IP do proxy e `Proxy__KnownProxies__0` no Compose antes de instalar.

## Saúde, retenção e alertas

- `app` tem healthcheck interno em `/health/internal-ready` (API a responder e PostgreSQL acessível); `docker compose ps` mostra `unhealthy` e o `proxy` só arranca com a app pronta. O Docker não reinicia sozinho um contentor `unhealthy`: ver `docker compose logs app`.
- A API apaga em lotes, de 6 em 6 horas, chaves de idempotência com mais de 30 dias e mensagens do outbox terminadas com mais de 180 dias. As mensagens de aniversário ficam pelo menos 370 dias. As reservas de envio ficam pelo menos o maior de 370 dias e `Retention__OutboxDays`; uma mensagem mais antiga pendente, em processamento ou com resultado desconhecido preserva conservadoramente as reservas posteriores da mesma empresa/canal até ser resolvida. Reservas com cooldown ainda ativo também são preservadas. A auditoria é mantida para sempre. Variáveis: `Retention__IdempotencyDays`, `Retention__OutboxDays`, `Retention__AuditDays` (0 = manter), `Retention__IntervalHours`, `Retention__Enabled`.
- O painel Admin elimina automaticamente erros da plataforma com mais de 90 dias, resolvidos ou não, em lotes de 5000, sem alargar as permissões da API. `Retention__PlatformErrorDays` configura um número positivo de dias; valores inválidos ou zero usam 90 dias. `Retention__IntervalHours` (6 por omissão) e `Retention__Enabled` também se aplicam ao serviço do Admin. O painel tem de estar em execução; na VPS usa a conta de base de dados com permissões de administração, que já permite `SELECT` e `DELETE` nesta tabela.
- As subscrições não expiram por data: só a suspensão, o cancelamento, um início ainda futuro ou um estado inválido impedem a operação. As datas comerciais antigas são preservadas para compatibilidade e deixam de bloquear empresas já instaladas, sem alteração de dados ou migration.
- Depois de uma atualização verificada, o atualizador limpa imagens não utilizadas com mais de 168 horas que tenham o rótulo próprio `pt.gabineteflow.project=gabineteflow-vps`. As revisões anteriores da API e do Admin são excluídas da limpeza, mesmo que tenham mais de uma semana. As imagens anteriores à introdução destes rótulos ficam intactas. Uma falha de limpeza produz aviso e não desfaz a atualização. A cache global do BuildKit não é apagada automaticamente: não tem um filtro fiável por projeto e pode pertencer a outros trabalhos no mesmo servidor. Referência: [filtros de limpeza de imagens Docker](https://docs.docker.com/reference/cli/docker/image/prune/).
- O painel Admin mostra «Requer atenção» quando o agente de backup não dá sinal, quando não há cópia fora da VPS há mais de 36 h ou quando houve erros da aplicação nas últimas 24 h. Em **Infraestrutura → Tarefas de manutenção**, abra o histórico de cópias, os incidentes ou a auditoria. As métricas de disco e memória referem-se ao ambiente do painel. Para confirmar o espaço do anfitrião, execute `df -h` na VPS por SSH.

## Comunicações (SMS/email)

Os envios ligam-se por configuração (guias de [ativação](../../docs/SMS-ATIVACAO.md) e [implementação](../../docs/COMUNICACOES.md)): `Communications__Delivery__Mode=Sandbox` (teste) ou `Live`, mais, no `.env`/`environment` da app: `Resend__ApiKey`, `Resend__FromEmail`, `Communications__RecipientHashKey` (segredo estável, 32+ caracteres, gerado pelo instalador) e os destinatários de teste `Communications__AllowedRecipients__0`, `__1`… (por omissão só estes recebem; abrir a todos exige `Communications__RestrictRecipients=false`). Limites diários **obrigatórios** (ausentes valem 0 e nada sai) e bloqueio por falhas do fornecedor: `Communications__Limits__*`, ver `docs/COMUNICACOES.md`. A conta uSendit de cada empresa, com o preço por segmento e o modo de envio, configura-se no painel Admin, em **Integrações**; as variáveis `USendit__*` do `.env` não são lidas. O saldo é o da própria conta uSendit. As tabelas de comunicações ficam na mesma base, no esquema `communications`; `permissoes-runtime.sh` dá-lhe as permissões de runtime (execute-o depois das migrations, como sempre).

As variáveis já estão ligadas no Compose. Referência: [`comunicacoes.env.example`](comunicacoes.env.example).
Acrescentar entradas em falta, conservando a RecipientHashKey. Verificação sem envio:
`docker compose run --rm --no-deps app --check-communications` (ou `--check-sms`/`--check-email`).
Para email, preencher `Resend__WebhookSigningSecret` e registar os eventos
`email.delivered`, `email.bounced` e `email.complained` em
`https://<DOMAIN>/webhooks/communications/resend` no painel Resend. Aplicar a migration
`CommunicationDeliveryReports` e `permissoes-runtime.sh` antes de recriar a API.
Alterações ao `.env` exigem recriação, não apenas `restart`.
SMS envia e reconcilia aceitação; DR Forwarder ainda exige o contrato da Sendit.

## Ligar o XD

A ligação ao XD de cada empresa configura-se no painel Admin, em **Integrações**. As variáveis `XD_*` do `.env` e o script `configurar-xd.sh` são do antigo gabinete único e já não têm efeito. A base XD nunca é publicada na Internet; a ligação privada entre a VPS e o gabinete é a tarefa I10.

## Aceder pelo DBeaver a partir do computador

Use o tunel SSH incorporado do DBeaver. Nao abra as portas PostgreSQL no firewall da VPS nem no painel do fornecedor. O Compose publica `127.0.0.1:55432`, acessivel na VPS e atraves do tunel, sem publicar a base de dados no IP publico.

Crie uma ligacao PostgreSQL no DBeaver, por campos de host/porta:

| Separador | Campo          | Valor                                      |
| --------- | -------------- | ------------------------------------------ |
| Principal | Host           | `127.0.0.1`                                |
| Principal | Porta          | `55432`                                    |
| Principal | Base de dados  | `gabineteflow`                             |
| Principal | Utilizador     | `gabineteflow`                             |
| Principal | Password       | Valor `POSTGRES_PASSWORD` do `.env` da VPS |
| SSH       | Usar tunel SSH | Ativado                                    |
| SSH       | Host           | IP ou dominio da VPS                       |
| SSH       | Porta          | Porta SSH da VPS, normalmente `22`         |
| SSH       | Utilizador     | A sua conta SSH da VPS                     |
| SSH       | Autenticacao   | A sua chave privada SSH, ou agente SSH     |

A password PostgreSQL da VPS e gerada na instalacao e e diferente da password do painel Admin. Para a consultar no servidor:

```bash
sudo sed -n '/^POSTGRES_PASSWORD=/p' deploy/vps/.env
```

Teste o tunel e depois a ligacao no DBeaver. Se a porta local da VPS estiver ocupada, defina `POSTGRES_LOCAL_PORT=55433` no `.env`, execute novamente o instalador e use essa porta no separador Principal. Conserve a validacao da identidade SSH do servidor. A conta `gabineteflow` indicada acima e o proprietario, com permissoes administrativas; para investigacoes, prefira consultas de leitura e faca backup antes de correcoes.

Referencias: [tunel SSH no DBeaver](https://github.com/dbeaver/dbeaver/wiki/SSH-Configuration) e [publicacao de portas apenas em localhost no Docker](https://docs.docker.com/engine/network/port-publishing/).

## Backups e restauro

O servico `backup` faz uma copia diaria (03:00 Europe/Lisbon por omissao, e uma ao arrancar) com o dump PostgreSQL, configuracao, certificado privado e chaves Data Protection, guardada em `deploy/vps/.local/backups/`. Tudo se configura no painel Admin, em **Backups**: hora, fuso, retencao local e remota, teste de restauro automatico, chaves de cifra e destinos SFTP (IP ou nome, porta, utilizador, pasta). O botao **Fazer backup agora** pede uma copia imediata. Para uma copia manual na VPS continua disponivel `sudo bash deploy/vps/backup.sh`.

Nada sai da VPS sem cifra. Cada copia enviada e cifrada com as chaves publicas `age` indicadas no painel; a chave privada fica com o proprietario, fora da VPS, e e a unica forma de a abrir. Sem chave de cifra o servico guarda so copias locais, como antes.

O backup manual (`backup.sh`, executado também pelo instalador e pelo atualizador antes das migrations) segue a mesma política. Com chaves `age` no painel, cifra o arquivo com todas elas, usando a imagem do serviço `backup`, porque o `age` não está instalado no host. Publica só `gabineteflow-AAAAMMDDTHHMMSSZ.tar.gz.age`, sem arquivo em claro, e a chave privada continua fora da VPS. Se a política não puder ser lida, tiver uma chave inválida ou a cifra falhar, o script termina com erro antes de publicar e mantém os backups anteriores; nesse caso, a atualização é interrompida antes das migrations. Corrija a chave no painel em vez de a apagar para contornar o erro. **Limitação:** sem chaves configuradas, ou numa instalação anterior ao painel de backups, a cópia manual continua local e **não cifrada**, com um aviso, para não bloquear instalações existentes. A pasta de trabalho temporária contém sempre o dump em claro durante a cópia e é apagada no fim. A retenção manual usa a guarda de restauro do agente (ver abaixo) e só apaga arquivos não cifrados `gabineteflow-*.tar.gz` com mais de 30 dias, quando há uma cópia verificada na pasta e o último teste não falhou. Os `.tar.gz.age` locais são apagados só pelo serviço `backup`, segundo a retenção do painel. Os arquivos não cifrados já existentes não são cifrados retroativamente.

### Guarda de restauro e retenção

O agente regista em `.local/backups/.restore-guard` (ficheiro partilhado com o `backup.sh`, escrita atómica) as cópias que passaram no teste de restauro e se o último teste falhou. Regras:

- **Teste falhado:** nenhuma retenção corre — local nem remota — até um teste posterior ter êxito. O estado persiste entre arranques do agente, os dias agendados sem teste não o limpam e um teste falhado fica devido na corrida seguinte.
- **Cópia verificada:** a retenção nunca apaga a cópia mais recente que passou num teste de restauro, separadamente no armazenamento local e em cada destino (se um destino não recebeu a última verificada, protege-se a verificada mais recente que lá existir). Num local sem cópia verificada nada é apagado, mesmo com os testes de restauro desligados (as cópias acumulam-se: vigie o disco). Após uma atualização, a retenção espera pelo primeiro teste com êxito. O bloqueio é gravado antes de cada teste e só sai depois de um êxito gravado, por isso resiste a falhas e reinícios. Se não puder ser gravado (por exemplo, disco cheio), o teste não arranca e a retenção do agente para. Os `.sha256` saem sempre junto do respetivo arquivo.
- **Retenção remota confirmada:** antes de apagar cópias antigas num destino, o agente descarrega a cópia que serve de proteção e compara o seu conteúdo com o sha256 registado na altura do teste de restauro. Um nome listado não basta: se a cópia estiver truncada ou corrompida, se não houver hash registado (entradas anteriores a esta proteção) ou se a verificação falhar, nada é apagado nesse destino e o facto fica registado no log do agente.
- **Estado:** ficheiro ausente equivale a «sem cópia verificada»; ficheiro corrompido pausa a retenção até um teste bem-sucedido o reescrever. Os dois scripts usam o mesmo bloqueio `.retention.lock` durante a retenção.
- **Disco:** enquanto a retenção estiver pausada as cópias acumulam-se; o painel Admin mostra um alerta crítico e convém vigiar o espaço.

### Orçamento de ligações à base de dados

O Npgsql usa `Maximum Pool Size=100` por omissão por pool e **a string da aplicação origina três pools** na API: o do EF Core, o do `NpgsqlDataSource` das comunicações e o das leituras do Admin, separado pelo nome `gabineteflow-admin-reads`. Esta separação evita que várias gravações esperem todas por uma segunda ligação do mesmo pool. Os Compose definem limites explícitos e configuráveis por variável de ambiente (valores por omissão entre parênteses):

- **Instalação única** (`compose.yaml`, `max_connections=100` por omissão, `POSTGRES_MAX_CONNECTIONS`): API ≤ 3×`APP_POOL_SIZE`(12) na string da app + `ENTITLEMENTS_POOL_SIZE`(8) = **44**; Admin ≤ 2×`ADMIN_POOL_SIZE`(8) = **16**; `migrate`/`admin-migrate`/`admin-provision` são processos curtos ≤ `OWNER_POOL_SIZE`(10); o agente de backup usa psql/pg_dump sequenciais (~4); `reserved_connections` do superuser = 3; sessões manuais (psql, DBeaver) ~5. Total ≈ **82**, com margem para pico e medição.
- **Plataforma partilhada** (`compose.cliente.yaml`): por cliente ≈ 3×`DB_POOL_APP`(8) + `DB_POOL_ENT`(4) + 2×`DB_POOL_ADMIN`(4) = **36** ligações em regime, mais migrations, `gf-clientes backup` (pg_dump) e sessões Admin pontuais. `PLATFORM_MAX_CONNECTIONS` (100 por omissão) deve cobrir ~36×N clientes + ~15 de operação (até 2 clientes com 100); para mais clientes, baixe os `DB_POOL_*` do `cliente.env` ou suba o limite conscientemente.

Os limites dos pools Npgsql não chegam ao servidor: cada papel de cliente tem também `CONNECTION LIMIT` no PostgreSQL, aplicado pelo `gf-clientes` na criação dos papéis e, de forma idempotente, em cada `atualizar`. Os limites espelham os budgets de `compose.cliente.yaml` (valores por omissão entre parênteses): `app` = 3×`DB_POOL_APP`(8)+2 = **26** (a string da aplicação origina três pools), `ent` = `DB_POOL_ENT`(4)+2 = **6** e `owner` = `DB_POOL_ADMIN`(4)+`DB_POOL_MIGRATE`(5)+2 = **11** (o papel de migrations/Admin serve os pools de admin e de migração). O `+2` deixa margem para sessões manuais de manutenção; o superuser `gf_platform` não é afetado. Para ajustar, mude os `DB_POOL_*` no `cliente.env` antes de atualizar — o `CONNECTION LIMIT` é recalculado nessa altura.

Os limites são por pool. Um pedido pode ter em simultâneo uma ligação de cada pool. Código novo não deve pedir uma segunda ligação ao mesmo pool enquanto mantém a primeira. Antes de aumentar pools numa instalação com carga real, meça em `pg_stat_activity` as ligações por utilizador e o tempo de espera do pool; os valores por omissão são conservadores para uma clínica.

### Abrir o painel Admin ligado a VPS

O painel corre em **Production na própria VPS**, no serviço `admin`. A porta HTTPS publica-se apenas em `127.0.0.1:7241`; o Caddy público não encaminha pedidos para o painel. Admin e API partilham as chaves de integração em `/data/keys/integrations` e o certificado Data Protection. Não execute um painel no PC para guardar credenciais da VPS: essas chaves não seriam partilhadas.

Na primeira utilização, copie **apenas o certificado público TLS** para o PC, usando a sua conta SSH e a pasta real da instalação:

```powershell
scp root@gabinete.exemplo.pt:/opt/gabineteflow/deploy/vps/secrets/admin-tls.crt .\admin-tls.crt
certutil -user -addstore Root .\admin-tls.crt
```

Confirme a identidade do servidor SSH e a instalação do certificado. Isto permite ao navegador confiar no HTTPS `localhost` do painel. Não copie o PFX, as chaves Data Protection nem passwords para o PC. Depois, na pasta do projeto:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 -Servidor root@gabinete.exemplo.pt
```

O script requer autenticação SSH por chave ou `ssh-agent`, abre `https://localhost:7241/admin/backups` e mantém o túnel até Ctrl+C. Não pede a password PostgreSQL, não executa .NET no PC e não encaminha o socket Docker. Se a porta local estiver ocupada, use `-PortaLocal 7242`; se mudou `ADMIN_LOCAL_PORT` na VPS, indique também `-PortaRemota`. A conta do painel é criada pelo instalador; as migrations são aplicadas pelo instalador e pelo atualizador, não por este script.

Em alternativa, `scripts/Painel-Admin-VPS.cmd` abre uma janela com **Ligar**, **Desligar** e **Abrir no Edge**. Para criar um atalho no ambiente de trabalho, corra `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS-App.ps1 -CriarAtalho`. A janela guarda só o servidor e a porta SSH em `%APPDATA%\GabineteFlow\painel-vps.json`. Com uma chave que entre sem perguntas, o túnel corre escondido. Sem essa chave, abre uma consola para confirmar a identidade do servidor e escrever a password. **Configurar chave SSH** cria `~/.ssh/id_ed25519`, se ainda não existir, e acrescenta a chave pública ao `authorized_keys` da VPS. O túnel fecha quando a janela fecha.

Sem acesso ao socket Docker, a telemetria de contentores pode aparecer desligada; o painel continua funcional. As métricas de memória/disco obtidas dentro do contentor referem-se ao seu ambiente e não substituem a monitorização do host.

Para ensaiar o painel em contentores descartáveis, execute `bash deploy/vps/tests/admin-test.sh` na raiz. Requer Docker, SDK .NET, OpenSSL e as dependências Playwright do frontend, com Chromium instalado (`npx playwright install chromium` em `frontend/`). Em Windows/Git Bash pode usar o Edge já instalado: `GF_BROWSER_CHANNEL=msedge bash deploy/vps/tests/admin-test.sh`. O ensaio verifica HTTPS, cookies seguros num navegador, assets, provisionamento idempotente, gravação de credenciais fictícias e leitura pelo código da API, e sessão após reiniciar o contentor. Não instala certificados no PC nem abre uma VPS real; o túnel SSH e a confiança do certificado no navegador do utilizador verificam-se em I7.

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

Ensaie o restauro numa VPS isolada antes de usar dados reais. Num destino com o código correspondente, Docker preparado e volumes novos para o ensaio, sem arrancar a aplicação/Admin antes de repor as chaves e certificados:

1. Extraia o arquivo de backup para uma pasta root com permissoes `700`.
2. Reponha `config.env` como `deploy/vps/.env` com modo `600`, e `data-protection.pfx` em `deploy/vps/secrets/` com dono `root:1654` e modo `640`. Preserve `DATA_PROTECTION_PASSWORD`, `APP_DB_PASSWORD` e `ENTITLEMENTS_DB_PASSWORD` do arquivo. Reponha também `admin-tls.pfx` (root:1654, modo 640) e `admin-tls.crt` (público), incluídos nos backups novos. Um arquivo antigo sem TLS do painel exige criar esse certificado antes do arranque do Admin; nunca substitua o certificado Data Protection para resolver um problema TLS.
3. Confirme que `data-protection-keys.tar.gz` inclui a subpasta `integrations/` quando existem credenciais cifradas. O backup guarda recursivamente todo o volume `app-keys`: chaves de sessão da API, do Admin e de integração. Sem o PFX original, a respetiva password e as chaves de integração, a base de dados sozinha não permite recuperar essas credenciais.
4. Execute os comandos seguintes a partir de `deploy/vps`, substituindo `/root/restauro` pela pasta extraída. As permissões não vêm do dump (`--no-privileges`): reaplique os papéis de runtime **e de entitlements**, incluindo os logins, depois das migrations. `permissoes-runtime.sh` faz ambas as operações. O comando `pg_restore --clean` substitui os dados da base de destino: use apenas a base reservada para este restauro. Mantenha os envios desligados e o acesso público fechado durante o ensaio, antes de arrancar os workers sobre dados restaurados.

```bash
sudo bash pausar-restauro.sh
sudo docker compose build app admin backup
sudo docker compose stop proxy app admin backup
sudo docker compose up -d --wait postgres
sudo sh -c 'docker compose exec -T postgres pg_restore --clean --if-exists --no-owner --no-privileges -U gabineteflow -d gabineteflow < /root/restauro/database.dump'
sudo sh -c 'docker compose run --rm -T --no-deps --entrypoint tar app -xzf - -C /data/keys < /root/restauro/data-protection-keys.tar.gz'
sudo docker compose run --rm --no-deps migrate
sudo docker compose run --rm --no-deps admin-migrate
sudo bash permissoes-runtime.sh
sudo docker compose run --rm --no-deps -e GF_DELIVERY_OVERRIDE=Off migrate --quarantine-restored-sms --check-migrations
```

`pausar-restauro.sh` grava `GF_DELIVERY_OVERRIDE=Off` no `.env` persistente, para a aplicação, o painel e o backup e só depois de confirmar a paragem fixa o limite conservador do período restaurado. Se a instalação antiga estiver noutro servidor, pare-a primeiro: o script só consegue parar os contentores desta máquina. Se o script falhar, não reponha a cópia sem o repetir com êxito. Todos os arranques Compose e `atualizar.sh` aplicam essa configuração. O atualizador também conserva uma pausa Off encontrada no contentor anterior, para proteger restauros feitos pelo procedimento antigo. Não basta passar uma variável apenas a um comando. Depois da reconciliação e revisão de recusas/anonimizações, remover apenas a linha `GF_DELIVERY_OVERRIDE=Off` desse ficheiro e recriar a aplicação; conservar `GF_SMS_RESTORE_BLOCK_THROUGH`. Na plataforma partilhada, o restauro grava o limite em `cliente.env` e mantém a pausa `delivery-off`.

Confirme a linha `SMS restaurados em quarentena: <número>` antes de arrancar a aplicação. Uma revisão que só devolva o estado das migrations ainda não suporta este passo. Mantenha os envios desligados durante a validação do restauro.

```bash
sudo docker compose up -d app admin proxy backup
```

Não execute `admin-provision` para recuperar contas: os logins e os hashes já vêm do dump. Confirme login no painel pelo túnel, login dos líderes, a empresa, gabinetes, pacientes e agenda, acessos de cada funcionario aos seus gabinetes e leitura das configurações de integração sem enviar mensagens. Credenciais ilegíveis devem impedir o envio, sem fallback. Só reative comunicações depois de confirmar o destino e a política do ambiente restaurado. Não execute `docker compose down -v`: elimina os volumes de dados.

O ensaio automatizado `bash deploy/vps/backup/testar.sh` usa contentores descartáveis e os serviços de provisionamento para criar a empresa de um cliente e o seu líder. Verifica cifra `age`, transferência SFTP, arquivo de chaves/certificados, restauro num PostgreSQL novo, hashes de login, leitura das credenciais cifradas pelo mesmo código usado pela API e permissões do grupo de entitlements. Requer Docker, SDK .NET e OpenSSL; não contacta a uSendit. O teste periódico do agente verifica o dump e os schemas; não substitui este ensaio completo nem o teste na VM (I7).

## Limites desta entrega

A instalacao simplifica o piloto, mas nao resolve as funcionalidades ainda pendentes da aplicacao. A API e as migrations ja usam contas PostgreSQL separadas; antes de uma operacao com dados reais, ensaie o restauro. O adaptador XD permanece desativado sem configuracao no painel e a ligacao a um XD numa rede de gabinete exige conectividade privada autorizada, por exemplo VPN. Nao publique a base XD na Internet.

A instalação em VPS, a emissão de certificados e o restauro completo exigem validação no servidor de destino. O ensaio `GF_BROWSER_CHANNEL=msedge bash deploy/vps/tests/instalacao-unica-test.sh` percorre empresa, líder, equipa e segundo gabinete com o instalador e o atualizador reais, contentores e um navegador. Execute-o numa máquina descartável com autorização para contentores.

## Plataforma partilhada

Use uma VPS Ubuntu ou Debian, com Docker Engine 28+, Compose, Python 3, OpenSSL, age, curl e util-linux. Reserve 80/443 para o Caddy, configure o DNS de cada cliente e confirme que as sub-redes `172.30.74.0/24` e `172.30.76.0/22` estão livres. Use disco cifrado e desative a swap. As operações usam `/dev/shm` para material temporário em claro e requerem espaço para o dump e as chaves. Reserve também no PostgreSQL espaço para as bases de verificação e reversão.

Gere a identidade age numa máquina de recuperação. Conserve aí a chave privada e passe apenas o destinatário público ao instalador. Num checkout limpo em `/opt/gabineteflow`:

```bash
sudo bash deploy/vps/instalar.sh --plataforma infra@exemplo.pt age1…
sudo deploy/vps/gf-clientes novo clinica clinica.exemplo.pt
sudo deploy/vps/gf-clientes listar
sudo deploy/vps/gf-clientes estado clinica
```

A configuração persistente fica em `/var/lib/gabineteflow-vps`. Restrinja o acesso ao diretório e conserve-o nas atualizações. O Admin inicial usa o nome `admin`. Consulte a password inicial na VPS no ficheiro indicado por `novo`, mude-a no painel e apague esse ficheiro. Configure a empresa e o líder no Admin. Configure o email e os limites de comunicações no `cliente.env` da VPS e as contas SMS no Admin, seguindo o [guia de ativação](../../docs/SMS-ATIVACAO.md).

| Operação | Comando |
| --- | --- |
| Diagnóstico | `gf-clientes estado clinica` ou `gf-clientes logs clinica --seguir` |
| Atualizar a partir de checkout limpo | `gf-clientes atualizar clinica` ou `gf-clientes atualizar --todos` |
| Pausar e reabrir | `gf-clientes suspender clinica` e `gf-clientes retomar clinica` |
| Backup manual ou agendado | `gf-clientes backup clinica` ou `gf-clientes backup --todos` |
| Remover | `gf-clientes remover clinica --confirmar clinica` |
| Repôr redes dos clientes | `gf-clientes redes` |

Execute os comandos com sudo. `atualizar.sh --plataforma <cliente|--todos>` usa o mesmo procedimento. A atualização prepara as imagens, responde 503 durante a manutenção, verifica a cópia quiescente, migra e valida o novo serviço com os envios em pausa. Uma falha de migration ou saúde repõe a base verificada, as chaves e a imagem anterior. O lote para no primeiro erro. Se falhar a reativação das entregas depois de validada a nova revisão, o serviço fica em manutenção para investigação, preservando o estado que o fornecedor possa ter recebido. Interrupções por sinal (Ctrl+C, SIGTERM, SIGHUP) seguem a mesma recuperação por fase que uma falha.

Feche o túnel Admin antes de operar sobre o cliente. Se `estado` indicar uma operação pendente, leia `clientes/<cliente>/operation` e verifique a revisão, as bases temporárias `_stage` e `_previous`, o estado do Compose e as cópias antes de intervir. Preserve a base e as chaves anteriores até confirmar a revisão válida. Só retire o marcador depois de reconciliar ficheiros, base, rota e contentores. `remover` exige confirmação e uma cópia final verificada. O arquivo cifrado continua disponível depois de remover a base, os papéis e os ficheiros ativos do cliente.

O PostgreSQL e o Caddy da plataforma são ligados a cada rede de cliente com `docker network connect`, fora do Compose. Recriar esses contentores — por exemplo `docker compose -f compose.plataforma.yaml up -d` depois de mudar a imagem ou a configuração — remove as ligações e deixa os clientes inacessíveis. `gf-clientes redes` repõe todas as ligações de forma idempotente (o instalador já o executa); depois de qualquer recriação manual dos serviços partilhados, corra-o e confirme os hostnames.

### Admin por SSH

Use autenticação por chave e registe previamente a chave do servidor em `known_hosts`, verificando a impressão digital por um canal de confiança. Autorize sudo não interativo para os comandos Admin necessários ao operador. Para contas dedicadas a um cliente, limite também o encaminhamento SSH a `PermitOpen 127.0.0.1:<porta-admin>`. Configure `ClientAliveInterval 30` e `ClientAliveCountMax 3` no sshd para detetar ligações interrompidas.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Painel-Admin-VPS.ps1 -Servidor operador@vps.exemplo.pt -Cliente clinica -ConfiarCertificado
```

`-ConfiarCertificado` é opcional e obtém através do SSH verificado apenas o certificado público da CA Admin da plataforma (`admin-ca.crt`, restringido por `nameConstraints` a `localhost`/`127.0.0.1`/`::1`). Cada cliente tem um certificado servidor próprio (`CA:FALSE`, em `clientes/<cliente>/admin-tls.pfx`); a chave privada da CA permanece no host (`0600` root) e nunca é montada em contentores. Com `-Cliente`, o script abre `/admin/metrics` (na plataforma partilhada não existe contentor `backup` nem agente em `/admin/backups`, pelo que as cópias correm via `gf-clientes backup`; a retenção automática de erros `Retention__PlatformErrorDays` do Admin só executa enquanto o contentor efémero estiver aberto). A janela `scripts/Painel-Admin-VPS.cmd` (`Painel-Admin-VPS-App.ps1`) também aceita o campo opcional **Cliente** para abrir o painel na plataforma partilhada. A consola mantém o túnel durante a sessão. Feche-a ou prima Ctrl+C ao terminar. A sessão Admin tem um limite de quatro horas. Para parar manualmente o serviço, use `gf-clientes admin-fechar clinica`. Sem `-Cliente`, o script usa o painel da instalação única.

### Cópias e restauro

Agende na VPS `/opt/gabineteflow/deploy/vps/gf-clientes backup <cliente>` por cliente, com horários desencontrados e alerta para falhas ou ausência de cópias (`backup --todos` continua para os restantes clientes se um estiver bloqueado ou falhar, devolvendo código de erro no final). Feche sessões Admin antes da janela de cópia. A plataforma escreve em `backups/<cliente>`. Copie os arquivos cifrados para outro sistema e ensaie o restauro com a chave privada separada. A retenção local é manual. Controle o espaço e elimine cópias antigas apenas depois de verificar uma cópia recuperável mais recente.

Para restaurar a mesma instância, decifre uma cópia própria numa área privada em RAM na máquina de recuperação. Envie o arquivo apenas depois de age devolver sucesso:

```bash
umask 077
plain=$(mktemp /dev/shm/gf-restore.XXXXXXXX)
trap 'rm -f -- "$plain"' EXIT
age --decrypt -i /caminho/identidade-age copia.tar.gz.age > "$plain" &&
    ssh -T -o BatchMode=yes -o StrictHostKeyChecking=yes operador@vps.exemplo.pt \
        'sudo -n /opt/gabineteflow/deploy/vps/gf-clientes restaurar clinica --confirmar clinica' < "$plain"
```

O restauro testa o dump, verifica a compatibilidade de migrations (`--check-migrations`) e conserva uma cópia verificada do estado atual antes da troca. Com os envios em pausa, põe em quarentena todos os SMS pendentes ou em processamento da cópia, incluindo os agendados para o futuro, e os aniversários falhados que poderiam ser reagendados. Todos podem ter sido enviados após o ponto de cópia. A quarentena conserva os IDs e apresenta esses SMS como «Por confirmar». Valide a aplicação, os dados e a conta original e reconcilie os resultados com o fornecedor.

`gf-clientes retomar clinica --confirmar-envios --periodo-reconciliado` repete a proteção enquanto a pausa do restauro estiver marcada. Antes disso exige uma imagem que reconheça `GF_SMS_RESTORE_BLOCK_THROUGH` (rótulo `pt.gabineteflow.sms-restore-block`); com uma revisão anterior, atualize primeiro o cliente. Se a revisão não suportar a operação ou a base recusar a atualização, a retoma dos envios fica bloqueada. Os SMS em quarentena continuam fora da fila após a retoma e podem ser reconciliados pela referência original. A ausência de registo na pesquisa mantém o resultado por confirmar.

### Retoma de SMS após restauro

O restauro mantém todos os envios automáticos em pausa, mesmo quando a cópia é anterior à criação dos SMS enviados. A quarentena só cobre as linhas que sobreviveram na cópia; não prova ausência de envios no período perdido.

Antes de retomar, o operador identifica o ponto da cópia e o instante do restauro, conserva a base anterior protegida e reconcilia **todo esse período** com os registos do fornecedor e a base preservada, por empresa/paciente/evento anual e pelas referências de envio. Deve impedir o reenvio dos eventos já submetidos, incluindo os ausentes na cópia; resultados incertos continuam bloqueados. Sem prova suficiente, manter a pausa.

O mesmo restauro perde recusas, alterações de contacto e apagamentos registados depois da cópia. Rever esses atos na base preservada e nos registos disponíveis e reaplicá-los pelos percursos suportados antes de reabrir; não existe uma nova fonte automática de consentimento. Sem conseguir resolver este risco, manter a pausa.

Só depois dessa revisão executar `gf-clientes retomar clinica --confirmar-envios --periodo-reconciliado`. A opção adicional confirma explicitamente a reconciliação do período e a revisão de recusas/apagamentos; `--confirmar-envios` sozinho recusa levantar a pausa. A retoma normal sem confirmação reabre a aplicação mantendo os envios em pausa. A quarentena existente permanece e nunca autoriza reenvio automático.

O bloqueio `GF_SMS_RESTORE_BLOCK_THROUGH` fica persistido na configuração e não é removido na retoma nem nas atualizações. Impede novos aniversários cuja janela começa às 12:00 e novos lembretes SMS cuja hora de envio seja anterior ou igual ao instante do restauro. O motivo fica no resultado da automação ou no evento técnico do planeador. Como os arquivos atuais não fornecem um ponto de cópia validado, o intervalo protegido começa conservadoramente no passado, abrangendo todo o período perdido; janelas posteriores continuam elegíveis. Um valor inválido bloqueia o planeamento destas duas automações.

Não existe nesta versão importador de exceções reconciliadas. Não apagar nem reduzir o bloqueio para recuperar envios: os eventos abrangidos ficam para contacto manual. A confirmação só levanta a pausa geral, após reaplicar recusas e anonimizações pelos percursos suportados e verificar a conta original. Sem evidência suficiente, manter a pausa.


O comando recusa uma cópia de outra instância, mesmo que tenha o mesmo slug. Para ensaiar recuperação numa VPS nova, crie e suspenda um cliente com o mesmo slug, confirme a proveniência do arquivo autenticado e reponha `instance`, `data-protection.pfx` (com dono `0:1654` e modo `640`, também reaplicados por `gf-clientes restaurar`), a password desse certificado e a chave de hash dos destinatários a partir do arquivo. Preserve os novos logins PostgreSQL e o `admin-tls.pfx` do destino. Restaure com o comando acima e verifique login, chaves e integrações antes de reabrir.

### Migração manual da VPS de produção

Planeie um ensaio com dados sintéticos e obtenha autorização para o corte. Reserve uma janela sem escritas e mantenha pausadas as entregas até à decisão de abrir o serviço. A reversão abaixo é imediata **até** reabrir escritas no destino.

1. Confirme a revisão, os volumes, as contas e os certificados da instalação única. Configure um destinatário age e faça uma cópia cifrada com `backup.sh`. Copie-a para fora da VPS e valide a decifragem, o restauro isolado do dump e as chaves. Proteja também os temporários do procedimento legado e o sistema de ficheiros de origem.
2. Prepare a plataforma num destino separado, ou confirme na mesma VPS que as portas e redes ficarão livres assim que parar o projeto original. Pare as escritas na origem (`docker compose stop proxy app admin backup`, no projeto `gabineteflow-vps`) e faça a cópia quiescente final com o PostgreSQL original ligado. Preserve o checkout, o `.env` e todos os volumes originais. Na mesma VPS, pare também o PostgreSQL original e remova apenas os contentores e a rede do projeto se a sub-rede estiver em conflito, conservando os volumes.
3. Prepare a plataforma com volumes novos. Use um hostname de validação autorizado ou restrinja o acesso público durante o ensaio. Crie o cliente com `novo` e suspenda-o. A partir da cópia autenticada, preserve o certificado de Data Protection, a sua password, a chave de hash dos destinatários e a configuração de integrações e email aplicável. Mantenha os três novos logins e respetivas passwords. Não arranque com entregas ativas.
4. Num diretório privado em RAM, construa um arquivo com `instance` e `cliente.env` do destino, `data-protection.pfx` da origem já instalado no destino, `database.dump` da cópia final e `keys/` extraído de `data-protection-keys.tar.gz`. Crie o arquivo com `tar -C "$work" -czf - instance cliente.env data-protection.pfx database.dump keys` e passe-o a `gf-clientes restaurar <cliente> --confirmar <cliente>`. Aplique permissões `0640`, dono `0:1654`, ao certificado instalado. O dump conserva IDs, empresas e contas da origem. Use as credenciais Admin já existentes.
5. Limite o acesso externo ao destino durante a validação e use `retomar` sem confirmar envios. Valide HTTPS, revisão, login Admin pelo túnel, IDs dos gabinetes, acesso de líder e equipa, marcações e leitura das integrações. Mude o hostname/DNS se necessário, valide de novo e só então reabra escritas e entregas. Se falhar antes da reabertura, pare o cliente e a plataforma, reponha DNS se alterado e arranque o projeto original com a configuração e volumes intactos. Depois de reabrir escritas, trate qualquer reversão como nova migração com reconciliação.

### Aceitação em VPS

Prove com dois clientes sintéticos que cada hostname serve a revisão correta, que os três logins de um cliente não conseguem ligar à base do outro e que os cookies e chaves de integração de um cliente falham no outro. Verifique 80/443 por fora, o Admin em loopback durante a sessão SSH e o seu encerramento após perda da ligação. Ensaie falhas de migrations e de saúde durante o lote, cópia externa, restauro isolado e reversão do corte. O teste local `bash deploy/vps/tests/gf-clientes-test.sh` usa serviços simulados e não arranca contentores.

Referencias de implementacao: [repositorio apt oficial do Docker](https://docs.docker.com/engine/install/ubuntu/), [HTTPS automatico do Caddy](https://caddyserver.com/docs/automatic-https), [proxy e forwarded headers do ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0).

## Publicação exata e healthchecks

`publicar.sh` recebe um arquivo da revisão Git exata em `/opt/gabineteflow/.releases/<sha>.tar.gz`, extrai uma pasta nova e liga configuração/certificados/backups persistentes. A conta de publicação precisa de escrita nessa área e autorização `sudo -n`; é uma permissão para publicar código. Verificar host/utilizador e chave SSH por canal confiável, com known_hosts e verificação estrita. Não aceitar automaticamente uma chave lida da rede.

Só há sucesso após `/health/live` devolver a revisão esperada (`Deployment:Revision`/`DEPLOY_REVISION`). `.releases/current` aponta à publicação verificada. Inspecionar uma extração falhada e publicar uma nova revisão; não reutilizar silenciosamente uma pasta parcial. A retenção usa `RELEASE_KEEP` (5 por omissão), preservando a publicação atual.

`/health/internal-ready` é só HTTP em loopback interno, antes da autenticação/redirecionamento; 200 com BD acessível, 503 sem BD, 404 nos restantes acessos/métodos. Caddy bloqueia a rota pública. `/health/ready` exige autorização administrativa.

A opção `--check-migrations` é de leitura: 0 para esquema atual, 2 para migrations pendentes e 3 para histórico desconhecido; reconhece o histórico partilhado com Admin. Uma falha depois de iniciar migrations não repõe automaticamente um esquema anterior.

O CSS Admin é local (`/css/admin.css`, gerado por `npm run build:admin`). Scripts autorizados pelo servidor usam nonce por resposta/CSP; não acrescentar CDN ou handlers inline para contornar a política. Aceitação real em [ESTADO-PRODUTO.md](../../docs/ESTADO-PRODUTO.md).
