# Testar localmente como em produção

Com Docker Desktop aberto, na raiz do projeto:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1
```

Compila o mesmo Dockerfile da VPS, corre ASP.NET em `Production`, aplica migrations e inicializa o primeiro administrador apenas se a base estiver vazia. Angular compilado, API, PostgreSQL e proxy HTTPS ficam em containers. Não exige Node.js ou SDK .NET no Windows. O primeiro build requer Internet.

Abra **https://localhost:8443**. Utilizador inicial `admin`, password gerada em `.local/local-prod/.env`. Não é a conta da base de desenvolvimento. Dados e chaves persistem em volumes do projeto `gabineteflow-local-prod`; a base de desenvolvimento não é alterada. O PostgreSQL desta stack está em `127.0.0.1:55433`. Aplicação e base só são publicadas em loopback.

O HTTPS usa uma autoridade local do Caddy. Para confiar nela neste utilizador Windows, depois do arranque:

```powershell
docker compose --env-file .local/local-prod/.env -f deploy/local/compose.yaml cp proxy:/data/caddy/pki/authorities/local/root.crt .local/local-prod/caddy-root.crt
certutil -user -addstore Root .local/local-prod/caddy-root.crt
```

Confirme o pedido do Windows e reabra o navegador. Este passo instala apenas a autoridade desta stack no utilizador atual. Não é o certificado público usado na VPS.

```powershell
# Recompilar e arrancar depois de alterar o código
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1
# Estado, logs ou parar, conservando os dados
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1 -Action Status
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1 -Action Logs
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1 -Action Stop
```

Conserve `.local/local-prod` e os volumes entre arranques. Não use `down -v` para parar. Este ambiente isolado serve testes; não substitui backups e operação da VPS.

## XD no computador Windows

Opcionalmente, passe `-XdProfile caminho/privado.json`, com `ConnectionId` estável, `CustomerEntityType: 0` e `ConnectionString` de uma conta de leitura. Dentro do container, o Windows é **host.docker.internal**, não `localhost`. A conta MariaDB e a escuta do servidor têm de permitir a ligação pela rede Docker. O script não altera o XD nem abre portas no Windows. As credenciais ficam apenas no `.env` privado; o acesso pela rede Docker ainda precisa de ser validado.

Para desenvolver com recarregamento rápido, use o PostgreSQL do `compose.yaml` da raiz e os scripts locais existentes. Para validar uma entrega, use esta stack completa. São bases independentes.
