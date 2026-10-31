# Testar localmente como em produção

Com Docker Desktop aberto, na raiz do projeto:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1
```

Compila as imagens da API e do Admin, corre ASP.NET em `Production`, aplica as migrations de ambos e provisiona o administrador do painel uma vez. Angular compilado, API, Admin, PostgreSQL e proxy HTTPS ficam em contentores. Não exige Node.js ou SDK .NET no Windows. O primeiro build requer Internet. O modelo é o mesmo da VPS: uma empresa por instalação, com vários gabinetes.

Abra **https://localhost:7242** para configurar a empresa e o líder no painel. A conta inicial do painel é `admin`, com a password `ADMIN_PASSWORD` de `.local/local-prod/.env`; repetições não repõem passwords alteradas. Depois entre com o líder na aplicação em **https://localhost:8443**, altere a password temporária e gira os funcionários e gabinetes. Não são as contas da base de desenvolvimento. Dados e chaves persistem nos volumes `gabineteflow-local-prod`; a base de desenvolvimento não é alterada. PostgreSQL está em `127.0.0.1:55433` e Admin em loopback na porta `7242`.

Para confiar no HTTPS próprio do painel, instale apenas o certificado público desta stack: `certutil -user -addstore Root .local/local-prod/admin-tls.crt`. API e Admin partilham as chaves de integração, mas têm certificados HTTPS distintos.

Uma stack antiga identificada por `CLINIC_ID` é recusada e exige migração explícita. Não elimine `.env`, certificados ou volumes para contornar a recusa: preserve os dados e prepare a conversão/restauro numa instalação isolada.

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

## XD opcional

Configure a ligação no painel, para os gabinetes da empresa, com uma conta XD só de leitura. O parâmetro antigo `-XdProfile` é recusado. Dentro do contentor, o Windows é `host.docker.internal`, não `localhost`; a conta MariaDB e a escuta do servidor têm de permitir essa ligação privada. O script não altera o XD nem abre portas no Windows. A conectividade tem de ser validada no ambiente de destino.

Para desenvolver com recarregamento rápido, use o PostgreSQL do `compose.yaml` da raiz e os scripts locais existentes. Para validar uma entrega, use esta stack completa. São bases independentes.
