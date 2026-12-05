# Uma empresa por instalação

Contrato de cada instalação (um cliente). Várias instalações podem partilhar uma VPS segundo a [plataforma multi-instância](PLATAFORMA-MULTI-INSTANCIA.md); cada uma tem domínio e base próprios, uma empresa e vários gabinetes. Aceitação da VPS partilhada em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md#épico-plataforma-multi-instância-e-presença-pública). A aplicação resolve a empresa sem seletor.

## Provisionamento e acesso

O [instalador](../deploy/vps/README.md) prepara API, PostgreSQL, Caddy, Admin e backups. Configurar empresa e líder uma vez no Admin. O líder gere gabinetes e funcionários. A segunda empresa é recusada também em concorrência. API sem provisionamento ao arrancar e sem `--initialize`/`--bootstrap`.

A regra de produto é operar sem prazo nem limite de utilizadores ativos (desvio pendente no Admin em [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md#outras-pendências)). Datas comerciais antigas são preservadas. Suspensão, cancelamento, início futuro e estados inválidos impedem a operação.

**Contacto de suporte.** Em Admin → Empresa → Suporte (`/admin/organizations/support`), o proprietário da plataforma define na ficha da empresa (`admin.organizations`) nome apresentado (até 80 caracteres), telefone e WhatsApp opcionais (E.164; sem indicativo, só números portugueses de 9 dígitos começados por 2 ou 9), email opcional (até 254) e horário opcional (até 120). Só texto simples, sem `<`, `>` nem caracteres de controlo. Com nome é obrigatório pelo menos um canal; todos os campos vazios retiram o contacto. Gravação com versão da empresa (409 se obsoleta) e auditoria `Organization.SupportContactUpdated` só com indicadores, sem o contacto. A aplicação não o edita. `GET /api/auth/me` envia `supportContact` só ao líder da empresa e aos responsáveis de gabinete (papel `Admin`), lido pela empresa da sessão numa instalação de empresa única; receção e funcionários não recebem o campo.

Admin em loopback por túnel SSH. API e Admin partilham chaves de integrações e certificado Data Protection. TLS do Admin usa certificado próprio. Conservar ambos os certificados e as chaves nos backups.

## Âmbito dos dados

- `OrganizationId` identifica a empresa instalada; pacientes são partilhados pelos gabinetes. Consultas, caixa e registos clínicos conservam o gabinete de origem.
- A seleção de gabinete continua necessária para contas com vários acessos. `X-Establishment-Id` seleciona o gabinete e o backend revalida atividade, acesso, papel e módulos em cada pedido.
- **Filtrar cada consulta e escrita por empresa ou gabinete.** A instalação não usa filtro global nem RLS; a guarda `InstallationCompany` é permanente.
- Cookies, CSRF, ETag/If-Match, idempotência, exclusões de sobreposição e deslocações entre gabinetes continuam obrigatórios. `StaffMemberId` identifica a mesma pessoa entre gabinetes; nomes iguais não provam identidade.
- O runtime usa permissões explícitas por tabela, sem direitos de esquema; a ligação de entitlements é só de leitura. Na VPS, `permissoes-runtime.sh` configura `statement_timeout` de 30 s e 10 s e `idle_in_transaction_session_timeout` de 60 s e 30 s para os papéis de API e entitlements, respetivamente. Após restauro com `--no-privileges`, reaplicar os grants conforme o manual.

## Integrações e bases antigas

Configurar no Admin as ligações cifradas de [XD](XD-VALIDACAO.md) e [uSendit](USENDIT-SUBUTILIZADORES.md).

Uma base antiga com várias empresas exige separação explícita por instalação. Preservar IDs, contas, histórico, volumes, configuração, chaves e certificados. Bases antigas com propriedade incerta, NIFs duplicados ou sobreposições incompatíveis exigem revisão explícita. A aplicação recusa a base até à separação e não escolhe, funde ou apaga empresas.

Aceitação pendente da instalação e dos percursos reais: [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
