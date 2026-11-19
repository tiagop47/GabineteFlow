# ADR — Plataforma partilhada multi-empresa (2026-11-19)

Decisão do utilizador de 19/11/2026, integrada em `eb995d7`. Estado de implementação e provas no [épico](ESTADO-PRODUTO.md#épico-plataforma-multi-empresa-e-presença-pública). As instalações existentes seguem o [contrato atual](INSTALACAO-EMPRESA-UNICA.md) até à migração F6.

## Contexto

`Organization` agrupa gabinetes (`Clinic`). Pacientes, equipa, subscrição/módulos e créditos SMS são da empresa. Agenda, serviços, máquinas, caixa e marcação online são do gabinete. Existem FKs compostas e exclusões de agenda por empresa/gabinete.

`InstallationCompany` impede a segunda empresa. Acessos, licenças, integrações e branding ainda dependem da guarda. Caddy 2.11 usa `DOMAIN`. `AllowedHosts`, origem e links do portal partem de um domínio. `AppUser` é global, com `ClinicId` de origem. Funcionários admitem várias associações via `StaffMember(OrganizationId,UserId)` e `EstablishmentAccess`; as contas do portal são por gabinete.

O Admin liga-se como proprietário; a API tem login dedicado com DML abrangente em `public` e `communications`. O `NpgsqlDataSource` próprio de Communications (créditos, salvaguardas, webhooks) não passa por interceptores EF.

## Decisões
**D1 — Tenant = empresa (`Organization`).** O gabinete é a unidade operacional de autorização e os pacientes são partilhados pela empresa.

**D2 — Base de dados partilhada, chave `OrganizationId`, defesa em profundidade.**
1. Toda a consulta/escrita filtra explicitamente por empresa ou por gabinete pertencente à empresa do contexto (regra de código; revisão e testes).
2. FKs compostas com `OrganizationId` onde ligam entidades da empresa (incluindo estabelecimento–integração); `OrganizationId` direto nas tabelas operacionais que hoje o inferem, preenchido a partir de relações validadas. O PostgreSQL verifica FKs e unicidade fora de RLS: FKs simples deixam inferir a existência de IDs de outra empresa por erro de violação; as compostas fecham esse canal.
3. **RLS** em todas as tabelas de dados de empresa, incluindo as criadas depois da migration `20261018180000_TenantRowLevelSecurity` (equipamentos, fotografias, ligações do portal, estados XD, leituras de saldo SMS). Políticas com `USING` **e** `WITH CHECK`; configuração ausente ou vazia = sem âmbito = **falha fechada**; o wrapper recusa UUID inválido ou vazio. Papel runtime **não proprietário e sem BYPASSRLS**; avaliar `FORCE ROW LEVEL SECURITY`. Papéis separados para API, plano de controlo (Admin), migrações e backup; revogar concessões amplas e verificar o login efetivo e papéis herdados. Inventariar e classificar cada tabela: dados de empresa (RLS), identidade/catálogo/estado global de fornecedores/auditoria (acesso próprio), livros-razão de comunicações (SQL parametrizado com `OrganizationId` obrigatório).
4. **Unidade de trabalho explícita.** Resolver e autorizar a empresa, abrir a transação, executar `set_config('app.organization_id', @id, true)` (local à transação, parametrizado) e só então consultar ou escrever — também leituras, materializadas antes do fim da transação. Definir o âmbito **antes** dos savepoints de negócio (um rollback para savepoint anterior à definição perde-o). Sem transação por pedido HTTP inteiro nem durante chamadas a fornecedores. Operações atómicas (equipa + Admin, agenda + outbox, créditos, reservas, webhooks) partilham `DbConnection` **e** `DbTransaction`, incluindo o SQL Npgsql direto; cada operação independente abre e inicializa a sua. Contextos EF novos ao mudar de empresa. Sem `EnableRetryOnFailure` hoje; se for introduzido, repete a unidade completa com âmbito novo, e commits ambíguos confirmam-se por chave idempotente. Interceptor EF só como deteção de comandos fora do âmbito (`ConnectionOpened` é cedo demais para definir contexto transacional); reset do pool é defesa adicional.
5. **Resolução antes da transação:** interface estreita (projeções mínimas, sem credenciais) para ler associações, licenças e destinos públicos antes de abrir a unidade da empresa; aproveitar o leitor de entitlements existente. Esta barreira cobre omissões de âmbito: um processo com SQL arbitrário sob o papel pode escolher outro valor do GUC.
6. Filtros EF nomeados só como proteção adicional.
7. Workers: `TenantContext` fora de HTTP é **sem âmbito** (nunca acesso total). Percurso estreito enumera apenas IDs de empresas elegíveis; uma unidade por empresa e lote, preservando `SKIP LOCKED`, confirmação da reclamação antes do envio e `Unknown` em reconciliação. Webhooks resolvem a empresa por correlação confiável com a conta e a mensagem autenticada.
Alternativas rejeitadas agora: schema por empresa; BD por empresa (mais forte para restauro individual/residência e isolamento perante compromisso do processo da API — reavaliar se surgir requisito contratual de restauro rápido por empresa).

**D3 — Contexto de tenant resolvido só no servidor; matriz host/rota.** `TenantContext` imutável por pedido, nunca por header do cliente.
| Origem do pedido | Empresa vem de | Regras |
|---|---|---|
| Host central da equipa | associação do utilizador + `X-Establishment-Id` | seletor sujeito a associação, papel e licença |
| Host de empresa (plataforma ou personalizado ativo) | o host | `X-Establishment-Id`, gabinete ou slug de outra empresa → 404/403; lookup por slug inclui a empresa |
| Host legado | slug global do gabinete | `/marcar/:slug`, `/g/:slug`, fotos, vagas, POST e portal com regra explícita |
Validar a superfície antes de redirecionar, servir a SPA ou autenticar. Precedência: host → empresa; depois gabinete/slug têm de pertencer a ela. Normalização do hostname: `IdnMapping.GetAscii` (perfil único), minúsculas, sem ponto terminal; no registo proibir portas, IPs, wildcards e autoridades malformadas; no pedido separar a porta da chave DNS e aceitar só as previstas. Apex da plataforma, `www` e nomes de serviço são explícitos ou reservados; apex e `www` de um cliente são nomes distintos. `ForwardedHeaders` só do proxy conhecido (um salto); `AllowedHosts` substituído por validação contra o registo; API inacessível fora do Caddy; Caddy com `strict_sni_host` e `/internal/*` bloqueado no edge. Limitadores públicos particionados por `(empresa/host, IP)`, não só por IP.

**D4 — Slugs.** A empresa ganha slug próprio (único global, usado no subdomínio), com lista de reservados (`www`, `app`, `api`, `admin`, `portal`, `mail`, `auth`, `status`, `cdn`, `_acme-challenge`, `_gabineteflow`). Os slugs de marcação dos gabinetes mantêm-se globalmente únicos nesta fase, preservando URLs distribuídos. A raiz do host de uma empresa mostra a homepage: com um gabinete público vai direta a ele; com vários, lista-os.

**D5 — Domínios.** Tabela de domínios (hostname normalizado único global, empresa, tipo `Platform|Custom`, estado `Pending|Verified|Active|Disabled`, token TXT `_gabineteflow.<host>`, principal, datas, último erro). Domínio personalizado exige direito `CustomDomain`, TXT aleatório **com validade** (ex.: 7 dias) e ligado à reivindicação, **e** apontamento correto (A/AAAA/alias conforme o tipo) validado em separado; nunca associado só por ter sido introduzido. Reivindicações concorrentes não deixam pedidos pendentes a bloquear um nome indefinidamente; transferência ou reativação exigem prova nova; revalidação periódica move CNAMEs abandonados para `Disabled`; limites por empresa, hostname e globais.
- **Emitir ≠ servir.** `ask` do Caddy (decisão HTTP 2xx) é privado, indexado, rápido (sem DNS no handshake) e só aprova hosts ativos com direito comercial. O atendimento tem verificação própria, mesmo com certificado em cache: desativar, suspender ou fazer downgrade corta o serviço (prazo de revogação e invalidação de caches definidos). Emissão a pedido só depois da aprovação DNS e comercial, antes de marcar pronto para tráfego. Staging, `Retry-After` e estado ACME preservados.
- Redirecionamento canónico para o principal (ver D6). Subdomínios da plataforma: hosts explícitos no Caddy primeiro; wildcard DNS-01 ou on-demand só quando o volume justificar (limite Let's Encrypt de 50 certificados por domínio registado em 7 dias torna a emissão individual por subdomínio pouco atraente).

**D6 — Autenticação entre hosts.** App da equipa e área de cliente autenticadas em origens fixas da plataforma, cookies `__Host-`/`Secure`/`HttpOnly` host-only, antiforgery por origem, esquemas e repositórios de chaves separados por superfície (planear a transição das sessões; segredos de integração mantêm o mecanismo próprio). Subdomínios irmãos podem ser *same-site*: não confiar só em SameSite. Os claims de sessão incluem `org_id`, verificado contra o `TenantContext` em cada pedido; audiência, associação e revogação revistas por acesso.
- Domínios personalizados servem só a superfície pública anónima autorizada (incluindo submissão anónima com antiforgery da própria origem); login, emissão/resgate de links, sessão e APIs privadas ficam nas origens da plataforma. «Área de cliente» encaminha para o host da plataforma da empresa.
- **Links do portal** gerados diretamente na origem de resgate, derivada do host registado da empresa na BD, nunca do `Host` do pedido nem de um `PatientPortal:PublicOrigin` global.
- **Redirecionamentos canónicos** só para GET/HEAD públicos e destinos registados. O token atual viaja no fragmento e um `Location` sem fragmento pode herdá-lo: nunca redirecionar rotas de resgate.
- Seleção de gabinete persistida no Angular (`auth.ts`) é só preferência, com chave por empresa e revalidada pelo servidor. Entrada central (OIDC) só se for requisito.

**D7 — Identidade.** Identidade global (`AppUser`) + associações por empresa. Funcionários: mecanismo atual, com convite aceite pela própria conta para outra empresa. **Antes de F5**, `TeamAdministrationService` (remover membro, repor password) deixa de bloquear ou repor a password global quando a conta tem outras associações: remover revoga só `StaffMember`/`EstablishmentAccess` da empresa e só bloqueia o `AppUser` se não restar associação ativa; o líder não repõe password de contas multiempresa. Clientes: sujeito global + relação por empresa; histórico nunca atribuído por coincidência de email/telefone/NIF; anonimização por empresa remove relações dessa empresa (lote próprio, depois da fundação).

**D8 — Direitos comerciais centralizados.** `TenantEntitlements` calcula capacidades e limites efetivos a partir da subscrição/módulos (`ModuleCatalog`), verificado no backend (padrão `RequireModule`) e exposto à UI. Novos códigos: `CustomDomain`, `PublicHomepage` (nomes finais segundo `ModuleCatalog`). Sem preços nem faturação. Downgrade nunca apaga dados; funcionalidade fica inacessível.

**D9 — Plano de controlo.** `Admin.*` evolui para consola da plataforma: empresas (criar, `Active|Suspended`, slug), planos/módulos, domínios, saúde, auditoria com `OrganizationId`. Menor privilégio: sem dados clínicos/pacientes; métricas agregadas; provar o acesso mínimo com o login real do Admin. Suporte delegado fora desta fase. Continua fora da Internet pública até haver MFA/IdP.

**D10 — Ordem de migração (abrir a segunda empresa é o último passo).**
- **F1** `TenantContext` + unidade de trabalho + propriedade/políticas/papéis + percursos de workers e webhook sob RLS. `InstallationCompany` fica só como guarda de provisionamento/entrada normal; os leitores de acesso e licenças (`EstablishmentAccessService`, `DatabaseEstablishmentAccessService`, `DatabaseOrganizationModules`) passam a resolver pelo `EstablishmentId`/`OrganizationId` alvo, para os testes com duas empresas não os partirem. Ver divisão abaixo.
- **F2** Hosts controlados pela plataforma, registo de domínios, resolução por host, slug de empresa, homepage, compatibilidade com links antigos; testes do Caddy 2.11.7 com SNI/Host divergentes.
- **F3 mínimo, antes de ativar domínios personalizados:** direitos comerciais, suspensão e revogação. Consola completa depois.
- **F4** Isolamento por conta de fornecedor (ProviderHealth por conta) e controlo de carga entre empresas.
- **F5** Retirar `InstallationCompany` só em ensaio completo com duas empresas sintéticas, sem o atalho de F1 (API, fotos, webhooks, exportação, anonimização, Admin, backups, revogação).
- **F6** Migrar instalações existentes uma a uma (ensaio, corte com um único consumidor por fila, reconciliação de escritas posteriores a uma reversão, reversão).

## F1 — divisão em tarefas
| Tarefa | Áreas | Regressões obrigatórias |
|---|---|---|
| 1. Resolução e autorização | `Api/Establishments`, `Application/Abstractions`, `Infrastructure/Integrations`, repositórios públicos | Ausência de âmbito, seleção inválida, gabinete de outra empresa, utilizador com papéis diferentes, revogação, licença indisponível, slugs legados, guarda normal contra segunda empresa |
| 2. Propriedade, políticas e papéis | Configurações e migrations de Infrastructure/Admin, scripts de roles da VPS | Backfill de base existente, rejeição de relações inconsistentes, inventário de políticas e grants, leitura/escrita cruzadas por SQL direto sob cada login real, ausência de âmbito, mover linha entre empresas |
| 3. Unidade de trabalho | `ApplicationDbContext`, transações de repositórios, `TeamAdministrationService`, `CommunicationsModule`, SQL Npgsql | Mesma ligação física (pool de tamanho 1) em A → sem âmbito → B, após commit, rollback e cancelamento; savepoint, tentativa repetida, commit ambíguo, rollback conjunto de agenda, equipa e outbox |
| 4. Percursos em segundo plano | `Communications/Delivery`, `Credits`, expiração, retenção, XD, resolução do webhook | Duas empresas com reclamação concorrente sem duplicados, reinício com `Unknown`, continuidade de lembretes/aniversários, retenção limitada à empresa, débito sem fallback, webhook da conta errada sem alteração de estado (fornecedores simulados) |

**Prova.** Sem PostgreSQL, executar build e testes unitários com dependências simuladas. No PostgreSQL 18 descartável (`GABINETEFLOW_TEST_POSTGRES`), usar logins reais de teste e duas empresas sintéticas criadas pelo fixture com a guarda normal ativa. O gate em contentores cobre instalação/atualização Compose, credenciais efetivas, workers e scripts VPS. Certificados públicos e renovação exigem ensaio ACME. Ver [bloqueios e provas pendentes](ESTADO-PRODUTO.md#épico-plataforma-multi-empresa-e-presença-pública).

Planos versionados, suporte delegado e restauro seletivo automatizado ficam adiados. Reavaliar a emissão de certificados quando o volume justificar.

## Invariantes (critério de aceitação de qualquer fase)
- Nenhum pedido, job, exportação, cache (incluindo chaves, rate limits e idempotência) ou log cruza empresas; testes negativos com duas empresas e o papel runtime real (SQL direto incluído).
- Sem contexto de tenant → falha fechada.
- Slug/host identificam contexto público; nunca concedem autorização.
- IDs, dados e chaves existentes preservados; migrações reversíveis quando possível; nada destrutivo em dados reais.
- SMS: regras de `SMS-REGRAS-PRODUTO.md` intactas; envio desconhecido nunca repetido; sem fallback para saldo de outra conta.
- Recuperação integral e recuperação de uma empresa são operações distintas: cópias cifradas, material de recuperação fora da VPS, extração de uma empresa ensaiada em restauro isolado com envios desligados.

## Questões de produto em aberto (não bloqueiam F1)
1. Área de cliente: agrega empresas ou só a visitada? (proposta: só a visitada)
2. Mesma identidade como funcionário e cliente? (proposta: sim, papéis separados por superfície)
3. Planos/quotas/efeito de suspensão (proposta: só leitura + sem envios).
4. Mailgun/remetentes da plataforma ou por empresa (proposta: plataforma agora).
5. RPO/RTO por empresa e restauro seletivo como serviço.

## Dependências externas (não bloqueiam F1)
Zona `gabineteflow.pt` (IPv4/IPv6; wildcard e credencial DNS-01 de privilégio mínimo só se adotado), conta ACME/CAA, acesso dos clientes às suas zonas DNS, IdP com MFA para a consola, Mailgun com domínio verificado, destino de backup com chaves fora da VPS (incluir o volume `caddy-data`/estado ACME, que o backup atual não cobre).
