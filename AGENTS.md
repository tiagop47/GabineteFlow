# AGENTS.md — GabineteFlow

Instruções para agentes de código (Codex/ChatGPT, Claude Code, Antigravity) que trabalham neste repositório. Vários agentes editam **a mesma árvore em simultâneo**: leia a secção «Coordenação» antes de tocar em qualquer ficheiro.

## O produto

### Prioridade crítica — SMS fiáveis (instrução de 29/10/2026)

- Contrato de subutilizadores recebido do utilizador: `docs/USENDIT-SUBUTILIZADORES.md`. Conta de envio limitada é **Utilizador Básico**, com username/password definidos na criação; não confundir com remetente, API key ou Gestor de Conta. Segundo o guia v2.3.2 fornecido, criação/transferências são feitas no portal e `AuthenticateUser` valida credenciais/saldo. A API já resolve a configuração Admin por organização, sem fallback global; ainda confirmar permissões/saldo/remetente reais antes do teste.

- **Plano de execução Claude + Codex:** `docs/SMS-EXECUCAO-CLAUDE-CODEX.md` (tarefas T1–T9, donos, critérios de aceitação e decisões pendentes D1–D4). Marcar a tarefa nesse ficheiro antes de começar.
- **Saldo SMS baixo (30/10):** avisar os responsáveis da empresa e o Admin antes de esgotar os créditos do subutilizador, com limiar configurável, saldo real e data de atualização. Não gastar SMS no alerta, não repetir notificações em ciclo, não apresentar saldo desconhecido como zero e não confundir créditos com quantidade garantida de mensagens. Critérios em T7; isto não aprova a política D3 de novas tentativas.
- Entrega obrigatória do produto: lembrete SMS **24 horas antes da consulta** e SMS de aniversário. Tratar como frente prioritária conjunta de Codex/Claude/AGY; consultar `docs/PLANO-SMS-CRITICOS.md` e reservar ficheiros na coordenação antes de implementar.
- **Configuração no Painel Admin (`/admin/integrations`)**: parametrização em **Integrações & Gateways**, sem edição manual de `.env` por cliente. Selecionar a empresa e guardar as credenciais do seu subutilizador, remetente, preços, limites e modo explícito Sandbox/Live. Trocar só credenciais preserva os restantes parâmetros; AuthenticateUser testa autenticação/saldo sem enviar.
- **Credenciais uSendit cifradas:** gravações Admin cifram a configuração completa com `IntegrationSecretProtection`, vinculada à organização. Admin/API partilham chaves dedicadas (`IntegrationSecrets:Path`, ou subpasta `integrations` de `DataProtection:Path`; desenvolvimento por omissão `.local/integration-keys`). Fora de desenvolvimento é obrigatório certificado. Não mudar/discardar chaves ou certificado sem migração: backups devem conservá-los. Nunca fazer fallback para JSON/conta principal se uma configuração cifrada não puder ser lida. O Admin converte JSON antigo válido no arranque sem alterar estados nem sobrescrever edições concorrentes; reiniciar primeiro API e depois Admin na primeira atualização.
- Não declarar funcionalidade pronta só por existirem classes ou testes unitários: verificar agendamento persistente, processamento após reinício, reagendamento/cancelamento, ausência de duplicados, saldo/créditos, falhas/timeout e evidência de envio/entrega com fornecedor. Distinguir «planeado», «aceite pelo fornecedor» e «entregue».
- Já existe lembrete configurável com omissão de 24h e outbox. **SMS de aniversário são exclusivamente para clientes XD e a data de nascimento vem do XD** (clarificação explícita do utilizador). Exigir ligação válida ao cliente XD e data válida; sem uma delas, não enviar. Não criar preenchimento manual de nascimento na app como alternativa para esta automação. A integração XD continua só de leitura. Implementar leitura/sincronização desse campo, preferências e rotina diária idempotente; não remover as salvaguardas existentes para conseguir um teste positivo. Esta restrição a XD aplica-se a aniversários, não aos lembretes de consultas de 24h.
- Usar fuso do gabinete para dia de aniversário; definir hora de envio e política de 29/02. Um aniversário não deve gerar múltiplos SMS ao mesmo paciente só por haver vários gabinetes. Lembretes acompanham a versão/hora atual da consulta e não devem sair após cancelamento.
- **Automáticos por defeito:** a automação «SMS de aniversário — clientes XD» deve aparecer nos Automáticos e iniciar ativada, sem exigir criação manual de campanha. Este default não concede autorização de contacto ao paciente nem ativa o gateway Live: só enviar com cliente XD/data/contacto/autorização válidos e gateway/créditos disponíveis. Mostrar claramente se o envio está impedido por configuração ou elegibilidade.
- Preservar preferências/autorização do paciente, contactos válidos e isolamento por empresa. A prioridade de implementar não autoriza mensagens a quem recusou, nem envios de teste a pacientes reais. Credenciais/telefones fora de logs e Git.
- uSendit: no percurso de contas Admin por empresa, o saldo do fornecedor é a autoridade e não exige duplicar plafond na carteira interna. A carteira interna continua no percurso legado. **CreateAccount não prova suporte a subutilizadores**. Não automatizar transferências/compras nem criar contas reais sem instrução concreta. A captura de saldo não prova custo por segmento, permissões nem disponibilidade da API.
- Evitar reenvio cego após timeout: o fornecedor pode ter aceite o primeiro envio. Conciliar por identificador persistente, mantendo estado desconhecido e revisão quando não for possível provar o resultado.
- **Modelo comercial SMS confirmado:** um subutilizador uSendit por cliente/empresa, com X créditos atribuídos pelo administrador conforme pagamento. O envio dessa organização usa as credenciais desse subutilizador e o remetente configurado/autorizado na uSendit. Saldo esgotado bloqueia envios dessa organização; nunca recorrer automaticamente à conta/saldo principal. A conta principal serve a gestão/provisionamento, não um saldo comum ilimitado. Confirmar as operações reais de criação/transferência suportadas pelo fornecedor antes de automatizar. Créditos são unidades de consumo por segmento, não garantir «1 crédito = 1 SMS». Não creditar duas vezes pelo mesmo pagamento nem manter saldo local fictício divergente do fornecedor.


Plataforma operacional para gabinetes/clínicas (agenda, pacientes, equipa, caixa, comunicações SMS/email, marcação online). Integração XD **só de leitura**: o XD continua responsável pela faturação. Dados de saúde de pacientes — RGPD aplica-se; nunca registe telefones, emails, NIF ou passwords em logs.

Stack: ASP.NET Core 10 (SDK em `backend/global.json`), EF Core 10, PostgreSQL 18, Angular 21, Caddy/Docker na VPS.

```text
backend/src/
  GabineteFlow.Domain/          entidades e invariantes (sem dependências)
  GabineteFlow.Application/     serviços, DTOs, PasswordPolicy
  GabineteFlow.Infrastructure/  EF Core, repositórios, migrations, Identity
  GabineteFlow.Api/             API da clínica + Angular compilado em wwwroot (https://localhost:7240)
  GabineteFlow.Admin.*/         painel da plataforma: empresas, subscrições, backups (https://localhost:7241)
  GabineteFlow.Communications/  SMS (uSendit) e email (Mailgun), outbox
backend/Tests/                  Domain.Tests, Application.Tests (Unitarios/ e Integracao/), Admin.Tests
frontend/                       Angular
deploy/vps/                     instalação e atualização na VPS (instalar.sh, atualizar.sh, publicar.sh)
deploy/local/                   stack local igual à VPS (scripts/Local-Prod.ps1)
docs/                           documentação funcional e de contratos (português)
```

## Instalador plug and play em multiempresa (decisão de 30/10/2026)

- Decisão do utilizador: a VPS corre em **multiempresa** e a instalação deve resumir-se a um comando, com o DNS já apontado. Plano, donos e critérios: `docs/INSTALADOR-EXECUCAO-CLAUDE-CODEX.md` (I1–I9). Marcar a tarefa nesse ficheiro antes de começar.
- O painel Admin nunca é publicado na Internet: corre na VPS só em loopback e abre-se por túnel SSH. Não pôr credenciais SMS de produção no painel que corre no PC com `scripts/Painel-Admin-VPS.ps1`: a API da VPS não partilha essas chaves.

## Dois modos de execução — importante

- **Multiempresa** (`Tenancy__Enabled=true`): é o modo do `dotnet run` em dev (`Properties/launchSettings.json`) e o modo decidido para a VPS (ainda por implementar, I4). Empresas, gabinetes e o **líder** são criados no painel Admin; o líder cria os funcionários na app (`/api/team/members`). A API **não** cria utilizadores ao arrancar.
- **Gabinete único** (`Tenancy__Enabled=false`): é o modo atual do `deploy/vps/compose.yaml`, até I4 estar concluída. `--initialize` cria o `admin`. Neste modo **não existe gestão de equipa** (`Team.Manage` só é dado a um líder em multiempresa).

Teste sempre no modo em que a funcionalidade vai ser usada.

## Modelo de Funcionários, Equipa e Agenda (Por que parecem desincronizados)

O projeto divide um «funcionário» em **cinco entidades separadas** para suportar multiempresa e multigabinete:

1. **Conta de Acesso (`AspNetUsers`)**: Utilizador e palavra-passe para autenticação (`Id`, `UserName`, `Email`). Não contém o nome completo da pessoa.
2. **Colaborador da Organização (`StaffMember`)**: Registo de RH da pessoa a nível da **empresa** (`Id`, `UserId`, `Name`, `Active`, `TransferBufferMinutes`, `Permissions`). Pertence à organização, não ao gabinete.
3. **Acesso ao Gabinete (`EstablishmentAccess`)**: Permissão de aceder a um estabelecimento com papel específico (`Leader`, `Reception`, `Practitioner`).
4. **Perfil Clínico de Agenda (`Practitioner`)**: Recurso da agenda com horários e consultas (`Id`, `ClinicId`, `Name`, `Active`). Pertence a **um gabinete específico**, não à organização.
5. **Ligação Colaborador-Perfil (`PractitionerStaffLink`)**: Tabela que liga `StaffMember` (empresa) a `Practitioner` (gabinete).

### Causas comuns de desfasamento ou aparente desincronização:

- **Líder sem agenda por omissão**: Ao criar uma organização no Admin, o líder (`LeaderUserName`) é criado apenas com conta de liderança e `StaffMember`. **Não tem `Practitioner` associado**. No ecrã Equipa aparece como `Líder da organização · Sem agenda neste gabinete` e **não aparece no dropdown nem nas colunas da Agenda**. Para realizar consultas, tem de clicar em «Ativar a minha agenda» no ecrã Equipa.
- **Receção sem agenda**: Um colaborador com papel `Reception` (ex.: rececionista) existe na equipa, mas **não dá consultas nem tem perfil clínico**. Aparece na lista da Equipa como «Sem agenda neste gabinete» e **nunca deve aparecer na Agenda**.
- **Divergência de contagem Equipa vs Agenda**: Na Equipa aparecem todos os membros da empresa (médicos, receção, líder). Na Agenda (`TeamPractitioners.Active`) aparecem **apenas** profissionais com perfil ativo associados àquele gabinete (ou com consultas no intervalo). Ter 6 pessoas na equipa e 4 na agenda é o comportamento correto quando 2 não dão consultas nesse gabinete.
- **Âmbito por Gabinete**: Um médico com agenda no «Porto — Boavista» não tem agenda em «Lisboa — Chiado» até que lhe seja atribuído o gabinete no ecrã de Equipa.
- **Nome vs Nome de Acesso (Username)**: O ecrã Equipa exibe `Nome Humano` em destaque (`<strong>`) e `username` em subtítulo (`<span>`). Se a conta foi criada pelo Admin sem nome humano, o username é usado como fallback inicial. Se um utilizador for criado com username genérico (ex.: `trabalhador`) ou o nome for editado para um identificador, os campos parecem trocados se não for lida a etiqueta.
- **Perfis órfãos de legado**: Inserções antigas ou testes que criavam `Practitioners` sem conta nem colaborador deixavam perfis fantasma na BD com consultas. A regra atual é: novas marcações só para perfis com colaborador ativo ligado (`TeamPractitioners.Active`). Perfis órfãos só surgem na agenda para visualização histórica de consultas passadas.


## Comandos

```powershell
# PostgreSQL de dev (contentor dev_gabineteflow, 127.0.0.1:55432)
docker compose up -d

# Backend
dotnet build GabineteFlow.slnx
dotnet test backend/Tests/Application.Tests --filter "FullyQualifiedName~Team"

# Frontend (pasta frontend/)
npm test            # Vitest
npm run lint        # ESLint
npm run lint:ui     # tokens/guidelines de UI (strict)
npm run format:check
npm run build

# Formatação C# (exigida pela CI)
dotnet tool restore; dotnet csharpier check .
```

- Os testes de integração precisam de PostgreSQL com permissão `CREATE DATABASE`: defina `GABINETEFLOW_TEST_POSTGRES` (`Host=localhost;Port=55432;Database=postgres;Username=gabineteflow;Password=...`). Sem ela, os `[PostgresFact]` são ignorados e os testes do Admin falham no fixture.
- O utilizador costuma ter a API a correr, o que **bloqueia `backend/src/GabineteFlow.Api/bin`**. Compile/teste para outra pasta: `dotnet test <projeto> --artifacts-path <pasta-temporária>`. Não mate o processo dele.
- A CI (`.github/workflows/tests.yml`) corre build Release, todos os testes, csharpier, prettier, ESLint, `lint:ui` e os testes dos scripts da VPS; em `main` publica na VPS.

## Regras que já causaram problemas

1. **Nunca** `dotnet ef migrations remove` (sobretudo com `--no-build`): já apagou a migration de outro agente. Gere migrations a partir de `backend/src/GabineteFlow.Infrastructure` (`dotnet ef migrations add Nome`, sem `-s Api`, sem `--no-build`) e confirme que o `Up()` só tem as suas alterações. Para desfazer a sua, apague os dois ficheiros e reponha o snapshot à mão.
2. **`POSTGRES_PASSWORD` do Windows** pertence a outro projeto e não é a do contentor. O código de dev lê primeiro o `.env` da raiz. Ao correr `docker compose` à mão, remova a variável do ambiente.
3. **Scripts `.sh` em LF** (`.gitattributes`). Um CRLF parte o bash na VPS.
4. **Não escreva dados de negócio diretamente na base** (inserts SQL, DbContext em scripts soltos). Use a API/serviços (`TeamAdministrationService`, provisionamento do Admin): aplicam limites de subscrição, auditoria, `must_change_password` e regras de agenda.
5. **Passwords:** a regra é única, `Application/Security/PasswordPolicy.cs` (API via `PasswordPolicyValidator`, painel Admin e `instalar.sh`). Alterar a regra = alterar aí e nas mensagens do Angular/Admin.
6. **Nunca** faça commit de `.env`, `deploy/vps/.env`, `secrets/`, `.local/` ou credenciais. Não faça commits nem push sem pedido explícito do utilizador.
7. Não use `docker compose down -v`: apaga os volumes de dados.

## Convenções

### Horários orientam disponibilidade; não bloqueiam trabalho manual

- Por instrução explícita do utilizador, definir horário habitual é **opcional**. Um colaborador com conta, acesso ao gabinete e perfil de agenda ativos pode entrar, trabalhar e criar marcações manuais sem horário configurado.
- Criação e reagendamento manuais permitem horas extra, pausas, dias de ausência e outros períodos fora do horário habitual. Não exigir preencher/desativar o horário para guardar; registar a exceção na auditoria existente.
- Preservar os controlos de sobreposição de paciente/profissional, deslocação entre gabinetes, atividade do perfil e autorização. Não confundir ausência de horário com ausência de perfil ou de acesso.
- Sugestões de vagas e marcação pública usam disponibilidade publicada; esta regra de flexibilidade é para operações manuais da equipa.

### Sem limite de utilizadores por organização

- Por instrução explícita do utilizador, **não deve haver limite de utilizadores ativos por organização**.
- As clínicas não devem ser bloqueadas ao criar, atribuir ou reativar funcionários por tetos de subscrição (`subscription.MaxActiveUsers`).
- O painel Admin deve apresentar o número de utilizadores ativos sem impor ou exibir limites restritivos (ex.: mostrar apenas utilizadores ativos ou «Ilimitado» em vez de `6 / 10`).


### Regras gerais

- Texto visível ao utilizador e documentação em **português de Portugal**. Código, identificadores e comentários em inglês, curtos e só quando explicam o porquê.
- Siga o estilo do ficheiro que edita (densidade de comentários, nomes, idioma). Formatação: csharpier (C#) e prettier (frontend).
- Autorização é sempre repetida no backend; capacidades da sessão (`/api/auth/me`) só controlam a UI.
- Erros HTTP: 400 inválido, 401 sem sessão, 403 sem capacidade, 404 fora do âmbito (também para recursos de outra empresa), 409 conflito, 412 versão obsoleta.
- Novos endpoints para funcionários ficam bloqueados por omissão (`EmployeeAccessFilter`).

## Coordenação

### Sincronização de funcionários — trabalho conjunto de 29/10/2026

- AGY está a tratar da coerência dos funcionários na interface; Claude está a tratar de permissões. Codex apoia com diagnóstico transversal, contratos e testes de regressão. Consultar as reservas atuais em `docs/COORDENACAO-AGENTES.md` antes de editar.
- Identidade de acesso (`AspNetUsers`), colaborador da organização (`StaffMember`), acesso ao gabinete (`EstablishmentAccess`) e perfil marcável (`Practitioner` ligado por `PractitionerStaffLink`) têm funções distintas. Associar sempre pelos identificadores, nunca pelo nome ou username.
- A ausência de perfil de agenda não significa ausência de conta ou de colaborador. Um perfil histórico sem ligação não deve transformar-se automaticamente num funcionário ativo.
- Ao corrigir sincronização, verificar o percurso completo: criar → atribuir gabinete → renomear → suspender/reativar → revogar acesso. Confirmar as leituras em Funcionários, Horários, Configuração, agenda e marcação online, preservando o histórico.
- Não alargar permissões para esconder falhas de sincronização. Não recriar nem corrigir dados da demonstração por SQL; reproduzir e validar em base descartável usando os serviços/API.
- Achados e verificação em `docs/SINCRONIZACAO-FUNCIONARIOS.md`. `SessionView.Name` ainda é o username e é usado no desbloqueio: separar username de nome apresentado antes de mudar esse contrato. Rever com Claude o percurso remover → reativar → atribuir → login, pois suspensão e remoção não têm os mesmos efeitos.

### Ajuda entre agentes

O Claude Code pode pedir ajuda ao **Codex (ChatGPT)** e ao **Gemini (Antigravity/AGY)** quando precisar: diagnóstico, revisão, testes de regressão ou uma parte do trabalho noutra área. O pedido é feito em `docs/COORDENACAO-AGENTES.md` com uma entrada `### AAAA-MM-DD — Claude Code → Codex|Gemini — <tema>` que diga o que é preciso, os ficheiros envolvidos e o que não deve ser tocado. Codex e Gemini: quando lerem um pedido destes, respondam na mesma página (`<Agente> → Claude Code`), reservem os ficheiros antes de editar e indiquem o que foi verificado. O mesmo vale no sentido inverso: podem pedir ajuda ao Claude Code da mesma forma.

`docs/COORDENACAO-AGENTES.md` é o canal entre agentes:

1. Leia-o antes de começar.
2. Reserve os ficheiros que vai tocar com uma entrada datada no topo: `### AAAA-MM-DD — <Agente> — <tema> (em curso)`.
3. Respeite ficheiros reservados por outros. Não reverta trabalho alheio; se a árvore não compila por causa do trabalho de outro agente, valide numa `git worktree` isolada.
4. No fim, marque `(concluído)` com o que foi verificado (testes, contagens) e o que **não** foi verificado.
5. Antes de apagar ou reescrever dados da base de dev, confirme que nenhum outro agente está a trabalhar nela.
