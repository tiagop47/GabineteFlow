# Uma empresa por instalação

Contrato de cada instalação (um cliente). Várias instalações podem partilhar uma VPS segundo a [plataforma multi-instância](PLATAFORMA-MULTI-INSTANCIA.md); cada uma tem domínio e base próprios, uma empresa e vários gabinetes. Sem seleção de empresa ou `Tenancy__Enabled`.

## Provisionamento e acesso

O [instalador](../deploy/vps/README.md) prepara API, PostgreSQL, Caddy, Admin e backups. Configurar empresa e líder uma vez no Admin. O líder gere gabinetes e funcionários. A segunda empresa é recusada também em concorrência. API sem provisionamento ao arrancar e sem `--initialize`/`--bootstrap`.

Subscrições não têm prazo nem limite de utilizadores. Datas comerciais antigas são preservadas sem bloquear a empresa. Suspensão, cancelamento, início futuro e estados inválidos continuam a impedir a operação.

Admin em loopback por túnel SSH. API e Admin partilham chaves de integrações e certificado Data Protection. TLS do Admin usa certificado próprio. Conservar ambos os certificados e as chaves nos backups.

## Âmbito dos dados

- `OrganizationId` identifica a empresa instalada; pacientes são partilhados pelos gabinetes. Consultas, caixa e registos clínicos conservam o gabinete de origem.
- A seleção de gabinete continua necessária para contas com vários acessos. `X-Establishment-Id` seleciona o gabinete e o backend revalida atividade, acesso, papel e módulos em cada pedido.
- **Filtrar cada consulta e escrita por empresa ou gabinete.** As instalações anteriores à implementação do isolamento não têm filtro global nem RLS em que o código se possa apoiar. A guarda `InstallationCompany` mantém-se até ao ensaio F5.
- Cookies, CSRF, ETag/If-Match, idempotência, exclusões de sobreposição e deslocações entre gabinetes continuam obrigatórios. `StaffMemberId` identifica a mesma pessoa entre gabinetes; nomes iguais não provam identidade.
- O runtime usa permissões explícitas por tabela, sem direitos de esquema; a ligação de entitlements é só de leitura. Após restauro com `--no-privileges`, reaplicar os grants conforme o manual.

## Integrações e bases antigas

Configurar XD e uSendit no Admin, cifrados e sem fallback global. XD é opcional, com [escrita limitada a contactos](XD-VALIDACAO.md). Transporte remoto privado e validado. `SslMode=Preferred` não garante cifra.

Uma base antiga com várias empresas é recusada neste modelo e exige separação explícita por instalação. Preservar IDs, contas, histórico, chaves e certificados. Não selecionar a primeira empresa, fundir ou apagar automaticamente. Conservar também volumes/configuração com `CLINIC_ID` até migração explícita.

Aceitação pendente da instalação e dos percursos reais: [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
