# Retoma do backend no Ubuntu Server

Ponto de partida em `dev` após [0d156be](https://github.com/tiagop47/GabineteFlow/commit/0d156be9b972ab32be24039b828f457dddcd845b). Este plano regista o que ficou por verificar na mudança de máquina.

## 1. Confirmar a base antes de otimizar

- [ ] Consultar o [GitHub Actions](https://github.com/tiagop47/GabineteFlow/actions) para o commit de código e para a ponta de `dev`. Registar o SHA, as falhas e os testes ignorados.
- [ ] No Ubuntu, confirmar o SDK definido em [global.json](../backend/global.json) e usar PostgreSQL 18 e MariaDB 10.11 descartáveis. Seguir [TESTES.md](TESTES.md) e o [workflow de CI](../.github/workflows/ci.yml) para configurar `GABINETEFLOW_TEST_POSTGRES` e `GABINETEFLOW_TEST_XD_MARIADB`. Nunca usar dados ou credenciais de produção.
- [ ] Executar a partir da raiz, com os serviços de teste prontos.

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

- [ ] Confirmar que os 167 casos selecionados de comunicações terminam. No Windows, a última execução em série foi interrompida com 165 aprovados. O build Release teve zero avisos e erros. Passaram os 775 unitários e os 60 casos selecionados da API. Houve falhas de transporte Npgsql em paralelo. A repetição em série usou `Pooling=false`. Reproduzir primeiro com a configuração normal do CI e isolar uma variável de cada vez se a falha voltar. Manter os testes de concorrência.
- [ ] Verificar separadamente os testes opcionais de volume e XD. Usar apenas uma instalação XD de testes autorizada. Registar exclusões e respetivos motivos.

## 2. Completar o benchmark perf78

O [teste de planos SQL](../backend/Tests/Api.Integration.Tests/QueryExplainTests.cs) escreveu sete relatórios HTTP e falhou antes de medir a outbox. O interceptor esperava a reserva como primeira leitura. A recuperação de mensagens interrompidas faz agora uma consulta prévia.

- [ ] Ajustar a captura para distinguir a leitura de recuperação da reserva. Manter as verificações de `FOR UPDATE SKIP LOCKED` e `UPDATE communications.outbox_messages`. Interromper antes de contactar qualquer fornecedor e manter o rollback da medição.
- [ ] Repetir com PostgreSQL 18 descartável em `127.0.0.1:55494`, base `postgres`, utilizador `gabineteflow`. Definir `GABINETEFLOW_TEST_POSTGRES` para essa instância e `GABINETEFLOW_QUERY_EXPLAIN` para uma pasta temporária fora do repositório. Em `backend/`, executar `dotnet test Tests/Api.Integration.Tests -c Release --filter FullyQualifiedName~QueryExplainTests`. Confirmar os sete relatórios HTTP e o ficheiro `outbox-claim.json`.
- [ ] Medir novamente no Ubuntu antes de mudar código. Comparar na mesma máquina e com os mesmos dados. Guardar planos e tempos como artefactos privados. O resumo abaixo é a referência do Windows, sem os ficheiros brutos.

### Medição local com dados sintéticos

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

## 3. Prioridades após a validação

1. **Agenda diária e Hoje.** Identificar consultas repetidas, tempos de ida e volta e custos de materialização. Medir antes e depois. Preservar permissões por clínica, ordenação e intervalos horários.
2. **Pesquisa de pacientes.** Inspecionar `EXPLAIN (ANALYZE, BUFFERS)` com pesquisas comuns e raras. Só propor índices se os planos demonstrarem benefício. Preservar paginação e isolamento entre organizações.
3. **Contrapropostas.** Verificar paridade entre leitura e escrita para propostas expiradas e datas incompletas. O caso de proprietário em branco já tem cobertura. Manter a revalidação dentro da transação.
4. **Fronteiras do Admin.** Detetar dependências proibidas em serviços novos sem depender de uma lista fixa de ficheiros. Avaliar uma separação física apenas se resolver um acoplamento concreto.

Para cada alteração, registar a regressão que o teste deteta ou a melhoria medida, rever o diff e manter alterações mecânicas separadas das funcionais.
