# Instalador — plano de execução

Atualizado em 31/10/2026. Uma empresa por VPS/domínio, com vários gabinetes; sem dois modos de execução. Contrato em `INSTALACAO-EMPRESA-UNICA.md`; instruções operacionais em `../deploy/vps/README.md` e `../deploy/local/README.md`. Não repetir aqui os manuais. Reservas de ficheiros em `COORDENACAO-AGENTES.md`.

## Estado das tarefas

| ID | Entrega | Dono | Estado |
|---|---|---|---|
| I1 | Requisitos antes de instalar | Claude | implementada; falta VM |
| I2 | HTTPS interno com --teste | Claude | implementada; falta VM |
| I3 | Credenciais iniciais localizáveis | Claude | implementada; falta VM |
| I4 | Compose, migrations e permissões | Claude | implementada; aceitação completa pendente |
| I5 | Admin HTTPS só em loopback | Codex | testes locais aprovados |
| I6 | Backup e restauro com chaves/certificados | Codex | testes locais aprovados |
| I7 | Ensaio em VM Ubuntu limpa | conjunta + utilizador | pendente |
| I8 | Obter código com um comando e checksum | por atribuir | depois de I7 |
| I9 | Imagens compiladas fora da VPS | por atribuir | opcional; Actions retirado por decisão do utilizador |
| I10 | Ligação privada ao XD | por atribuir | proposta, por implementar |
| I11 | Publicação/avisos para várias VPS | por atribuir | antes do segundo cliente |
| I12 | Retirar suporte multiempresa | Codex | implementada; testes locais aprovados |

## Contratos de aceitação

**I1–I3:** requisitos recusam todos os problemas antes de criar .env/instalar Docker: DNS, portas 80/443, RAM/disco e systemd. Exceção DNS explícita para proxies. --teste só aceita nomes reservados (.home.arpa/.internal/.test), persiste tls internal para atualizações; instalação normal recusa esses nomes. Password inicial só mostrada na primeira conclusão; falha/repetição mostra como consultá-la.

**I4/I12:** criar uma empresa, Sede e líder no Admin; entrar na app, mudar password, criar funcionário e segundo gabinete. Recusar segunda empresa, inclusive em concorrência; recusar bases antigas com várias sem escolher/apagar dados. Preservar autorização por gabinete, isolamento, módulos/subscrição e histórico. Não correr --initialize/--bootstrap. Migrations com proprietário; API com login runtime e entitlements dedicado, permissões explícitas por tabela. Testar os grants após restauro, não presumir proteção apenas pelo schema.

**I5:** Admin em Production, HTTPS 8443 publicado só em 127.0.0.1:${ADMIN_LOCAL_PORT:-7241}, sem rota Caddy nem socket Docker. HTTP só em loopback interno para healthcheck. AllowedHosts localhost/127.0.0.1/[::1]. Script Windows abre túnel/navegador, sem executar Admin no PC. Validar cookies __Host- Secure/HttpOnly/SameSite Strict e sessão após reinício.

API e Admin partilham app-keys, /data/keys/integrations e data-protection.pfx. TLS do painel é separado (admin-tls.pfx/crt, SAN localhost e loopbacks), pode renovar-se sem trocar chaves de integração. Preservar ambos e incluí-los nos backups. PFX root:1654, modo 640. Não gerar novas chaves no PC.

Ordem: build app/admin/backup → migrations operacionais → admin-migrate → permissões → admin-provision → serviços. Hash da password por stdin com --hash-admin-password; só admin-provision recebe PlatformOwner__PasswordHash. Provisionamento repetido preserva credenciais. Password inicial fica em secrets/painel-admin-inicial.txt fora dos backups/Git.

**I6:** backup inclui dados operacionais/admin, chaves recursivas de integrações, certificado Data Protection e TLS do painel. Restauro numa base limpa conserva ligações empresa/gabinetes, hashes de acesso e credenciais cifradas legíveis pela API. Reaplicar grants após pg_restore --no-privileges. Chave age privada fica fora da VPS; testar SFTP, retenção e recusa de chave do servidor alterada.

**I7:** VM Ubuntu limpa em bridge no PC, --teste; instalar, repetir, configurar empresa/equipa/vários gabinetes, atualizar, reiniciar, backup e restauro. Testar túnel SSH real e confiança TLS no PC. DNS público, portas 80/443 e Let's Encrypt só com domínio real. Não existe ainda aceitação completa numa VM/VPS.

**I10:** XD fica privado e só de leitura; proposta Tailscale com ACL só da VPS do cliente para a porta XD, WireGuard como alternativa. Configurar no painel; nunca abrir MariaDB ao público. Provar leitura de clientes/nascimento e ausência de acesso por outros dispositivos. Cifra XD implementada; validar rede dos contentores e configurar transporte seguro antes da ligação remota: o default Preferred, mantido por compatibilidade local, não garante cifra nem autentica o servidor.

**I11:** Publicação atualmente manual; GitHub Actions retirado para poupar minutos. Para várias VPS, piloto primeiro e falhas por cliente visíveis; registo de domínio/versão/último backup e alertas sem abrir painéis. Cada VPS tem chaves/destino próprios por decisão explícita. Aceitação com duas VPS de teste e deteção de indisponibilidade/backup atrasado.

## Evidência local de 31/10

- Solução e auxiliar Postman compilados sem avisos/erros; Application 343 aprovados + 1 ignorado; Admin 148; Angular direcionado 22; build frontend, ESLint alterado e lint:ui aprovados. Uma execução anterior teve HTTP 500 transitório numa marcação concorrente; repetição isolada e completa passaram, diagnóstico preservado.
- Admin real Docker/Edge: migrations, provisionamento idempotente, cookies/assets, empresa única, credenciais fictícias gravadas/lidas pela API e sessão após reinício aprovados. curl valida CA; browser ignora confiança só no contexto descartável, sem instalar CA no Windows.
- Backup: 15 verificações aprovadas, restauro real com empresa/gabinete, hashes do líder, login Admin, chaves/certificados e grants de entitlements. Teste configura 00:00 UTC via serviço Admin e espera SSH pronto, evitando depender da hora/emulação; comportamento do produto preservado.
- Scripts em contentores isolados sem rede: instalador 79 verificações, atualizador 13 cenários, publicador 3 percursos. Compose e sintaxe PowerShell/Bash verificados. Local-Prod completo e aceitação I4/I7 não executados. Ensaio multiempresa-test.sh anterior parou por limitações do próprio ambiente.

Não houve alteração da base de desenvolvimento, autenticação/envio real uSendit nem prova de Let's Encrypt. Confirmar a entrega de remoção MaxActiveUsers e revalidar TLS XD real. A correção posterior de cifra/passwords/logs está registada na coordenação. Verificações posteriores correm localmente por scripts/Validar.ps1 e hook pre-push; GitHub Actions retirado em 31/10/2026.
