# Coleções Postman

A coleção principal é uma suite de regressão com escrita, para uma base descartável. A API clínica define os contratos; os pedidos, scripts e exemplos são mantidos em `GabineteFlow_API_Tests.postman_collection.json`. A ordem das pastas faz parte dos percursos: os testes criam os recursos de que os seguintes dependem.

## Executar a suite completa com isolamento

Requer .NET, Node.js, PostgreSQL com permissão `CREATE DATABASE` e o [CLI Postman](https://learning.postman.com/docs/postman-cli/postman-cli-installation/) no PATH. Não requer uma dependência npm Newman nem uma ligação deste repositório a um workspace Postman.

Na raiz do projeto, configure `GABINETEFLOW_TEST_POSTGRES` para o servidor de testes e execute:

```powershell
$env:GABINETEFLOW_TEST_POSTGRES = 'Host=127.0.0.1;Port=55433;Database=postgres;Username=postgres;Password=<password-do-servidor-de-testes>'
npm run test:api:sandbox
```

O anfitrião `backend/Tests/Postman.Host` cria uma base com nome aleatório `gabineteflow_postman_*`, aplica as migrations e prepara:

- Uma organização com os módulos licenciados, um líder administrador, uma rececionista e um profissional com perfil ativo.
- Outra organização e um paciente que essas contas não podem consultar.
- Uma organização acessível ao administrador, mas apenas com o módulo Core, para distinguir falta de acesso de falta de licença.

Arranca a API real em HTTPS numa porta dinâmica de loopback. Usa um certificado temporário; o `--insecure` do executor aplica-se apenas a esse destino. As passwords de teste são geradas por execução. A configuração do anfitrião não carrega ligações a fornecedores nem configurações da instalação: os envios estão globalmente desligados e o XD fica sem ligação.

O executor guarda os resultados em `.local/postman-<timestamp>/`, remove o ficheiro de ambiente com as credenciais e termina o anfitrião, que apaga a sua base. Não publica resultados num workspace: usa `--no-report-events`. O CLI usado na verificação imprime um aviso sobre login para publicação; esse aviso não impediu a execução local nem foi efetuado login.

Para parar na primeira falha durante diagnóstico, definir `POSTMAN_BAIL=1`. O código de saída é diferente de zero quando a coleção falha. Não executar vários runners contra a mesma pasta de compilação em simultâneo.

## Usar o Runner na interface Postman

Na raiz, com PostgreSQL de testes configurado, executar `npm run test:api:ui`.
Importar a coleção e o `environment.json` indicado e selecionar esse ambiente no
Runner. **Environment: none** deixa `{{baseUrl}}` por resolver; importar só a coleção
não preenche URL, contas ou dados de teste. O template `local.postman_environment.json`
tem valores vazios de propósito e exige preenchimento manual completo.

Manter o terminal aberto. Desativar verificação SSL apenas para esta API local com
certificado temporário. Enter ou Ctrl+C termina a API e apaga a base e o ambiente.
Para repetir a suite, iniciar outra execução com uma base nova.

## O que a coleção verifica

| Grupo                 | Garantias verificadas                                                                                                                                       |
| --------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Autenticação e perfis | CSRF anónimo/autenticado, login, sessão, logout; diferenças entre Admin, Reception e Practitioner.                                                          |
| Organização e equipa  | Aprovisionamento por conta/equipa, atribuições, revogação, proteção do líder, edição com snapshot.                                                          |
| Isolamento e licenças | Organização não autorizada, IDs de pacientes de outra organização, acesso válido sem módulos opcionais.                                                     |
| Clínico               | Autoagendamento não concede acesso, receção pode autorizar mas não ler notas, confidencialidade de colegas, autoria e versões.                              |
| Marcações             | Idempotência exata e reutilização com dados diferentes, ETags, versões antigas, presença e estados finais.                                                  |
| Concorrência          | Dois POST simultâneos disputam o mesmo horário; dois recebimentos simultâneos produzem um único recibo. São corridas funcionais, não ensaios de capacidade. |
| Caixa                 | Recusa de pagamentos parciais/excessivos e enums inválidos, ausência de efeitos após recusa, unicidade do recibo e conferência por meio de pagamento.       |
| Agenda inteligente    | Lista de espera, duplicação ativa, vagas, sugestões, aprovação, cancelamento e versões antigas.                                                             |
| RGPD e comunicações   | Preferências sem consentimento implícito, versão antiga, anonimização e recusa perante consultas futuras. Não envia SMS ou email.                           |
| Portal público        | Pedido e aprovação, repetição idempotente, conflito de conteúdo, consentimento e limite explícito com Retry-After.                                          |

Os cenários de criação deixam de aceitar `429`, `404` ou `409` como alternativas a sucesso. O teste de rate limit é separado. Os poucos percursos com respostas alternativas correspondem ao contrato de integração XD não configurada.

Existem exemplos ilustrativos dos erros financeiros, de licença e de autenticação. São exemplos com campos estáveis, não capturas de sessões ou dados reais.

## Inventário e validação estrutural

```text
npm run test:api:check
npm run test:api:check -- --write
```

Valida o JSON, analisa a sintaxe dos scripts JavaScript, verifica asserções por pedido, procura segredos literais no ambiente e compara método/rota com os controllers da API clínica. A segunda variante atualiza [COVERAGE.md](COVERAGE.md). Uma operação nova sem representação faz o comando falhar.

O inventário contém **212 pedidos e 94/94 operações dos controllers representadas**. Isto não é cobertura integral de comportamento: alguns endpoints são exercitados apenas no caso negativo, nomeadamente a criação direta de perfis de profissional (sempre recusada), reposição de password inexistente, password atual errada e integração sem fornecedor. A API do painel administrativo e os healthchecks não fazem parte desse denominador.

## Execução manual numa instalação de testes existente

Importar a coleção e uma cópia local de `local.postman_environment.json`, ou usar `npm run test:api`. Preencher todos os valores exigidos no primeiro pedido: URL, gabinete principal, contas Admin/Reception/Practitioner, perfil do profissional, gabinete/paciente estrangeiro e gabinete acessível só com Core. A conta Admin deve ser líder da organização e os módulos usados devem estar licenciados. O gabinete principal deve começar sem configuração de marcação online.

A coleção cria e altera registos, incluindo contas e anonimização de pacientes sintéticos. A execução manual exige um destino de testes preparado; não pressupõe que uma instalação arbitrária tenha estes dados. O modo sandbox prepara esse estado automaticamente.

## Limites da verificação

- O XD real não foi chamado. Os grupos de integração verificam apenas capacidades e indisponibilidade sem configuração. Um fornecedor configurado requer cenários e asserções próprios.
- Não substitui ensaios de carga, testes de restauro, migrations, concorrência entre múltiplas instâncias ou a suite .NET.
- `GabineteFlow_Stress.postman_collection.json` é uma coleção anterior de carga sequencial e não foi usada para os números de aprovação desta revisão. Não representa por si só concorrência real ou um benchmark.
- A suite completa conserva os dados na base apenas durante a execução e não tenta apagar individualmente histórico clínico/financeiro: o isolamento termina ao remover a base descartável.

## Resultado verificado em 20/10/2026

CLI Postman 1.74.0, API HTTPS real e PostgreSQL 18 descartável: **216 pedidos HTTP, 861 asserções e zero falhas**. Os quatro pedidos adicionais ao inventário são os POST internos às duas corridas paralelas. Inclui a recusa 503 esperada do callback Mailgun sem signing key. A execução terminou com código zero. O modo `test:api:ui` também foi verificado: prepara o ambiente e elimina a API, a base e o ficheiro de ambiente ao terminar. Os tempos observados não constituem um objetivo de desempenho do produto.
