# Recuperação de conta

Estado: a reposição faz-se sempre por uma pessoa responsável, sem email. Há três caminhos.

## Caminhos de reposição sem email

1. **A própria pessoa conhece a password:** `/conta` (ícone de cadeado junto a «Terminar sessão»). `POST /api/auth/change-password {currentPassword,newPassword}`; a atual errada conta para o bloqueio da conta; sucesso roda o security stamp (termina as outras sessões, mantém a corrente) e remove a obrigação de mudança.
2. **O líder repõe a de um colega:** Equipa → colaborador → **Repor palavra-passe** (`POST /api/team/members/{id}/reset-password`, só líder). Devolve uma password temporária **uma só vez** (`Cache-Control: no-store`), termina as sessões da pessoa, levanta o bloqueio por tentativas e marca a conta com a claim `must_change_password`. Enquanto a marca existir, a API só responde a `/api/auth/me|csrf|logout|change-password|establishments` (além dos endpoints anónimos em `/api/public`) e devolve 403 `password_change_required` ao resto; o frontend leva a `/conta`. Não se aplica ao próprio líder nem a outros líderes (409), nem a colaboradores inativos. Auditoria `Team.PasswordReset`.
3. **A plataforma repõe a de um cliente (incluindo o líder):** painel Admin → Empresas → **Contas** → **Repor password**. Mesmo mecanismo (temporária, uma só vez, mudança obrigatória, sessões terminadas). Só atinge contas ativas da organização escolhida e preserva desativações do líder (bloqueio longo). Auditoria `Organization.AccountPasswordReset`. Quem pede deve ser identificado antes. Ver AUTENTICACAO-ADMIN.md para o proprietário da plataforma.

A password temporária é gerada no servidor (`PasswordPolicy.GenerateTemporary`, 80 bits de aleatoriedade); quem repõe nunca escolhe nem vê a definitiva.

## Sem recuperação por email

Decisão do produto: não há «Esqueci-me da palavra-passe» por email. Foram retirados os endpoints anónimos `forgot-password` e `reset-password`, as páginas `/recuperar-acesso` e `/repor-palavra-passe` e o serviço de tokens: menos superfície pública, sem dependência de entrega de email nem de endereços confirmados. O campo `email` dos colaboradores continua a existir apenas como contacto.

Quem perde a password pede ao líder do gabinete; o líder pede à plataforma. A própria pessoa só a muda se souber a atual.
