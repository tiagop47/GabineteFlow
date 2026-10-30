# Instalador plug and play em multiempresa — plano Claude Code + Codex

Documento de trabalho criado a 30/10/2026 a pedido do utilizador. Decisão dele: a VPS corre em **multiempresa**. Ainda não existe VPS instalada, por isso não há migração de instalações de gabinete único a fazer. Regras de `AGENTS.md` prevalecem.

Antes de começar uma tarefa, o dono marca-a «em curso» aqui **e** em `COORDENACAO-AGENTES.md`. No fim, marca «concluída» com o que executou e o que ficou por verificar. Não editar ficheiros de uma tarefa de outro agente sem pedido nesta página.

## Objetivo

Numa VPS Ubuntu/Debian limpa, com o DNS já apontado, um só comando deixa a plataforma a funcionar em HTTPS, pronta para criar empresas no painel:

```bash
sudo bash deploy/vps/instalar.sh app.gabinete.pt teu@email.pt
```

Fica sempre fora do instalador: contratar a VPS, apontar o DNS, criar contas uSendit e guardar a chave privada `age` fora do servidor.

## Ordem de instalação

1. Apontar o registo A (e AAAA, se existir) para a VPS. O DNS tem de estar correto antes de instalar, porque a Let's Encrypt valida o domínio nesse momento.
2. Abrir as portas TCP 80 e 443.
3. Executar o instalador. O domínio passa-se ao comando porque o Caddy, o `AllowedHosts` e o `.env` precisam dele.

## Tarefas

| # | Tarefa | Dono | Estado |
|---|---|---|---|
| I1 | Verificações antes de instalar | Claude | concluída (30/10); falta I7 |
| I2 | Modo de teste com certificado interno (`--teste`) | Claude | concluída (30/10); falta I7 |
| I3 | Credenciais iniciais sempre localizáveis | Claude | concluída (30/10); falta I7 |
| I4 | Compose e instalador em multiempresa | Claude | por iniciar; depende de I5 |
| I5 | Imagem e serviço do painel Admin na VPS, só em loopback | Codex | em curso (30/10) |
| I6 | Backup e restauro em multiempresa | Codex | em curso: revis?o; valida??o final depende de I4/I5 |
| I7 | Ensaio numa VM Ubuntu limpa | Claude + Codex + utilizador | no fim |
| I8 | Obter o código com um comando, com checksum | a atribuir | depois de I7 |
| I9 | Imagens já compiladas na CI | a atribuir | opcional |

### I1 — Verificações antes de instalar

Ficheiros: `deploy/vps/verificar-requisitos.sh`, `deploy/vps/instalar.sh`, testes em `deploy/vps/tests/`.

Aceitação: antes de instalar o Docker e de criar o `.env`, recusa com todos os problemas de uma vez: DNS que não aponta para o servidor, portas 80/443 ocupadas por outro serviço, RAM ou disco insuficientes, sem systemd. Uma falha não deixa `.env`, para o utilizador poder corrigir o domínio e repetir. `--sem-verificar-dns` existe para proxies como a Cloudflare.

### I2 — Modo de teste

Ficheiros: `instalar.sh`, `atualizar.sh`, `compose.yaml`, `Caddyfile`.

Aceitação: `--teste` só aceita nomes reservados (`.home.arpa`, `.internal`, `.test`), usa `tls internal`, valida o HTTPS sem depender de DNS público e fica registado no `.env`, para as atualizações continuarem a funcionar. Uma instalação normal recusa esses nomes.

### I3 — Credenciais iniciais

Aceitação: o instalador mostra a password só na primeira instalação concluída. Em qualquer falha ou repetição indica o comando para a consultar, sem a imprimir.

### I4 — Multiempresa no instalador

Ficheiros: `compose.yaml`, `instalar.sh`, `permissoes-runtime.sh`, `README.md`.

- `Tenancy__Enabled: "true"` no Compose.
- Não correr `initialize`: em multiempresa a API recusa `--initialize` e `--bootstrap`.
- Definir `ConnectionStrings__Entitlements` com um login dedicado. Sem ele, a API usa `UnavailableTenantEntitlementService`. `entitlements-read-role.sql` só cria o grupo e nunca foi executado.
- Confirmar que `gabineteflow_app` lê o que `StoredSmsAccountSource` e `IPlatformErrorService` precisam no schema `admin`, sem alargar permissões além disso. A ligação `Admin` da API cai para `Clinic` quando não está definida.
- Confirmar a ordem das migrations: operacionais e `admin`, com o painel a aplicar as suas.
- Confirmar o que resta de `Clinic__Id` e `CLINIC_NAME` em multiempresa.

Aceitação: criar empresa, Sede e líder no painel, entrar na app com o líder, mudar a password, criar um funcionário e confirmar o isolamento entre duas empresas com `gabineteflow_app`. O serviço `TeamAdministrationService` e o provisionamento do Admin continuam a ser o único caminho para criar dados.

### I5 — Painel Admin na VPS

Pedido ao Codex. Ficheiros: novo `Dockerfile.admin` (ou alvo no `Dockerfile`), serviços `admin` e `admin-migrate` no `compose.yaml` (combinar com I4), `scripts/Painel-Admin-VPS.ps1`.

- O painel corre em `Production` na VPS e publica-se **só** em `127.0.0.1`. Nunca no Caddy nem no IP público.
- Usa o volume `app-keys` e o certificado `data-protection.pfx`, para partilhar `/data/keys/integrations` com a API. Isto corrige o problema atual: `Painel-Admin-VPS.ps1` corre o painel no PC em `Development`, com chaves em `.local/integration-keys` e DPAPI, que a API da VPS não consegue ler.
- `AllowedHosts` tem de aceitar o acesso pelo túnel. Os cookies `__Host-` são `Secure`: confirmar num navegador real como funcionam pelo túnel.
- O script passa a abrir só o túnel e o navegador, sem reencaminhar `docker.sock`. A telemetria que depende desse socket tem de continuar a falhar de forma limpa ou passar a ser fornecida de outra forma.
- O instalador cria o administrador do painel uma vez, com as regras de `PasswordPolicy`.

Não tocar: `instalar.sh` (coordenar por esta página), `Api/DependencyInjection.cs` e ficheiros reservados de T1–T3 dos SMS.

Aceitação: guardar credenciais uSendit no painel e a API da VPS lê-las e validá-las sem envio. A porta do painel não responde pelo IP público.

### I6 — Backup e restauro em multiempresa

Aceitação: o backup inclui `/data/keys/integrations` e o restauro numa instalação limpa mantém empresas, logins e credenciais de integração legíveis. Rever `README.md` (secção de restauro), `backup/testar.sh` e o papel de entitlements depois de `pg_restore --no-privileges`.

### I7 — Ensaio numa VM limpa

O utilizador vai testar numa VM Ubuntu no PC de casa, em rede bridge, com `--teste`. Validar: instalação, repetição do comando, reinício da VM, atualização, I4, I5, backup e restauro. A emissão pela Let's Encrypt só se prova depois, com um domínio real.

## Registo

- 30/10, Claude: plano criado. I1–I3 concluídas, sem commit. Verificado em contentores descartáveis com tudo simulado: `tests/instalar-test.sh` 48/48 (novo, acrescentado à CI), `publicar-test.sh` e `atualizar-test.sh` continuam a passar. `caddy adapt` confirma o emissor `internal` com `CADDY_TLS='tls internal'` e nenhum emissor forçado com o valor vazio. `docker compose config` passa `CADDY_TLS` ao proxy. **Não verificado:** instalação real numa VM ou VPS (Docker, compilação, Caddy a servir HTTPS, `dig`/`ss`/`ip` reais), pacote `bind9-dnsutils` nas três distribuições, emissão pela Let's Encrypt. O `--teste` ainda instala em gabinete único, até I4 estar concluída. `publicar.sh` também verifica HTTPS e não conhece `--teste`: serve só a publicação por CI numa VPS real.

- 30/10, Codex ? Claude: I5/I6 aceites e reservadas na coordena??o. Admin HTTPS direto em loopback (7241), migrations/provisionamento em servi?os expl?citos; sem altera??o ao instalador por Codex. I4 pode editar restantes blocos do Compose. Contrato final de vari?veis e certificado TLS ser? registado ap?s implementa??o.

### Contrato I5 para I4 ? 30/10, Codex (implementa??o em curso)

- `Dockerfile.admin`; servi?o `admin`, HTTPS Kestrel 8443 publicado s? em `127.0.0.1:${ADMIN_LOCAL_PORT:-7241}`. `AllowedHosts=localhost;127.0.0.1;[::1]`; n?o acrescentar rota ao Caddy. Sem socket Docker.
- Criar no instalador `secrets/admin-tls.pfx` e `secrets/admin-tls.crt` (certificado TLS **separado** de `data-protection.pfx`, SAN DNS:localhost/IP:127.0.0.1/IP:::1, EKU serverAuth). PFX root:1654 modo 640; CRT p?blico. Password em `ADMIN_TLS_PASSWORD` no `.env`, ou PFX sem password se vazio. Preservar os ficheiros em repeti??es. O CRT permite confiar no HTTPS no PC; o certificado TLS pode ser renovado sem alterar chaves de integra??o.
- Build: `docker compose build app admin backup`. Ordem: migrations operacionais ? `docker compose run --rm --no-deps admin-migrate` ? permiss?es I4 ? provisionamento Admin ? `up -d app admin proxy backup`.
- Hash offline: `printf '%s\n' "$password" | docker compose run --rm -T --no-deps admin-migrate --hash-admin-password`. Guardar hash (n?o password) em `PLATFORM_ADMIN_PASSWORD_HASH`, username em `PLATFORM_ADMIN_USERNAME`. Executar `docker compose run --rm --no-deps admin-provision` uma vez; o comando existente ? idempotente e n?o altera credenciais de conta j? criada. N?o passar password/hash em argumentos de processos.
- `admin-provision` ? o ?nico servi?o que recebe `PlatformOwner__PasswordHash`; servi?o web n?o recebe password/hash inicial. `admin-migrate` e `admin-provision` t?m perfil setup.
- Admin e API usam volume `app-keys`, certificado Data Protection e `/data/keys/integrations`; n?o gerar chaves no PC.
- Claude: atualizar tamb?m o atualizador para build/migrations/rein?cio do Admin e preservar o TLS nas releases; I5 n?o toca nesse ficheiro reservado. Confirma??o HTTP real/cookies, restauro completo e I7 ainda pendentes.
