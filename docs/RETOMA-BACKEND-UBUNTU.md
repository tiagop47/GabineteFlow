# Retoma do backend no Ubuntu Server

Ponto de partida em `dev` após [0d156be](https://github.com/tiagop47/GabineteFlow/commit/0d156be9b972ab32be24039b828f457dddcd845b). Este plano regista o que ficou por verificar na mudança de máquina.

## Validação no Ubuntu em 29 de dezembro de 2026

- Em [0d156be](https://github.com/tiagop47/GabineteFlow/actions/runs/52404880216), passaram os 775 unitários e os 295 de Admin. A execução foi cancelada durante a integração, sem falhas registadas até então. O teste de ligação ao XD real foi ignorado.
- Em [dev, b820c71](https://github.com/tiagop47/GabineteFlow/actions/runs/52405378724), passaram 1 951 testes de backend, sem falhas. Ficaram de fora a ligação ao XD real, o volume e os planos SQL.
- Base local em `5dd6b1e9`, SDK 10.0.405, CSharpier 1.3.0 (913 ficheiros) e build Release sem avisos nem erros. PostgreSQL 18 e MariaDB 10.11 descartáveis, em portas locais dedicadas, com pooling normal.
- As seis suítes locais passaram com 1 952 aprovações (227 + 524 + 24 + 295 + 319 + 563), zero falhas e três exclusões na execução normal. Uma aprovação adicional face ao CI corresponde à nova regressão das contrapropostas. Os 167 casos de comunicações já estão incluídos.
- [Capacidade e escalabilidade](ESCALABILIDADE-UBUNTU.md) regista a medição de 2 000 leituras, os limites por VPS e os ensaios em falta.

## 1. Confirmar a base antes de otimizar

- [x] Consultar o [GitHub Actions](https://github.com/tiagop47/GabineteFlow/actions) para o commit de código e para a ponta de `dev`. Registar o SHA, as falhas e os testes ignorados.
- [x] No Ubuntu, confirmar o SDK definido em [global.json](../backend/global.json) e usar PostgreSQL 18 e MariaDB 10.11 descartáveis. Seguir [TESTES.md](TESTES.md) e o [workflow de CI](../.github/workflows/ci.yml) para configurar `GABINETEFLOW_TEST_POSTGRES` e `GABINETEFLOW_TEST_XD_MARIADB`. Nunca usar dados ou credenciais de produção.
- [x] Executar a partir da raiz, com os serviços de teste prontos.

```bash
git status -sb
git rev-parse HEAD
cd backend
dotnet --version
dotnet tool restore
dotnet csharpier check .
dotnet build ../GabineteFlow.slnx -c Release
for suite in Domain.Tests Application.Tests Infrastructure.Tests Admin.Tests Infrastructure.Integration.Tests Api.Integration.Tests
do
  dotnet test "Tests/$suite/$suite.csproj" -c Release --no-build || exit 1
done
```

- [x] Confirmar que os 167 casos selecionados de comunicações terminam. No Windows, a última execução em série foi interrompida com 165 aprovados. O build Release teve zero avisos e erros. Passaram os 775 unitários e os 60 casos selecionados da API. Houve falhas de transporte Npgsql em paralelo. A repetição em série usou `Pooling=false`. Reproduzir primeiro com a configuração normal do CI e isolar uma variável de cada vez se a falha voltar. Manter os testes de concorrência.
- [x] Volume em separado com `GABINETEFLOW_VOLUME=1`. Passou em 8 min 19 s. Os 12 fluxos cumpriram o limite de 500 ms e não houve leituras sequenciais detetadas nas tabelas grandes monitorizadas.
- [ ] Ligação XD real excluída por falta de uma instalação de testes autorizada. Os testes XD com MariaDB descartável passaram.

### Comunicações no Ubuntu

Passaram 167 de 167 em 2 min 22 s, sem falhas de transporte. O filtro original do Windows não ficou registado. A seleção abaixo foi reconstruída por classe e a suíte completa de infraestrutura também passou (319 aprovados e apenas o XD real ignorado).

```bash
dotnet test backend/Tests/Infrastructure.Integration.Tests -c Release --no-build \
  --filter 'FullyQualifiedName~CommunicationsDispatchTests|FullyQualifiedName~BirthdayDispatchTests|FullyQualifiedName~CommunicationsConcurrencyTests|FullyQualifiedName~OutboxRetentionTests|FullyQualifiedName~OutboxIntegrityTests|FullyQualifiedName~SendSafeguardsTests'
```

## 2. Completar o benchmark perf78

No Windows, o [teste de planos SQL](../backend/Tests/Api.Integration.Tests/QueryExplainTests.cs) escreveu sete relatórios HTTP e falhou antes de medir a outbox. O interceptor esperava a reserva como primeira leitura. A recuperação de mensagens interrompidas faz agora uma consulta prévia.

- [x] Ajustar a captura para distinguir a leitura de recuperação da reserva. Manter as verificações de `FOR UPDATE SKIP LOCKED` e `UPDATE communications.outbox_messages`. Interromper antes de contactar qualquer fornecedor e manter o rollback da medição.
- [x] Repetir com PostgreSQL 18 descartável em `127.0.0.1:55494`, base `postgres`, utilizador `gabineteflow`. Definir `GABINETEFLOW_TEST_POSTGRES` para essa instância e `GABINETEFLOW_QUERY_EXPLAIN` para uma pasta temporária fora do repositório. Em `backend/`, executar `dotnet test Tests/Api.Integration.Tests -c Release --filter FullyQualifiedName~QueryExplainTests`. Confirmar os sete relatórios HTTP e o ficheiro `outbox-claim.json`.
- [x] Medir novamente no Ubuntu antes de mudar código. Comparar na mesma máquina e com os mesmos dados. Guardar planos e tempos como artefactos privados. O resumo abaixo é a referência do Windows, sem os ficheiros brutos.

### Referência do Ubuntu

Passou em 18 min 34 s, incluindo a carga. Confirmados sete relatórios HTTP com nove amostras cada e `outbox-claim.json` com nove planos do UPDATE. O intercetor deixa passar a leitura de recuperação, verifica a reserva e interrompe o worker antes do envio. A medição do UPDATE usa rollback. O plano usou `IX_outbox_messages_Status_NextAttemptAt` e a chave primária.

| Fluxo | Mediana HTTP | Comandos SQL | Soma das medianas SQL |
| --- | ---: | ---: | ---: |
| Agenda diária | 179,08 ms | 24 | 16,237 ms |
| Hoje | 81,94 ms | 19 | 15,197 ms |
| Pesquisa de pacientes | 59,42 ms | 5 | 76,605 ms |
| Horários públicos | 64,70 ms | 11 | 3,973 ms |
| Agenda semanal | 52,42 ms | 6 | 34,382 ms |
| Atividade mensal | 32,66 ms | 5 | 94,172 ms |
| Caixa diária | 19,28 ms | 6 | 1,668 ms |
| Reserva da outbox | — | 1 | 0,538 ms |

Mesmas contagens sintéticas da referência Windows. Os planos são execuções independentes com instrumentação e podem demorar mais que o pedido HTTP original. Não subtrair os tempos nem inferir um efeito causal da mudança de sistema operativo. O ensaio concorrente terminou antes da captura HTTP. Os planos brutos ficam fora do Git em `~/.local/state/gabineteflow/perf78-20261229/`, juntamente com o patch temporário e o resumo do ensaio de leituras.

### Referência do Windows com dados sintéticos

5 gabinetes, 40 profissionais, 30 000 pacientes, 402 800 marcações, 278 406 movimentos e 20 445 mensagens. Duas execuções de aquecimento e nove amostras. Os tempos SQL são somas das medianas dos planos medidos separadamente.

| Fluxo | Mediana HTTP | Comandos SQL | Execução SQL |
| --- | ---: | ---: | ---: |
| Agenda diária | 236,0 ms | 24 | 7,11 ms |
| Hoje | 119,7 ms | 19 | 7,34 ms |
| Pesquisa de pacientes | 99,4 ms | 5 | 71,22 ms |
| Horários públicos | 94,0 ms | 11 | 2,16 ms |
| Agenda semanal | 70,1 ms | 6 | 7,95 ms |
| Atividade mensal | 54,0 ms | 5 | 26,17 ms |
| Caixa diária | 32,6 ms | 6 | 1,05 ms |

### Medição após otimizar a Agenda

A repetição em `ad0ffeed` passou em 18 min 22 s, com os oito relatórios e contagens de dados idênticas à referência do Ubuntu. A Agenda diária passou de 24 para 18 comandos e a mediana de 179,08 para 85,74 ms. Ver [comparação e limites](ESCALABILIDADE-UBUNTU.md#agenda-diária-após-o-agrupamento). Os planos privados da repetição estão na subpasta `agenda-ad0ffeed`.

## 3. Prioridades após a validação

1. **Agenda diária e Hoje.** Identificar consultas repetidas, tempos de ida e volta e custos de materialização. Medir antes e depois. Preservar permissões por clínica, ordenação e intervalos horários.
2. **Pesquisa de pacientes.** Inspecionar `EXPLAIN (ANALYZE, BUFFERS)` com pesquisas comuns e raras. Só propor índices se os planos demonstrarem benefício. Preservar paginação e isolamento entre organizações.
3. **Contrapropostas.** Verificar paridade entre leitura e escrita para propostas expiradas e datas incompletas. O caso de proprietário em branco já tem cobertura. O teste `Missing_request_deadline_blocks_both_proposal_slots_and_proposing` reproduziu um pedido pendente sem prazo em que a consulta devolvia 409 e a escrita 200. Após a correção, ambas devolvem 409 e a versão mantém-se. Manter a revalidação dentro da transação.
4. **Fronteiras do Admin.** A verificação percorre agora todos os serviços e deteta novos acessos a persistência fora das exceções existentes. Avaliar uma separação física apenas se resolver um acoplamento concreto.

Para cada alteração, registar a regressão que o teste deteta ou a melhoria medida, rever o diff e manter alterações mecânicas separadas das funcionais.
