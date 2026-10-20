# Revisão de regras de negócio e controlo de acesso — 20/10/2026

**Atualização:** as cinco falhas foram corrigidas posteriormente nesta sessão. O contrato, a migração e as implicações para dados existentes estão em [Correções](CORRECOES.md). Os resultados abaixo documentam a revisão anterior às correções.

## Avaliação

O projeto tem uma base de engenharia cuidada, mas ainda não oferece as garantias que exigiria para um produto clínico de elevada confiança. A revisão encontrou cinco problemas reproduzíveis. O mais grave permite a um profissional obter acesso a informação clínica através de uma marcação que ele próprio cria.

Não existe uma certificação universal «nível FAANG». Para este produto, o critério útil é conseguir demonstrar as invariantes de autorização, integridade financeira, concorrência e operação. Os testes existentes verificam várias proteções importantes, mas não cobrem suficientemente combinações de ações permitidas.

## Âmbito e evidência

- Revisão do estado atual da árvore de trabalho, incluindo alterações locais já existentes; não apenas do último commit.
- Leitura de autenticação, autorização por estabelecimento/profissional, acesso clínico, marcações, persistência, caixa, relatórios e respetivos testes.
- PostgreSQL 18 descartável, sem volumes persistentes, em `127.0.0.1:55433`. As fixtures criaram bases isoladas.
- Quatro testes de reprodução percorreram HTTP, autenticação, CSRF, autorização e PostgreSQL reais. O quinto isolou o cálculo do fecho com repositório simulado; não chamou o XD.
- Os cinco testes verificam o comportamento seguro esperado e falharam por violação dessas expectativas. A compilação terminou com sucesso; estas falhas não são erros de infraestrutura.
- 117 testes existentes passaram: unitários de aplicação e grupos `PractitionerClinicalAccessTests`, `EditableCatalogTests` e `TenantIsolationTests`.
- Não foram alteradas as implementações, publicadas mudanças, nem usados dados de produção. Não foi executada a suite completa, um pentest externo, uma avaliação de dependências ou um ensaio de carga.

Evidência: [reproduções](AuditBusinessRulesProbeTests.cs.txt), [resultados dos cinco casos](business-rules.trx) e [117 testes existentes](existing-checks.trx).

## 1. P1 — Criar uma marcação própria concede acesso clínico

**Referências:** `backend/src/GabineteFlow.Infrastructure/Repositories/PatientPrivacyRepository.cs:20`, `backend/src/GabineteFlow.Application/Services/PatientPrivacyService.cs:105`, `backend/src/GabineteFlow.Api/Team/EmployeeAccessFilter.cs:87`.

O acesso exige apenas uma marcação não cancelada e sem aprovação pendente entre o paciente e o profissional. O mesmo profissional pode criar essa marcação para si. Não há uma autorização clínica independente da ação usada para obter acesso.

**Reprodução:** um profissional sem relação com um paciente recebe 403 ao pedir o histórico clínico. Cria uma marcação própria para esse paciente através de `POST /api/appointments`, que responde 201. A mesma leitura passa a responder 200. O teste usa uma marcação futura: não foi necessário prestar cuidados. O endpoint de opções de pacientes também permite descobrir identificadores por pesquisa.

**Impacto:** acesso às notas partilhadas anteriores de um paciente que o profissional não tinha autorização para consultar antes da marcação. A filtragem das notas confidenciais de colegas continua a existir; a falha não implica leitura dessas notas.

**Correção:** representar a relação de cuidados/autorização clínica separadamente e definir quem a pode conceder. Uma ação do próprio interessado não deve bastar para alargar o seu acesso. Testar a sequência completa «403 → autoagendamento → leitura», incluindo cancelamento e consultas futuras.

## 2. P1 — Valores numéricos inválidos entram nos movimentos de caixa

**Referências:** `backend/src/GabineteFlow.Domain/Entities/CashMovement.cs:22`, `backend/src/GabineteFlow.Api/DependencyInjection.cs:253`, `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs:609`.

A conversão JSON admite números para enums. `CashMovement.Create` verifica o montante e os textos, mas não verifica se `Type` e `Method` pertencem aos conjuntos definidos. A configuração da tabela também não estabelece CHECK constraints para esses conjuntos.

**Reprodução HTTP confirmada:** `POST /api/cash-register/movements` com `{"type":"Income","method":999,"amount":100,"description":"Invalid payment method"}` responde 201, quando deveria rejeitar o pedido.

**Impacto:** entram dados financeiros inválidos. Pela leitura do cálculo do resumo, uma receita com esse método fica fora de todos os cinco somatórios de receitas e, consequentemente, de `TotalIncome`, apesar de existir na lista de movimentos. Esta consequência foi estabelecida pelo código; o teste HTTP verificou a aceitação do movimento.

**Correção:** validar ambos os enums no domínio, restringir a desserialização conforme o contrato e adicionar constraints na base de dados. Cobrir números desconhecidos, campos omitidos e combinações válidas por tipo de movimento.

## 3. P1 — Agenda truncada silenciosamente contamina os relatórios

**Referências:** `backend/src/GabineteFlow.Infrastructure/Repositories/ClinicRepository.cs:519`, `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs:761`.

`ListAppointmentsAsync` aplica `Take(1000)` sem paginação ou indicação de resultado incompleto. `GetActivityReportAsync` reutiliza essa mesma lista para contar consultas e calcular receitas previstas e concluídas.

**Reprodução confirmada:** inserir 1.001 marcações válidas e não sobrepostas num intervalo de oito dias. O GET da lista responde com apenas 1.000. O teste confirma o truncamento pela API; a propagação para o relatório está demonstrada pelo uso direto desse método no cálculo.

**Impacto:** consultas desaparecem da resposta e os relatórios podem apresentar contagens e valores inferiores aos reais. O problema é plausível num gabinete com vários profissionais e um intervalo mensal.

**Correção:** executar os agregados dos relatórios na base de dados sobre o conjunto completo. Para a agenda, usar paginação explícita ou recusar intervalos demasiado volumosos com uma mensagem clara. Nunca apresentar uma lista parcial como completa.

## 4. P2 — Um cêntimo bloqueia a cobrança do saldo da consulta

**Referências:** `backend/src/GabineteFlow.Infrastructure/Repositories/ClinicRepository.cs:623`, `frontend/src/app/features/agenda/appointment-detail.ts:210`.

Qualquer receita associada à consulta ativa `PaymentRecorded`, independentemente do valor previsto. A proteção contra duplicação passa depois a bloquear todas as receitas adicionais dessa consulta. A interface também deixa de oferecer o formulário quando existe um pagamento.

**Reprodução confirmada:** criar uma consulta de 35 €, receber 0,01 € e tentar registar os 34,99 € restantes. O primeiro pedido responde 201, o segundo responde 409. A marcação fica com `PaymentRecorded=true`.

**Impacto:** um erro de operação ou um pagamento parcial deixa o fluxo sem forma de liquidar o saldo pela mesma consulta. O campo não é uma prova de liquidação integral. A base conserva o montante recebido; o problema está na regra de cobrança e recuperação.

**Correção:** explicitar o contrato financeiro. Se só existe pagamento integral, validar o montante e exigir autorização/motivo para diferenças. Se existem pagamentos parciais ou repartidos, modelar recebido, saldo e estado, com idempotência por pagamento e correções auditadas. Não remover simplesmente a proteção de concorrência existente.

## 5. P2 — Fecho apresenta «100% certo» com diferença total

**Referências:** `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs:727`, `frontend/src/app/features/reports/reports.html:218`.

O estado do fecho depende apenas de `cashDiff`. Diferenças em cartão e MBWay não impedem `Status="Exato"`. A interface interpreta esse estado como «Caixa Conferido: Contagem 100% Certa».

**Reprodução confirmada no cálculo da aplicação:** receitas de cartão de 100 €, numerário esperado zero e todas as contagens a zero. O resultado inclui `TotalDifference=-100` e `Status="Exato"`.

**Impacto:** o operador recebe uma confirmação positiva contraditória com a diferença global mostrada no mesmo resultado.

**Correção:** distinguir a conferência de numerário da conferência global e verificar diferenças por meio de pagamento. Não basta comparar apenas o total global, pois diferenças de sinais opostos podem compensar-se.

## Prioridade e critério de aceitação

1. Fechar o acesso clínico obtido por autoagendamento antes de disponibilizar informação real de pacientes.
2. Reforçar as invariantes financeiras e remover os resultados silenciosamente incompletos.
3. Converter as reproduções em regressões permanentes com expectativas aprovadas para o negócio.
4. Voltar a executar a suite completa, concorrência entre instâncias e cenários de volume após as correções.

Para reproduzir os testes, copiar `AuditBusinessRulesProbeTests.cs.txt` para a pasta de testes de integração com extensão `.cs`, configurar `GABINETEFLOW_TEST_POSTGRES` para PostgreSQL descartável com permissão CREATE DATABASE e executar o filtro `FullyQualifiedName~AuditBusinessRulesProbeTests`. Os testes estão guardados como `.txt` para esta revisão não introduzir falhas deliberadas na suite normal. O TRX regista os caminhos temporários originais.
