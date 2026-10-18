# Redução de dívida técnica

**Estado atual após correção do build:** DemoSeeder e --seed-demo foram retirados da implementação. Os testes já não dependem da classe removida; verificam que o comando antigo é recusado antes de inicialização. As referências ao seed transacional abaixo descrevem a versão anteriormente validada, entretanto substituída pela remoção completa. Para testar a solução com APIs em execução, usar `scripts/Testes.ps1`, que isola artefactos e não termina processos.

Verificação posterior desta versão: `dotnet build GabineteFlow.slnx --disable-build-servers -m:1` aprovado com zero avisos/erros; `scripts/Testes.ps1` aprovado com 71 Admin, 161 Application e 35 Domain, sem testes ignorados. Resolvidos registos de serviços em falta após refatoração, referências ao seed removido e caminho Tests da solução raiz. Acrescentada verificação de resolução dos construtores de todos os controladores pelo host da aplicação.

Verificação final com recompilação integral (`--no-incremental`), incluindo o teste novo de resolução dos controladores: 71 Admin + 162 Application + 35 Domain = 268 aprovados, zero skipped, build sem avisos/erros. O script compila explicitamente antes de executar, para evitar depender de artefactos anteriores.

## Lote de 18/10/2026

| Problema observado | Correção | Garantia validada |
|---|---|---|
| Consulta de perfil duplicada; sessão aceitava profissional inativo enquanto o filtro recusava | ActiveStaffProfileResolver partilhado, com funcionário e profissional ativos, gabinete e organização | Desativar profissional retira capacidades de agenda/marcação sem novo login; endpoints recusam e logout continua disponível |
| Permissões inferidas de nomes de controladores, incluindo todos os GET futuros | EmployeeAccessAttribute apenas nos métodos autorizados, negando os restantes por omissão | Nova ação GET de Appointments sem metadata não fica acessível; agenda própria e marcações mantêm restrições |
| Divergências de schema ocultadas por Ignore(PendingModelChangesWarning) | Supressões removidas nas duas APIs; teste de snapshot Admin acrescentado | Modelos devem corresponder às migrations; erro não é silenciado no arranque/migração |
| DemoSeeder criava conta com password fixa e inventava empresa, liderança com UserId inválido e licenças | Exige Development standalone e conta/gabinete/propriedade já provisionados; não provisiona dados comerciais nem identidades | Produção e tenancy rejeitados antes de resolver a base de dados; credenciais existentes preservadas |
| Seed podia deixar dados parciais ou duplicar dados sob concorrência | Transação única e advisory lock PostgreSQL | Falha no último passo deve reverter os passos anteriores; repetição concorrente não duplica o conjunto |

Este lote não executa alterações na base real, migrations, seeds nem chamadas a fornecedores. Não altera palavras-passe existentes nem arranca serviços de diagnóstico.

Validação executada: suite Application com 161 testes aprovados, suite Admin com 71 testes aprovados e, após acrescentar a transação do seed, três testes específicos aprovados (bloqueio de Production/tenancy e rollback/repetição concorrente). PostgreSQL descartável, sem testes ignorados nestas execuções; builds das duas APIs incluídos, sem erros ou avisos. Sem alterações frontend neste lote.

## Trabalho seguinte por prioridade

### Refatoração de legibilidade — 2026-10-18

`AdminApplicationService` passa a fachada compatível para os consumidores existentes. Os casos de uso de subscrições e módulos vivem em `SubscriptionAdminService`; listagem/configuração/validação/arquivo de integrações e respetiva auditoria vivem em `IntegrationAdminService`. O host injeta os serviços scoped; o construtor de dois argumentos mantém compatibilidade com chamadas diretas existentes. A fixture HTTP utiliza os registos reais dos serviços, substituindo apenas o repositório, para não esconder erros de DI.

Esta extração preserva os DTOs, limites de utilizadores, âmbito organizacional das licenças, fronteiras transacionais, retenção e bloqueios de custos. Testes de isolamento das integrações cobrem XD, USendit e Mailgun, tanto para associação a gabinete de outra empresa como para edição de ligação de outra empresa. Não foram adicionados projetos, migrations ou transportes.

Restam oportunidades concretas: separar organizações/acessos e métricas da fachada, reduzir duplicação entre configurações de fornecedores e eliminar consultas repetidas nas projeções de integrações. `GetPlatformMetricsAsync` ainda calcula contagens de consultas/SMS/email com fatores estáticos por gabinete; não são contagens reais de consumo e precisam de contrato e implementação próprios. Não alterar esses números silenciosamente durante a extração de serviços.

1. **Segurança de contas:** mudança de password pelo próprio administrador, política de credenciais de produção, MFA e gestão de contas administrativas. Não redefinir passwords silenciosamente. Recuperação operacional por email depende de confirmação de endereços e integração autorizada; envios continuam bloqueados.
2. **Propriedade dos dados:** confirmar a correspondência comercial dos gabinetes após a fusão local descrita em LICENCIAMENTO-ORGANIZACAO.md. Não inferir a empresa por nomes/NIFs de demonstração. Qualquer reparação exige backup, revisão de conflitos e auditoria.
3. **Autorização:** consolidar capacidades e políticas de Admin/Receção/Líder e os contratos frontend, preservando a fronteira entre licenciamento organizacional e acesso individual. O lote atual centraliza apenas o perfil ativo e a política de entrada dos funcionários.
4. **Configuração:** retirar credenciais de desenvolvimento dos ficheiros versionados através de provisionamento/documentação que mantenham o arranque local previsível; separar explicitamente configuração de produção.
5. **Integrações e custos:** concluir integrações reais só após autorização, com simulação de falhas, deduplicação, limites e auditoria. Não transformar endpoints de demonstração em sucessos fictícios.
6. **Entrega:** consolidar alterações pendentes em commits/PRs por tema, checks automáticos e revisão de migrations. O workspace contém alterações concorrentes; este lote não as descarta nem as inclui num commit global.

Não existe uma percentagem fiável de dívida eliminada: os itens acima distinguem correções verificáveis de trabalho pendente.
