# Uma empresa por instalação

Cada cliente tem uma instalação/VPS, domínio e base de dados próprios, uma única empresa e vários gabinetes. Não há seleção de empresa nem modos `Tenancy__Enabled`.

## Provisionamento e acesso

O [instalador](../deploy/vps/README.md) prepara API, PostgreSQL, Caddy, Admin e backups. A empresa e o líder são configurados uma vez no Admin; o líder gere gabinetes e funcionários na aplicação. Uma segunda empresa é recusada, também em concorrência. A API não cria contas/gabinetes ao arrancar e recusa `--initialize`/`--bootstrap`.

Subscrições não têm prazo nem limite de utilizadores. Datas comerciais antigas são preservadas sem bloquear a empresa. Suspensão, cancelamento, início futuro e estados inválidos continuam a impedir a operação.

O Admin só é publicado em loopback e aberto por túnel SSH. API e Admin partilham as chaves de integrações e o certificado Data Protection; o certificado TLS do Admin é separado. Conservar tudo nos backups.

## Âmbito dos dados

- `OrganizationId` identifica a empresa instalada; pacientes são partilhados pelos gabinetes. Consultas, caixa e registos clínicos conservam o gabinete de origem.
- A seleção de gabinete continua necessária para contas com vários acessos. `X-Establishment-Id` seleciona o gabinete e o backend revalida atividade, acesso, papel e módulos em cada pedido.
- Filtros EF globais de empresa, RLS e escopos de tenant foram retirados por decisão do utilizador. **Cada consulta tem de filtrar explicitamente por gabinete ou empresa**; não voltar a introduzir multiempresa nem confiar num filtro global inexistente.
- Cookies, CSRF, ETag/If-Match, idempotência, exclusões de sobreposição e deslocações entre gabinetes continuam obrigatórios. `StaffMemberId` identifica a mesma pessoa entre gabinetes; nomes iguais não provam identidade.
- O runtime usa permissões explícitas por tabela, sem direitos de esquema; a ligação de entitlements é só de leitura. Após restauro com `--no-privileges`, reaplicar os grants conforme o manual.

## Integrações e bases antigas

XD e uSendit configuram-se no Admin para a empresa instalada, com configurações cifradas e sem fallback global. XD é opcional: [leitura e escrita limitada de contactos](XD-VALIDACAO.md). O transporte remoto tem de ser privado e validado; `SslMode=Preferred` não garante cifra.

Uma base antiga com várias empresas é recusada e exige separação explícita por instalação, preservando IDs, contas, histórico, chaves e certificados. Não escolher a primeira empresa, fundir ou apagar automaticamente. Conservar também os volumes/configuração de uma stack antiga com `CLINIC_ID` até migrar explicitamente.

Aceitação pendente da instalação e dos percursos reais: [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
