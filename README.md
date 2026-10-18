# GabineteFlow

Para testar no Windows com a mesma imagem da VPS, execute `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Local-Prod.ps1` e abra `https://localhost:8443`. A stack usa modo Production e uma base isolada. Instrucoes, credenciais, HTTPS local e comandos de paragem em [deploy/local/README.md](deploy/local/README.md).

## Instalar numa VPS e usar pela web

Numa VPS Ubuntu/Debian, com o dominio apontado para o servidor e portas 80/443 livres, copie o projeto e execute:

```bash
sudo bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

O instalador prepara Docker, aplicacao, PostgreSQL, HTTPS e backup diario. Depois os utilizadores abrem o dominio no navegador. As instrucoes de atualizacao, credenciais, backups e restauro estao em [deploy/vps/README.md](deploy/vps/README.md). Nao e necessario instalar a aplicacao nos computadores dos utilizadores.

## Versao Windows self-contained

Para gerar o pacote de distribuicao, os programadores podem executar `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Publicar-Windows.ps1`. Cria `.local/GabineteFlow-self-contained-win-arm64.zip` ou `win-x64.zip`, conforme a arquitetura do computador, com a interface compilada e o runtime .NET incluido. Use `-Runtime win-x64` para escolher outra arquitetura. Este passo e interno; o utilizador so precisa do instalador.

No computador de destino, extraia toda a pasta e execute `Instalar.cmd` uma vez. Depois abra pelo atalho **GabineteFlow** no Ambiente de Trabalho. Este pacote dispensa .NET, SDK, Node.js e codigo-fonte no destino; continua a requerer Docker Desktop/PostgreSQL e a abrir no navegador. O certificado HTTPS e criado localmente com ferramentas do Windows. O instalador do pacote nao recompila a aplicacao.

A publicacao exige o SDK indicado em `backend/global.json`, Node.js e Internet para obter os pacotes de compilacao/runtime. `-SkipFrontend` reutiliza a interface ja compilada; `-Offline` exige todos os pacotes .NET previamente descarregados. O ZIP nao inclui os dados, `.env`, credenciais ou chaves locais. Numa atualizacao conserve `.env`, `app/.local` e `app/keys` do destino e o volume Docker existente.

## Windows: instalar e abrir com duplo clique

O unico ponto de entrada para instalar ou atualizar e **`Instalar.cmd`**. Depois de confirmar o arranque, cria ou atualiza o atalho **GabineteFlow** no Ambiente de Trabalho do utilizador, incluindo quando a pasta esta redirecionada para OneDrive. Conserve a pasta da instalacao; se a mover, execute o instalador na nova localizacao para atualizar o atalho. Os scripts de arranque e publicacao ficam internos em `scripts/`.

1. Execute **`Instalar.cmd`** na raiz do projeto. Instala os pre-requisitos em falta via winget (.NET 10 SDK, Node.js LTS e Docker Desktop), compila a interface e a API, inicia PostgreSQL e abre `https://localhost:7240` depois de verificar o arranque.
2. Nos proximos arranques use o atalho **GabineteFlow** no Ambiente de Trabalho. Reutiliza a compilacao existente. Para atualizar a instalacao, execute novamente `Instalar.cmd`.
3. No primeiro acesso, consulte o utilizador e password em `backend/src/GabineteFlow.Api/.local/initial-admin.json`. Se ja existem contas, continuam a ser usadas.

Requer Windows 10/11 com virtualizacao/WSL 2 para Docker Desktop e Internet na instalacao. O Windows pode pedir autorizacao para instalar programas e confiar no certificado HTTPS local. Se Docker pedir um reinicio, reinicie e execute `Instalar.cmd` novamente. Conclua a configuracao inicial do Docker Desktop quando solicitado.

Mantenha a consola aberta enquanto usa a aplicacao; Ctrl+C termina a API. PostgreSQL permanece em Docker, com dados persistentes. Conserve o `.env` original: o instalador so gera uma password de base de dados quando o ficheiro ainda nao existe. Registos do ultimo arranque: `.local/windows/aplicacao.log` e `.local/windows/erros.log`. Para parar PostgreSQL execute `docker compose stop` na raiz; para o voltar a abrir use o atalho GabineteFlow.

Este arranque destina-se a uso local no proprio computador, usa o modo Development e nao instala um servico Windows. Opcoes de consola: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Windows.ps1 -Rebuild -NoBrowser`.

A compilacao .NET usa uma pasta nova em `.local/windows/build/` em cada instalacao, para evitar conflitos de permissoes ou ficheiros bloqueados nas pastas `obj`/`bin` do Visual Studio.

Para popular a aplicacao local com dados ficticios de demonstracao, com a API em execucao e Python instalado, execute `python scripts/Popular-Demo.py`. Cria 6 servicos, 4 profissionais, 18 pacientes e ate 70 marcacoes entre anteontem e os proximos quatro dias. Reutiliza os registos Demo existentes, ignora horarios em conflito e conserva os restantes dados. Usa as credenciais iniciais locais (ou pede credenciais se o ficheiro nao existir) e aceita o certificado de desenvolvimento exclusivamente em `https://localhost:7240`. Resumo em `.local/demo-resumo.json`.

Primeira vertical slice da plataforma operacional para gabinetes. ASP.NET Core 10, PostgreSQL 18, EF Core 10 e integração XD exclusivamente de leitura. O XD mantém responsabilidade pela faturação.

## Estrutura

```text
GabineteFlow/
  backend/
    src/                    # Domain, Application, Infrastructure, Api
    Tests/
      Domain.Tests/         # Entidades e invariantes; só referencia Domain
      Application.Tests/
        Unitarios/          # Serviços isolados com Moq, padrão AAA
        Integracao/         # HTTP, modelo EF e persistência PostgreSQL
    scripts/
    GabineteFlow.slnx
    Directory.Build.props
    global.json
  frontend/                 # Angular
  docs/
  .github/workflows/
  compose.yaml              # PostgreSQL local
```

Executar comandos .NET dentro de `backend/` e comandos npm dentro de `frontend/`. O Compose continua na raiz para conservar a identidade e o volume da base de dados de desenvolvimento.

O backend segue a organização descrita em [Arquitetura](docs/ARQUITETURA.md): domínio encapsulado sem frameworks, aplicação dependente apenas do domínio, repositórios e mapeamentos EF na infraestrutura e controllers finos na API.

## Entregue nesta iteração

- Identity com contas próprias, papéis Admin/Reception/Practitioner, cookies seguros, antiforgery, lockout e limite de tentativas de login.
- Criar/pesquisar pacientes; importar ou associar cliente XD mediante leitura e unicidade da referência externa.
- Configurar serviços e profissionais (Admin), sem serviços hardcoded.
- Criar/consultar marcações, preço e duração fixados, agenda por intervalo.
- Confirmar, concluir, cancelar, marcar falta e reagendar, com ETag/If-Match e auditoria.
- PostgreSQL com migrations, FKs por gabinete, exclusão de horários concorrentes de paciente/profissional e idempotência de criação de marcação.
- Consulta de marcação com enriquecimento XD opcional; o histórico local permanece disponível durante falha XD.
- Testes de domínio e HTTP com PostgreSQL real, incluindo um novo host a ler os dados persistidos.

Esta entrega inclui API e interface Angular: login, agenda diária/semanal, visão de hoje, pacientes e configuração de serviços/profissionais. **Ainda não é o MVP comercial completo**: faltam edição completa, timeline fiscal, notificações, documentos, backups automatizados e gestão visual de contas. O plano inicial está documentado em [ANALISE-E-PLANO.md](docs/archive/ANALISE-E-PLANO.md).

Executar a interface seguindo [frontend/README.md](frontend/README.md). Para servir tudo pela API, executar `npm ci` e `npm run publish:api` na pasta frontend antes de iniciar/publicar a API. Pré-visualizações sintéticas: [computador](docs/screenshots/agenda-desktop.png) e [telemóvel](docs/screenshots/agenda-mobile.png).

## Arranque local automático

Preencher `POSTGRES_PASSWORD` no `.env` da raiz e executar:

```powershell
cd C:\projects\GabineteFlow
docker compose up -d --wait
dotnet run --project backend/src/GabineteFlow.Api
```

O perfil HTTPS usa Development. Sem ligação explicitamente configurada, a API lê o `.env` e usa PostgreSQL local na porta 55432. Aplica migrations, reutiliza o gabinete existente ou cria o primeiro. O identificador fica persistido na base de dados. Se existirem vários gabinetes, exige `Clinic:Id` explícito.

Quando não existem utilizadores, cria `admin` e gera uma password aleatória, disponível em `backend/src/GabineteFlow.Api/.local/initial-admin.json`. Este ficheiro fica fora do Git e não é servido por HTTP. Pode ser eliminado depois de guardar a password. Se `Setup:Username`/`Setup:Password` já estiverem configurados, usa esses valores. Com utilizadores existentes, não cria outra conta nem repõe passwords.

Abrir `https://localhost:7240`. Também funciona com F5 no perfil HTTPS do Visual Studio. A inicialização e configuração são automáticas no perfil de desenvolvimento. Se necessário, confiar no certificado com `dotnet dev-certs https --trust`.

Este automatismo é exclusivo de Development e pode ser desativado com `Setup:InitializeOnStart=false`. Production continua a exigir configuração e provisionamento explícitos. Configurações de ligação/ID existentes têm precedência sobre os valores locais automáticos.

## Configuração manual (PowerShell)

Pré-requisitos: SDK indicado em `backend/global.json`, Docker Desktop em execução e certificado HTTPS de desenvolvimento confiável. O utilizador da BD de desenvolvimento aplica migrations; em produção separar credenciais de migração e execução.

```powershell
Set-Location C:\projects\GabineteFlow
Copy-Item .env.example .env
# Edite .env e preencha POSTGRES_PASSWORD com uma password própria.
docker compose up -d --wait
Set-Location backend
dotnet restore GabineteFlow.slnx
dotnet build GabineteFlow.slnx -m:1 --no-restore
dotnet dev-certs https --trust

# Guarde este UUID na configuração do gabinete. Não o gere novamente a cada arranque.
$env:Clinic__Id = [guid]::NewGuid().ToString()
$env:Clinic__Name = 'Gabinete de desenvolvimento'
$env:ConnectionStrings__Clinic = 'Host=localhost;Port=55432;Database=gabineteflow;Username=gabineteflow;Password=SUBSTITUIR'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project src/GabineteFlow.Api --no-build -- --migrate

$env:Setup__Username = 'administrador'
$credential = Read-Host 'Password inicial (mínimo 12 caracteres, maiúscula, minúscula, número e símbolo)' -AsSecureString
$env:Setup__Password = [System.Net.NetworkCredential]::new('', $credential).Password
try { dotnet run --project src/GabineteFlow.Api --no-build -- --bootstrap }
finally { Remove-Item Env:Setup__Password; $credential = $null }

dotnet run --project src/GabineteFlow.Api --no-build -- --urls https://localhost:7240
```

Não commitar passwords, `.env`, configuração de clientes, chaves ou dados reais. Para arranques posteriores configurar novamente as variáveis (com o **mesmo Clinic__Id**), ou guardar configuração no mecanismo de secrets do ambiente. `--bootstrap` não altera a password de um utilizador existente. Para adicionar outra conta usar username novo e `Setup__Role=Reception` ou `Practitioner`. Não existe autorregisto público.

Na primeira slice, os três papéis podem operar pacientes e marcações do gabinete; apenas Admin configura serviços/profissionais e acede a OpenAPI/readiness. A restrição de um profissional apenas à sua agenda ainda não está implementada.

## Experimentar o fluxo

Com a API em execução, noutra consola:

```powershell
Set-Location C:\projects\GabineteFlow
.\scripts\Smoke.ps1 -Username administrador -Password (Read-Host 'Password' -AsSecureString)
```

O script cria dados identificados como demonstração, repete a criação da marcação com a mesma chave e mostra o mesmo ID. Não envia mensagens nem acede ao XD se não configurado. Para testar reinício, guarde o ID, reinicie a API, autentique novamente e consulte `/api/appointments/{id}`. Os testes automatizados também verificam persistência através de outro host independente.

Health público: `GET /health/live`. Readiness autenticado: `GET /health/ready`. OpenAPI em Development, com sessão Admin: `/openapi/v1.json`.

## Contrato HTTP resumido

As listas de gestao usam `GET /api/patients/page`, `/api/services/page` e `/api/practitioners/page`, com `query`, `page` (1 por omissao) e `pageSize` (10 por omissao, maximo 100). A resposta inclui `items`, `page`, `pageSize`, `totalCount` e `totalPages`; os totais respeitam a pesquisa e o gabinete autenticado. Uma pagina acima da ultima e ajustada para a ultima existente; sem resultados, a pagina e 1 e o total e 0. Pesquisa acima de 100 caracteres, pagina fora de 1–10000 ou tamanho fora de 1–100 devolvem 400. As paginas de servicos/profissionais exigem Admin. As rotas anteriores que devolvem arrays mantem o contrato para seletores e integracoes existentes.

Na interface, pacientes, servicos e profissionais mostram 10 registos por pagina, com pesquisa e navegacao no topo. Os formularios de novos servicos/profissionais abrem acima das listas, a partir dos botoes do cabecalho.

1. `GET /api/auth/csrf`, guardar cookie e `token`.
2. `POST /api/auth/login` com JSON `username/password`, cookies e header `X-CSRF-TOKEN`.
3. Voltar a obter token CSRF após login, pois está ligado à identidade autenticada.
4. Todas as mutações `/api/*`, incluindo logout, requerem cookie de sessão e header CSRF. Não usar apenas bearer token; esta aplicação usa cookies.

| Operação | Endpoint |
|---|---|
| Identidade / logout | GET /api/auth/me; POST /api/auth/logout |
| Pacientes | GET /api/patients?query=…&page=1; POST /api/patients; GET /api/patients/{id} |
| Importar cliente XD | POST /api/patients/import-from-xd `{ "customerId": 123 }` |
| Ligar paciente existente | PUT /api/patients/{id}/xd-reference `{ "customerId": 123 }` |
| Serviços | GET/POST /api/services |
| Espaço de trabalho | GET/PUT /api/workspace (alteração apenas Admin) |
| Profissionais | GET/POST /api/practitioners |
| Criar marcação | POST /api/appointments com Idempotency-Key único por intenção |
| Consultar | GET /api/appointments/{id}?enrichXd=true |
| Agenda | GET /api/appointments?from=2026-10-02T00:00:00Z&to=2026-10-03T00:00:00Z&patientId=… |
| Estados | POST /api/appointments/{id}/confirm, /complete, /cancel, /no-show |
| Reagendar | POST /api/appointments/{id}/reschedule `{ "startsAt":"2026-10-03T15:00:00+01:00", "durationMinutes":45 }` |
| Capacidades XD | GET /api/integrations/xd/capabilities |
| Pesquisa XD | GET /api/integrations/xd/customers?query=Jo&afterId=0 |

Criação de marcação:

```json
{
  "patientId": "UUID",
  "serviceId": "UUID",
  "practitionerId": "UUID",
  "startsAt": "2026-10-02T15:00:00+01:00",
  "durationMinutes": 45,
  "expectedPrice": 35,
  "administrativeNotes": "Observações exclusivamente administrativas"
}
```

Duração e preço são opcionais: usam o serviço e ficam fixados na marcação. Horas sem offset são rejeitadas. Listagem de agenda devolve sobreposições no intervalo, não apenas marcações cujo início cai nele; máximo 32 dias/1000 resultados. Pacientes: 30 resultados por página. Não introduzir conteúdo clínico nas observações.

Alterações exigem `If-Match: "1"` com a versão recebida no ETag. 409 indica conflito de horário/referência/chave; 412 indica versão antiga; 503 indica dependência indisponível. Problemas usam ProblemDetails sem exceções/SQL. O ID de gabinete é resolvido no servidor e validado na sessão.

Idempotency-Key é isolado por gabinete/utilizador, usado para criar marcações; repetição retorna 200 e `Idempotency-Replayed: true`, com o mesmo ID e estado **atual** da marcação. Payload diferente com a mesma chave dá 409. Os registos são conservados nesta slice; ainda não existe limpeza automática. Estado final não pode ser alterado/reagendado no fluxo normal. Cancelamento liberta horário; consultas concluídas mantêm ocupação histórica.

## Ligação XD real

Configurar apenas depois de disponibilizar acesso autorizado **SELECT-only**, preferencialmente a cópia de teste:

```powershell
$env:Xd__ConnectionId = 'UUID-ESTAVEL-DESTA-INSTALACAO'
$env:Xd__CustomerEntityType = 'TIPO-VALIDADO-NO-CATALOGO-ENTITYTYPES'
$env:Xd__ConnectionString = 'Server=SERVIDOR;Database=BASE_XD;User ID=UTILIZADOR_LEITURA;Password=SEGREDO;SslMode=VerifyFull'
```

Não assumir `EntityType=1`. Escolher o valor da instalação. Configurar TLS/certificados conforme o servidor. O adaptador usa apenas as colunas verificadas no legado: `entities.Id/KeyId/Name/BusinessName/Vat/Email1/MobilePhone1/Phone1/Inactive/EntityType`. Limita pesquisa a 30 linhas, tempo de conexão/comando a 3 segundos e usa transação read-only. Não cria tabelas, não chama migrations no XD e não escreve em entities/CRM.

`ConnectionId` identifica uma instalação/empresa; não o reutilizar para outra BD. Guardamos Id e KeyId e rejeitamos enriquecimento se a identidade divergir. A pesquisa exclui inativos; consulta por ID permite distinguir inativo de ausente. Importação/ligação rejeita inativo, desaparecido ou XD indisponível. NIF divergente impede ligação silenciosa. Não existe fusão automática por nome/telefone/email.

Sem configuração: capacidades desativadas e operações XD devolvem 503, não listas vazias fictícias. `Configured/CustomerRead` representam configuração presente, não uma garantia de conectividade. Enriquecimento devolve `Available`, `Inactive`, `Missing`, `Unavailable`, `NotConfigured`, `NotLinked`, `NotRequested`, `ConnectionMismatch` ou `IdentityMismatch`. `LastVerifiedAt` é a data da associação, não um checkpoint de sincronização. Nenhuma sincronização periódica está implementada nesta slice.

**Validação pendente:** teste de compatibilidade contra a edição/versão XD do gabinete, permissões SELECT-only e leitura dos identificadores reais. Os testes simulam respostas/falhas XD de forma controlada; o adaptador de produção é MySqlConnector real, sem fallback para mocks. Faturas, recibos e PDF permanecem desativados.

## Testes

```powershell
# Servidor exclusivo de testes; o utilizador precisa de CREATE DATABASE.
$env:GABINETEFLOW_TEST_POSTGRES = 'Host=localhost;Port=55432;Database=postgres;Username=gabineteflow;Password=SUBSTITUIR'
Set-Location C:\projects\GabineteFlow\backend
powershell -NoProfile -ExecutionPolicy Bypass -File ..\scripts\Testes.ps1
# Todas as suites, incluindo Angular e ponta a ponta com Edge:
powershell -NoProfile -ExecutionPolicy Bypass -File ..\scripts\Testes.ps1 -Todos
```

O script compila a solução e executa todos os projetos de testes numa pasta própria (`.local/tests`), sem substituir DLLs bloqueadas pelas APIs em execução. Se a variável não estiver definida, usa o PostgreSQL local do compose, obtendo a palavra-passe do `.env`; sem ambas as configurações, termina com instruções. Não inicia nem termina APIs.

Cada execução usa artefactos próprios dentro de `.local/tests/<id>`, evitando colisões entre builds paralelos. Com `-Todos`, executa ainda os testes Angular e os dois cenários Playwright: requer Node, Python, Edge e o PostgreSQL local do compose. Apenas essa etapa inicia uma API isolada numa porta temporária e uma base descartável, terminando a instância e eliminando a base no final; integrações XD/SMS/email permanecem desativadas.

A resolução da ligação pertence aos próprios projetos de testes, pelo que `dotnet test` direto e execução pela IDE usam a mesma configuração: variável explícita primeiro, depois `.env` do repositório apenas para o servidor local. Não são lidas ligações da aplicação ou de produção. O PostgreSQL precisa de estar disponível; cada fixture continua a trabalhar numa base descartável própria.

As fixtures criam bases descartáveis com nomes únicos, aplicam migrations, testam HTTP/Identity/PostgreSQL e eliminam apenas essas bases. Nunca usar credenciais XD nesta variável. Os testes HTTP do Admin também exigem PostgreSQL. CI fornece PostgreSQL e executa todos. Para compilar diretamente a solução em `bin/obj`, parar primeiro as APIs nos respetivos terminais; o Windows não permite substituir os executáveis/DLLs em utilização.

Testes incluem: conflitos concorrentes de paciente/profissional, marcações contíguas, cancelamento, ETag obsoleto, reagendamento e rollback, repetição concorrente da mesma chave, isolamento de gabinete, associação/importação XD concorrente, indisponibilidade XD, CSRF e permissões, persistência num novo host e snapshot de preço.

## Operação e próximos passos

Esta entrega não foi instalada como serviço de produção. Para piloto: certificado válido, contas individuais, PostgreSQL protegido, backups/restauro ensaiados, segredo de execução sem DDL, chaves Data Protection persistentes com acesso restrito e cifradas no deployment, logs com retenção e política de retenção de dados acordada. O compose é de desenvolvimento, não uma política de backup.

Serilog emite JSON para stdout com tipo de erro/trace e métricas das chamadas XD, sem corpos de pedidos, SQL, NIF ou contactos. Falhas operacionais não são substituídas por dados fictícios. A auditoria de mutações é persistida na transação dos dados.

Próxima entrega recomendada: timeline agregada e relação consulta/documento após validar a leitura documental XD; depois notificações duráveis, conforme plano.

Referências técnicas: [Npgsql EF Core 10](https://www.npgsql.org/efcore/release-notes/10.0.html), [antiforgery ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0).


## Formatação de código

O backend usa CSharpier com versão fixada em `backend/dotnet-tools.json`; o frontend usa Prettier com versão fixada no package-lock. As regras de indentação e UTF-8 estão em `.editorconfig`. A CI verifica a formatação antes do build.

```powershell
cd C:\projects\GabineteFlow\backend
dotnet tool restore
dotnet csharpier format .
dotnet csharpier check .

cd ..\frontend
npm run format
npm run format:check
```

As consultas da base própria usam LINQ/EF Core. O adaptador XD conserva consultas SQL parametrizadas de leitura; os bloqueios de inicialização e as constraints específicas do PostgreSQL usam SQL explícito, sem substituir as garantias de concorrência por verificações em memória.
