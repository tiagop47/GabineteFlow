# Revisão de código — 22/10/2026

**Estado posterior:** os quatro pontos foram corrigidos no código. O contrato e a migração estão descritos em [Correções](CORRECOES.md). Os resultados abaixo conservam a evidência anterior às correções.

Revisão da árvore limpa correspondente a `5291633749223561a419b6fe3b0f583c03648aac`. Não foram alteradas implementações, configurações de utilização ou bases de dados. P1 significa prioridade alta; P2, média. Não são apresentadas como atuais as falhas das revisões anteriores que já foram corrigidas.

## 1. P1 — Um líder pode repor a password global de uma conta partilhada com outra organização

**Local principal:** `backend/src/GabineteFlow.Api/Team/TeamAdministrationService.cs:933–950`. A remoção de colaborador tem o mesmo problema de âmbito em `906–911`.

**Pré-condição:** modo multi-tenant, a mesma conta Identity com acessos nas organizações A e B, e um registo de colaborador ativo em B. O modelo permite este estado: os índices de colaboradores, acessos e liderança são por organização/estabelecimento e utilizador. `AdminApplicationService.AssociateUserAsync` pode conceder acessos da mesma conta em organizações diferentes; `CreateAsync(ExistingUserId)` pode associá-la à equipa quando já tem acesso a B.

O líder de B pode chamar `POST /api/team/members/{id}/reset-password`. O serviço confirma a liderança em B, mas a proteção da conta de destino só procura liderança **em B**. Depois chama `UserManager.ResetPasswordAsync` sobre a conta Identity global e devolve a password temporária ao líder de B. Se a conta também for líder de A, essa condição não impede a operação. A password temporária permite autenticar a identidade partilhada e substituir a password, preservando os acessos em A. É uma possibilidade de tomada de conta entre organizações.

`DeleteAsync` também aplica um bloqueio global até `DateTimeOffset.MaxValue` e roda o security stamp ao remover apenas o colaborador de B, impedindo a utilização da conta em A.

**Evidência:** inspeção do fluxo de autorização, associação, configuração dos índices e operações Identity. Não foi executada uma reprodução HTTP/PostgreSQL deste cenário. A configuração VPS versionada tem `Tenancy__Enabled=false`; esta falha exige a configuração multi-tenant.

**Correção:** separar a gestão da associação à organização da recuperação da identidade global. A remoção deve revogar os acessos locais. Contas partilhadas não devem permitir reposição de password conhecida por outro líder; usar recuperação controlada pelo titular/plataforma ou impedir esse fluxo para contas partilhadas, com verificação global. Uma consulta limitada ao tenant atual não basta. Cobrir conta membro de A/B e conta líder em A/membro em B.

## 2. P1 — A anonimização conserva uma ligação que permite recuperar a identidade pelo XD

**Locais:** `backend/src/GabineteFlow.Infrastructure/Repositories/PatientPrivacyRepository.cs:67` e `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs:453–488`.

`AnonymizeAsync` substitui nome/contactos/NIF e desativa o paciente, mas conserva `CustomerReferences`. `GetAppointmentAsync` carrega essa referência e, com `enrichXd=true`, consulta e devolve o cliente XD sem verificar se o paciente foi anonimizado. A leitura do paciente só acontece depois do enriquecimento e não há uma recusa por anonimização.

**Sequência:** paciente importado/associado ao XD, com consulta histórica → anonimização → `GET /api/appointments/{id}?enrichXd=true` por um operador autorizado. O nome local pode ser «Paciente anonimizado», mas `xd.customer` volta a conter nome, NIF, email e telefone originais. Contradiz a garantia de remoção da ligação identificativa apresentada pelo próprio fluxo.

**Reprodução unitária executada:** `Anonymized_patient_must_not_be_reidentified_by_appointment_enrichment` chama o serviço real com um paciente passado por `Patient.Anonymize` e a referência conservada. A expectativa de cliente XD nulo falha; o serviço devolve os dados originais. O repositório e a interface XD são simulados: não foi exercitado o adaptador MariaDB nem o endpoint HTTP. A conservação da referência foi verificada no código do repositório.

**Correção:** representar explicitamente a anonimização e bloquear o enriquecimento identificativo, além de cortar ou tornar inacessível a associação externa nesse fluxo. Rever referências de todos os gabinetes da organização, pois o paciente é partilhado. Acrescentar regressão HTTP com paciente ligado ao XD antes da anonimização. Não basta ocultar o nome na interface.

## 3. P2 — Despesas e fundos sem numerário alteram indevidamente o saldo físico da gaveta

**Local:** `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs:633–637`.

O cálculo filtra receitas por método, mas soma todas as despesas, sangrias e fundos independentemente de `Method`. O formulário de movimentos oferece todos os métodos para todos os tipos e o domínio aceita essas combinações.

**Reprodução unitária executada:** fundo de 100 € em numerário e despesa de 25 € por cartão. `GetDailyCashRegisterAsync` devolve `ExpectedCashDrawer=75`, quando a gaveta continua com 100 €. O teste `Card_expense_must_not_reduce_physical_cash` falha com esperado `100`, real `75`. O fecho cego usa o mesmo saldo, podendo classificar uma contagem física correta como sobra. Um fundo por transferência também aumenta indevidamente a gaveta.

**Correção:** calcular o saldo físico só com movimentos em numerário. Se fundo/sangria forem exclusivamente físicos, rejeitar combinações não monetárias no servidor e refletir essa regra no formulário. Manter os totais contabilísticos separados do numerário esperado.

## 4. P2 — A data omitida da caixa é resolvida em UTC, podendo consultar o dia anterior

**Locais:** `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs:602–605` e `661–664`.

Com `date` omitida, a data é retirada do relógio UTC antes de obter o fuso do gabinete. O serviço constrói depois os limites do dia nesse fuso. Assim, às 23:30 UTC de 22/10/2026, já 00:30 de 23/10 em Lisboa, `GET /api/cash-register/summary` sem data consulta 22/10. A reconciliação repete a escolha UTC para consultar o XD. Uma data inválida também é silenciosamente substituída pela data UTC.

**Reprodução unitária executada:** relógio fixo em `2026-10-22T23:30:00Z`, gabinete `Europe/Lisbon`, data nula. `Default_cash_day_must_use_clinic_time_zone` falha com esperado `2026-10-23`, real `2026-10-22`.

**Limite do impacto:** o ecrã atual da caixa envia explicitamente a data selecionada; esse percurso evita a falha. O problema afeta chamadas que usam o parâmetro opcional omitido e a semântica de datas inválidas.

**Correção:** resolver primeiro o fuso do gabinete e calcular o dia local uma única vez, partilhando-o entre resumo e XD. Rejeitar uma data fornecida mas inválida em vez de apresentar números de outro dia.

## Verificação e limites

- Compilação das reproduções e dos projetos necessários: passou.
- Testes existentes executados agora: **79 de domínio + 114 unitários de aplicação passaram**.
- Três reproduções novas com expectativas corretas: **as três falharam pelos comportamentos descritos**, sem erros de infraestrutura.
- Nesta sessão, antes desta revisão: **175 testes Angular passaram**; a coleção Postman passou a validação estática com 215 pedidos com asserções e 95/95 operações de controllers representadas. Validação estática não é execução da API.
- Não foi executada a suite de integração PostgreSQL, E2E, ensaio de carga ou verificação de produção. O daemon Docker local estava indisponível na verificação anterior; não foi iniciado para esta revisão.
- A inspeção concentrou-se em autenticação/autorização, gestão de equipas, isolamento de organizações, anonimização, agenda/marcação pública, caixa e publicação/backups. Não constitui auditoria exaustiva de todos os ficheiros nem pentest.

As reproduções ficaram fora da suite normal, em `.local/review-2026-10-22/ReviewProbes.csproj`. Executar a partir da raiz:

```powershell
dotnet test .local/review-2026-10-22/ReviewProbes.csproj --artifacts-path .local/review-2026-10-22/artifacts --disable-build-servers -m:1 --logger 'trx;LogFileName=review-probes.trx' --results-directory .local/review-2026-10-22/results -p:NuGetAudit=false
```

Cópia do código de reprodução: [ReviewProbes.cs.txt](ReviewProbes.cs.txt). Resultados TRX locais em `.local/review-2026-10-22/results/`. O código da aplicação não foi corrigido nesta revisão.
