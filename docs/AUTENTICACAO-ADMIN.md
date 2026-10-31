# Contas do Admin central

O painel central autentica exclusivamente contas da tabela `admin.platform_administrators`, separadas de `public."AspNetUsers"` e sem associação a organizações/gabinetes. Cada conta tem ID próprio, nome de acesso único normalizado, hash ASP.NET Identity, estado ativo, security stamp, contador de falhas, fim de bloqueio e datas de criação/último login. Não guardar palavras-passe em texto simples.

Os contratos HTTP mantêm-se: `POST /admin/api/auth/login` recebe username/password e devolve 204 ou 401; exige CSRF. O formulário `/admin/login` usa o mesmo serviço. Ambos têm rate limit por IP e bloqueio persistido por conta após cinco falhas durante 15 minutos. Tentativas concorrentes são serializadas por linha na base de dados. `GET /admin/api/auth/me` passa a devolver o ID real da conta em vez do identificador fixo `platform-owner`.

Cada pedido autenticado verifica a conta na base de dados: desativação, alteração do hash/security stamp ou bloqueio recusam a sessão. Os cookies antigos baseados na configuração deixam de ser válidos. Login com sucesso/falha e provisionamento ficam na auditoria comercial; os eventos não incluem passwords, hashes ou cookies. Registos administrativos estão abrangidos pela proteção contra eliminação física do AdminDbContext.

## Instalação e migração

1. Aplicar a migration `PlatformAdministratorAccounts` com `--migrate`.
2. Gerar o hash com `--hash-admin-password` (entrada oculta, mínimo 15 caracteres, uma maiúscula e 3 números para novas credenciais).
3. Disponibilizar temporariamente `PlatformOwner__Username` e `PlatformOwner__PasswordHash` por configuração segura e executar `--provision-admin`.
4. Retirar o hash da configuração após o provisionamento. O login consulta apenas a base de dados.

O provisionamento é explícito, transacional e serializado. Se já existir qualquer conta administrativa, não cria outra nem altera credenciais/estado, mesmo que a configuração tenha mudado. Arranques normais não criam nem repõem contas. A migration só acrescenta a tabela/índice; não copia contas das organizações nem muda pacientes, acessos ou subscrições.

Na migração local foi preservada a credencial administrativa que já funcionava, convertendo-a uma única vez em hash. Não existe palavra-passe universal ou alternativa fixa no código de autenticação. Não confundir essa importação com a palavra-passe da conta operacional admin, que permanece independente.

## Alterar e repor a password do proprietário

- **Só em Development (máquina local):** se o `.env` do repositório (ou a variável de ambiente) tiver `ADMIN_DEV_PASSWORD`, o Admin garante ao arrancar que o proprietário `PlatformOwner:Username` (por omissão `admin`) existe com essa password. Se ainda não existe, cria-o; se a password guardada for outra, repõe-a; se já coincidir, não mexe (os reinícios não terminam sessões). Não exige password forte, por ser só local. Em Production/VPS é ignorada e continua a valer o `--provision-admin`.

- **Alterar (conhece a atual):** `/admin/account` (ícone da conta no fundo do menu). Pede a atual, valida a nova (5 a 512 caracteres, uma maiúscula e 3 números, diferente da atual), roda o security stamp e termina todas as outras sessões; a sessão corrente continua. Uma password atual errada conta para o mesmo bloqueio do login (5 falhas, 15 minutos). Auditoria: `PlatformAdmin.PasswordChanged` / `PasswordChangeFailed`.
- **Perdeu-a (acesso ao servidor):** gerar o hash com `--hash-admin-password`, disponibilizar `PlatformOwner__Username` e `PlatformOwner__PasswordHash` e executar `--reset-admin-password`. Instala o hash, reativa a conta, limpa o bloqueio, roda o stamp (termina todas as sessões) e audita `PlatformAdmin.PasswordResetFromServer`. Só existe como comando local; não há reposição por HTTP. Retirar o hash da configuração a seguir.
- **Primeira conta de um cliente:** **Registar Novo Cliente** (`/admin/organizations/new`) pede o utilizador do líder e cria, na mesma transação, a empresa, o gabinete "Sede", a subscrição e a conta do líder (`organization_leaders`, com acesso a todos os gabinetes da empresa). O fim mostra o utilizador e uma password temporária **uma só vez**, que o líder tem de substituir no primeiro acesso. Se a conta falhar (nome já usado, caracteres inválidos, limite de lugares), não fica empresa a meio. Auditoria `Organization.LeaderProvisioned`. Criar a empresa já não grava o acesso `UserId = "admin"`, que não correspondia a conta nenhuma e ocupava um lugar.
- **Contas de clientes:** em `/admin/organizations` o atalho **CONTAS** abre as contas ativas da empresa; **Repor password** dá uma password temporária, mostrada uma só vez, que a conta tem de substituir ao entrar (ver RECUPERACAO-CONTA.md). Auditoria `Organization.AccountPasswordReset`. Contas desativadas pelo líder continuam bloqueadas.

MFA e gestão de outras contas administrativas não fazem parte desta alteração.
