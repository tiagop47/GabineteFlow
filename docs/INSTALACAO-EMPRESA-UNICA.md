# Uma empresa por instalação

Decisão do utilizador de 31/10/2026: retirar o suporte multiempresa. Cada cliente tem a sua instalação/VPS e domínio, com uma única empresa e os seus gabinetes. Não há seleção de empresa nem modos `Tenancy__Enabled`.

## Configuração e acesso

O instalador prepara a API, PostgreSQL, Caddy, painel Admin e backups. O administrador configura a empresa e o líder uma vez no painel. Uma segunda empresa é recusada, incluindo pedidos concorrentes. O líder gere os gabinetes e funcionários. A API não cria contas nem gabinetes no arranque; os antigos comandos `--initialize` e `--bootstrap` são recusados.

A conta é autenticada com Identity. O servidor revalida os acessos e papéis no gabinete selecionado, atividade e módulos/subscrição. Ter vários gabinetes continua a exigir selecionar o gabinete de trabalho; isso não permite mudar de empresa. Profissionais e receção mantêm as suas restrições.

As configurações XD e uSendit pertencem à empresa instalada e são geridas no painel. O XD é opcional e só de leitura. Ambas as configurações são cifradas, vinculadas à empresa e ao fornecedor, com chaves/certificado partilhados entre API e Admin; sem fallback para uma conta global. O XD mantém TLS Preferred por compatibilidade local; esse default não garante cifra, e o percurso remoto tem de ser protegido e validado em I10. O painel permanece em loopback, acessível por túnel SSH na VPS.

## Dados existentes

Os identificadores `OrganizationId` e `ClinicOrganizations` continuam a identificar a propriedade dos dados e a permitir pacientes partilhados entre os gabinetes. As migrations históricas, filtros EF e políticas PostgreSQL são preservados. Não são uma funcionalidade de alojamento de várias empresas.

Uma base antiga com várias empresas é recusada e exige separação explícita por instalação, mantendo contas, histórico, chaves e certificados. Não se escolhe a primeira empresa, não se fundem dados e não se apaga a base automaticamente. A stack local antiga identificada por `CLINIC_ID` também exige migração explícita; conservar os volumes e a configuração.

## Âmbito dos dados e contratos preservados

`X-Establishment-Id` seleciona o gabinete; a autorização usa o utilizador autenticado e é revalidada em cada pedido. O seletor guarda só o identificador por separador, limpa as vistas ao trocar e confirma `/api/auth/me`. A descoberta autenticada de gabinetes não exige selecionar previamente um deles. Cookies e CSRF continuam obrigatórios nos percursos correspondentes.

Os filtros EF de `ApplyOrganizationFilters` e o `OrganizationSessionInterceptor` mantêm a organização atual nas consultas e nas políticas PostgreSQL (`app.organization_id`, `app.tenant_bypass`). Pedidos HTTP sem âmbito válido não veem dados; workers devem abrir explicitamente `BeginOrganization(id)`. Novas entidades com ClinicId/OrganizationId precisam de filtro e política RLS; `TenantIsolationTests` verifica ambos. RLS requer um login sem privilégios de proprietário/superuser: na VPS existe o papel runtime; em desenvolvimento e na stack local, o proprietário não prova esta segunda barreira.

Pacientes pertencem à empresa e podem ser partilhados pelos gabinetes; consultas e caixa pertencem ao gabinete. Papéis e acessos não transitam automaticamente entre gabinetes. ETag/If-Match, idempotência transacional, exclusões de sobreposição e regras de deslocação mantêm-se. O identificador StaffMember liga a mesma pessoa entre gabinetes; nomes iguais não provam essa identidade.

## Verificação atual

Os resultados e limitações estão em `COORDENACAO-AGENTES.md` e `INSTALADOR-EXECUCAO-CLAUDE-CODEX.md`. Após esta refatoração é necessário revalidar instalação, atualização, restauração, equipa com vários gabinetes e reinício na VM (I7). Testes locais não provam emissão Let's Encrypt nem envio real pelo fornecedor SMS.
