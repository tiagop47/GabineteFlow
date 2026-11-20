# Contas do Admin central

O painel central autentica exclusivamente contas da tabela `admin.platform_administrators`, separadas de `public."AspNetUsers"` e sem associação a organizações/gabinetes. Cada conta tem ID próprio, nome de acesso único normalizado, hash ASP.NET Identity, estado ativo, security stamp, contador de falhas, fim de bloqueio e datas de criação/último login. Não guardar palavras-passe em texto simples.

`POST /admin/api/auth/login` recebe username/password e devolve 204 ou 401; exige CSRF. O formulário `/admin/login` usa o mesmo serviço. Ambos têm rate limit por IP e bloqueio persistido por conta após cinco falhas durante 15 minutos. Tentativas concorrentes são serializadas por linha na base de dados. `GET /admin/api/auth/me` devolve o ID da conta administrativa.

Cada pedido autenticado verifica a conta na base de dados: desativação, alteração do hash/security stamp ou bloqueio recusam a sessão. O cookie Admin expira em 2 horas e o cookie operacional em 8 horas, ambos sem renovação deslizante. A API valida o selo de segurança por pedido. Login com sucesso/falha e provisionamento ficam na auditoria comercial; os eventos não incluem passwords, hashes ou cookies. Registos administrativos estão abrangidos pela proteção contra eliminação física do AdminDbContext.

## Instalação

1. Aplicar as migrations com `--migrate`.
2. Gerar o hash com `--hash-admin-password` (entrada oculta, mínimo 15 caracteres, uma maiúscula e 3 números para novas credenciais; ver [pendência de mensagem](ESTADO-PRODUTO.md#outras-pendências)).
3. Disponibilizar temporariamente `PlatformOwner__Username` e `PlatformOwner__PasswordHash` por configuração segura e executar `--provision-admin`.
4. Retirar o hash da configuração após o provisionamento. O login consulta apenas a base de dados.

O provisionamento é explícito, transacional e serializado. Se já existir qualquer conta administrativa, não cria outra nem altera credenciais/estado, mesmo que a configuração tenha mudado. Em produção, o arranque normal não cria nem repõe contas.

## Alterar e repor a password do proprietário

- **Só em Development (máquina local):** se o `.env` do repositório (ou a variável de ambiente) tiver `ADMIN_DEV_PASSWORD`, o Admin garante ao arrancar que o proprietário `PlatformOwner:Username` (por omissão `admin`) existe com essa password. Se ainda não existe, cria-o; se a password guardada for outra, repõe-a; se já coincidir, não mexe (os reinícios não terminam sessões). Não exige password forte, por ser só local. Em Production/VPS é ignorada e continua a valer o `--provision-admin`.

- **Alterar (conhece a atual):** `/admin/account` (ícone da conta no fundo do menu). Pede a atual, valida a nova (15 a 512 caracteres, uma maiúscula e 3 números, diferente da atual), roda o security stamp e termina todas as outras sessões; a sessão corrente continua. Uma password atual errada conta para o mesmo bloqueio do login (5 falhas, 15 minutos). Auditoria: `PlatformAdmin.PasswordChanged` / `PasswordChangeFailed`.
- **Perdeu-a (acesso ao servidor):** gerar o hash com `--hash-admin-password`, disponibilizar `PlatformOwner__Username` e `PlatformOwner__PasswordHash` e executar `--reset-admin-password`. Instala o hash, reativa a conta, limpa o bloqueio, roda o stamp (termina todas as sessões) e audita `PlatformAdmin.PasswordResetFromServer`. Só existe como comando local; não há reposição por HTTP. Retirar o hash da configuração a seguir.
- **Primeira conta de um cliente:** **Empresa → Configurar empresa** (`/admin/organizations/new`) pede o utilizador do líder e cria, na mesma transação, a empresa, o gabinete "Sede", a subscrição e a conta do líder (`organization_leaders`, com acesso a todos os gabinetes da empresa). O fim mostra o utilizador e uma password temporária **uma só vez**, que o líder tem de substituir no primeiro acesso. Se a conta falhar (nome já usado, caracteres inválidos), não fica empresa a meio. Auditoria `Organization.LeaderProvisioned`. Criar a empresa já não grava o acesso `UserId = "admin"`, que não correspondia a nenhuma conta. A criação, associação e reativação de contas são ilimitadas. O Admin mostra «Ilimitado» ou o número de utilizadores ativos.
- Para repor contas operacionais, seguir [Recuperação de conta](RECUPERACAO-CONTA.md).
