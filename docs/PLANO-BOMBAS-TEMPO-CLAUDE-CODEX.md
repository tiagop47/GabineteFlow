# PLANO: Correção de Bombas-Relógio e Defeitos Temporais

> Diagnóstico realizado em **02/11/2026** pelo agente Gemini (Antigravity).  
> Este documento organiza as 8 anomalias comportamentais e temporais identificadas na base de código, que afetam o funcionamento a curto prazo (15 minutos a 35 dias) e a longo prazo (6 a 12 meses em produção).
>
> **Revisto em 02/11/2026 pelo Claude Code contra o código:** várias soluções abaixo foram corrigidas (B1, B3, B7) e B5 foi adiado. Prevalece a entrada «Bombas-relógio B1–B8» em `COORDENACAO-AGENTES.md`.

---

## Divisão Sugerida de Trabalho

| Tarefa | Tema | Gravidade / Horizonte | Agente Sugerido |
| :--- | :--- | :--- | :--- |
| **B1** | Bloqueio de subscrição aos 35 dias (`AddMonths(1)`) | **Crítica** (35 dias) | Codex |
| **B2** | Ressurreição de pacientes anonimizados (RGPD) pelo XD | **Crítica** (15 minutos) | Claude Code |
| **B3** | Fuga de retenção e índice GiST em `communication_reservations` | **Alta** (meses/1 ano) | Codex |
| **B4** | Perda de lembretes SMS no limite de página (`ReminderRecovery`) | **Alta** (contínuo) | Claude Code |
| **B5** | Carga excessiva e N+1 a cada 15 min no `XdCustomerImportService` | **Média/Alta** (1 ano) | Claude Code |
| **B6** | Retenção e purga de `admin.platform_errors` | **Média** (meses/1 ano) | Codex |
| **B7** | Limpeza de imagens Docker órfãs em `atualizar.sh` (disco VPS) | **Média** (meses) | Codex |
| **B8** | Nome do gabinete no SMS de aniversário (vários gabinetes) | **Média** (contínuo) | Claude Code |

---

## Detalhe das Tarefas

### Tarefa B1 — Bloqueio de subscrição aos 35 dias (`now.AddMonths(1)`)
* **Problema:** Em `AdminApplicationService.CreateOrganizationAsync`, a subscrição inicial é gerada com `now.AddMonths(1)` e `GracePeriodDays = 5`. Numa VPS de cliente único sem gateway Stripe/pagamento automático, passados 35 dias `Subscription.IsOperational` devolve `false`. Isso tranca a gestão de equipa (`TeamAdministrationService`), invalida acessos (`DatabaseEstablishmentAccessService`) e **desliga os módulos de SMS e e-mail** (`OrganizationModules.HasModuleAsync`).
* **Ficheiros:**
  * `backend/src/GabineteFlow.Admin.Core/Services/AdminApplicationService.cs`
  * `backend/src/GabineteFlow.Admin.Domain/Entities/Subscription.cs`
  * `deploy/vps/instalar.sh` e testes do Admin.
* **Solução:**
  1. Em alinhamento com a decisão do utilizador de 31/10/2026 ("uma VPS por cliente, sem limites restritivos"), a subscrição criada no provisionamento deve ser perpétua/ativa sem prazo expirável a curto prazo (ex.: `now.AddYears(100)` ou flag de subscrição perpétua/auto-renovável).
  2. Ajustar `IsOperational` para considerar subscrições ativas de instalação local como perpétuas ou garantir renovação explícita.
* **Verificação:** Testar que uma organização criada continua operacional com `now.AddYears(1)`.

---

### Tarefa B2 — Ressurreição de pacientes anonimizados (RGPD) pelo importador XD
* **Problema:** Quando um paciente é anonimizado via `PatientPrivacyRepository.AnonymizeAsync`, a sua linha em `CustomerReferences` é apagada por `ExecuteDeleteAsync`. Contudo, o cliente continua a existir na base MySQL do XD (que é só de leitura). A cada 15 minutos, o `XdCustomerImportService` corre `SyncAllXdCustomersAsync`; ao não encontrar o ID do cliente em `linkedIds`, trata-o como cliente novo não ligado e recria a ficha do paciente com o nome, NIF, telefone e data de nascimento originais do XD!
* **Ficheiros:**
  * `backend/src/GabineteFlow.Infrastructure/Repositories/PatientPrivacyRepository.cs`
  * `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs`
  * `backend/src/GabineteFlow.Domain/Entities/ExternalCustomerReference.cs` (ou nova entidade de supressão)
* **Solução:**
  1. Em vez de apagar fisicamente a referência externa, manter um registo de supressão/anonimização (ex.: flag `Anonymized` / `Supressed` na ligação XD, ou tabela `AnonymizedCustomerKeys`).
  2. No `SyncAllXdCustomersAsync`, ignorar chaves XD que estejam marcadas como suprimidas/anonimizadas, impedindo a recriação automática da ficha.
* **Verificação:** Teste de integração: sincronizar cliente XD -> anonimizar paciente -> correr nova sincronização XD -> confirmar que o paciente não é recriado.

---

### Tarefa B3 — Fuga de retenção em `communication_reservations`
* **Problema:** `RecipientGuard.TryReserveAsync` insere linhas na tabela `communications.communication_reservations` em cada envio. O método `ReleaseAsync` só é invocado em cancelamentos/erros. Em envios bem-sucedidos, as linhas nunca são removidas. A tabela possui um índice GiST com `tstzrange` (`communication_recipient_cooldown`). O serviço `OutboxRetention` limpa a outbox e quotas, mas não limpa as reservas.
* **Ficheiros:**
  * `backend/src/GabineteFlow.Communications/Delivery/OutboxRetention.cs`
* **Solução:**
  1. No método `RunOnceAsync` de `OutboxRetention`, adicionar a purga periódica de reservas expiradas:
     ```sql
     DELETE FROM communications.communication_reservations WHERE "BlockedUntil" < {0};
     ```
     com corte para reservas com mais de 2 a 7 dias (o cooldown real é de apenas 60 segundos).
* **Verificação:** Testar execução do `OutboxRetention` e verificar que reservas antigas são eliminadas da tabela.

---

### Tarefa B4 — Perda de lembretes SMS no limite de página (`ReminderRecovery`)
* **Problema:** Em `ReminderRecovery.CandidatesAsync`, a paginação é feita com:
  ```csharp
  appointment.StartsAt > start // onde start = page[^1].StartsAt
  ```
  Se houver consultas com exatamente o mesmo `StartsAt` no limite do lote (200), o filtro estrito `>` ignora as restantes consultas dessa mesma hora. No ciclo seguinte (15 min depois), o `after` reinicia a `null` e apanha o mesmo lote inicial, deixando as consultas empatadas para trás permanentemente.
* **Ficheiros:**
  * `backend/src/GabineteFlow.Communications/Delivery/ReminderRecovery.cs`
* **Solução:**
  1. Adicionar o `Id` como desempate na paginação determinística (keyset pagination):
     Guardar `(DateTimeOffset StartsAt, Guid Id)? after` e filtrar por:
     `appointment.StartsAt > after.StartsAt || (appointment.StartsAt == after.StartsAt && appointment.Id > after.Id)`.
* **Verificação:** Teste unitário/integração com 205 consultas marcadas para a mesma hora, garantindo que todas as 205 são recuperadas.

---

### Tarefa B5 — Otimização do `XdCustomerImportService` (escalabilidade a 1 ano)
* **Problema:** A cada 15 minutos, `SyncAllXdCustomersAsync` descarrega a totalidade dos clientes do XD para memória e faz um `GetXdMatchCandidatesAsync` que carrega todos os pacientes locais com subquery correlacionada `CustomerReferences.Any(...)`. Com anos de histórico e milhares de pacientes, isto provocará pausas de GC e sobrecarga no PostgreSQL.
* **Ficheiros:**
  * `backend/src/GabineteFlow.Application/Services/ClinicApplication.cs`
  * `backend/src/GabineteFlow.Infrastructure/Repositories/ClinicRepository.cs`
* **Solução:**
  1. Otimizar a consulta de `GetXdMatchCandidatesAsync` com um `LEFT JOIN` ou projeção direta sem subquery `Any` por linha.
  2. Avaliar leitura incremental no XD se o `SyncStamp` estiver disponível, ou processar em batches sem carregar coleções completas em memória.
* **Verificação:** Validar contagem de consultas SQL no repositório.

---

### Tarefa B6 — Retenção de erros da plataforma (`admin.platform_errors`)
* **Problema:** `PlatformErrorService.RecordErrorAsync` insere erros com stack traces completos. Não existe rotina de retenção automática em background. Com o passar dos meses, eventuais erros recorrentes (ex.: sondagens de bots externos, timeouts de fornecedor) enchem a tabela de diagnóstico.
* **Ficheiros:**
  * `backend/src/GabineteFlow.Admin.Core/Services/PlatformErrorService.cs`
  * `backend/src/GabineteFlow.Infrastructure/Services/DataRetentionService.cs`
* **Solução:**
  1. Adicionar parâmetro de retenção (ex.: `Retention:PlatformErrorDays`, por omissão 90 dias) e incluir a limpeza em lote no `DataRetentionService` ou num timer do serviço de erros.
* **Verificação:** Testar a eliminação de erros resolvidos/antigos além do período de corte.

---

### Tarefa B7 — Limpeza de imagens Docker órfãs no script `atualizar.sh`
* **Problema:** `deploy/vps/atualizar.sh` executa `docker compose build` a cada deploy. Imagens anteriores ficam como `<none>:<none>` (dangling). Ao fim de vários meses, o `/var/lib/docker/overlay2` consome vários gigabytes e pode esgotar o disco da VPS.
* **Ficheiros:**
  * `deploy/vps/atualizar.sh`
* **Solução:**
  1. Após o sucesso da verificação (`stage=complete`), adicionar um comando de limpeza seguro:
     ```bash
     docker image prune -f --filter "label=com.docker.compose.project=gabineteflow-vps" || true
     ```
* **Verificação:** Validar cenário de teste em `deploy/vps/tests/atualizar-test.sh`.

---

### Tarefa B8 — Atribuição do gabinete no SMS de aniversário
* **Problema:** Em organizações com múltiplos gabinetes, o `BirthdayDispatcher` corre gabinete a gabinete. O primeiro gabinete processa os pacientes gerais da empresa e coloca o seu próprio nome no SMS (`A equipa de {clinic.Name} deseja-lhe...`). Um paciente que apenas frequente o segundo gabinete recebe uma mensagem assinada pelo primeiro.
* **Ficheiros:**
  * `backend/src/GabineteFlow.Communications/Delivery/BirthdayDispatcher.cs`
* **Solução:**
  1. Se o paciente não tiver ligação XD específica a um gabinete, associar o envio ao gabinete onde o paciente teve a sua última consulta (ou à sede da empresa), em vez de depender da ordem alfabética dos IDs dos gabinetes.
* **Verificação:** Testar envio de aniversário com paciente associado a um gabinete secundário.
