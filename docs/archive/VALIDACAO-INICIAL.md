# Validação da primeira vertical slice

Data: 02/10/2026. Ambiente: Windows ARM64, SDK .NET 10.0.401, PostgreSQL 18 em Docker, porta vinculada apenas a loopback.

- Build da solução: concluído sem erros nem avisos.
- Testes: **28 passaram; 0 falharam; 0 ignorados**.
- Migrations: aplicadas numa base PostgreSQL nova pelos testes; EF confirmou ausência de alterações de modelo sem migration.
- Foram testados pedidos HTTP reais através do host ASP.NET Core em memória, com Identity/cookies/antiforgery e persistência PostgreSQL real.
- Um segundo host da API consultou a marcação persistida e manteve o preço previsto depois de o preço do serviço ter mudado.
- Concorrência validada na base: sobreposições de paciente/profissional, mesma chave de idempotência e mesma referência de cliente XD.
- Reagendamento em conflito preservou os dados e a versão anterior; cancelamento libertou o horário.
- Isolamento de gabinete, restrições de configuração por papel, CSRF, login/logout e versão obsoleta foram exercitados.

Os testes de integração criaram e eliminaram apenas bases `gabineteflow_test_<uuid>` num contentor exclusivo. Não utilizaram a base XD nem credenciais de produção. As respostas XD nos cenários HTTP são doubles de teste; o adaptador instalado na aplicação é MySqlConnector de leitura real. Também se testou a falha explícita do adaptador não configurado/com configuração inválida.

**Pendente:** ensaio com a edição/versão XD do gabinete e conta SELECT-only; emissão/consulta documental e PDF não estão implementadas. Não foi executado envio de email/SMS, implantação como serviço de produção, restauro de backup ou validação de UI, pois pertencem a entregas posteriores.

Reproduzir os testes seguindo README.md. Sem `GABINETEFLOW_TEST_POSTGRES`, os testes que requerem PostgreSQL são assinalados como ignorados; isso não equivale à validação completa acima.


## Segunda iteração: interface Angular

Data: 02/10/2026. Angular 21.2.25, Node.js 24, Edge/Playwright e PostgreSQL 18 isolado.

- Backend: 30 testes passaram, nenhum falhou ou foi ignorado; build sem avisos/erros. Inclui sessão com fuso/nome do gabinete, API desconhecida e intervalo mensal na mudança de hora.
- Frontend: lint passou; 10 testes unitários passaram (CSRF, sessão, idempotência HTTP, fusos e mudança de hora); build de produção passou.
- E2E: 1 cenário completo passou com API e PostgreSQL reais, sem erros JavaScript: login, serviço, profissional, paciente, marcação, confirmação, reagendamento, cancelamento, sessão após reload e logout.
- Axe não encontrou violações nas regras WCAG A/AA testadas da agenda desktop e móvel. Não constitui certificação nem auditoria manual completa de acessibilidade.
- Verificação visual de modal e agenda desktop/móvel; sem overflow horizontal da página a 390px.
- npm audit reportou zero vulnerabilidades na instalação validada.

A interface não utiliza mocks permanentes. O teste não contactou uma instalação XD real nem enviou mensagens. Screenshots em docs/screenshots contêm apenas dados sintéticos. Validação documental XD, email/SMS e operação em produção continuam pendentes. Esta secção substitui a indicação anterior de UI ainda não validada.

## Arranque local e primeiro administrador (03/10/2026)

- Build Release: zero erros e avisos.
- PostgreSQL 18 isolado: 31 testes passaram, zero falharam ou foram ignorados.
- Novo teste: password invalida faz rollback; tres inicializacoes concorrentes criam apenas um Admin; repeticao nao cria outra conta nem altera a password existente.
- Dev.ps1: sintaxe PowerShell validada. O assistente interativo nao foi executado com credenciais do utilizador; pede a password no primeiro uso.
- Perfil HTTPS Development e configuracao persistente em User Secrets; inicializacao automatica apenas com opt-in em Development.
## Arranque direto em Development
Build sem erros/avisos; 33 testes passaram, zero ignorados. Validada a reutilizacao do gabinete sem Clinic:Id configurado, criacao concorrente de admin com password gerada, verificacao da password pelo Identity e ausencia de configuracao automatica em Production. Substitui o requisito anterior de opt-in para desenvolvimento; Setup:InitializeOnStart=false permite desativar.

## Espaco de trabalho (03/10/2026)
Build backend sem erros/avisos; lint e build Angular passaram. 35 testes backend passaram, zero ignorados. Testes browser de marcacoes e configuracao do gabinete passaram (o segundo repetido apos corrigir o seletor do teste). Verificada persistencia, nome na navegacao, fuso, autorizacao, auditoria e conflito concorrente. Axe sem violacoes A/AA no ecran de configuracao testado; sem overflow da pagina a 390px. Screenshot sintetico: docs/screenshots/workspace-mobile.png.
