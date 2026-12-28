# ADR-0002: Concorrência otimista (`409 Conflict`) e `Idempotency-Key` ponta a ponta

- **Estado:** Aceite
- **Contexto:** Numa clínica com vários postos de receção e profissionais a operar em simultâneo sobre a mesma agenda, caixa e saldo de SMS, pedidos concorrentes ou retries após queda de rede podem causar sobreposições, cobranças duplicadas ou envios duplicados.

## Alternativas consideradas

1. **Last-write-wins + retries cegos no frontend:** simples de implementar, mas inaceitável para caixa, vendas, marcações e consumo de créditos SMS.
2. **Locks distribuídos externos (Redis):** introduz nova dependência operacional sem benefício real face às capacidades transacionais nativas do PostgreSQL 18.
3. **Concorrência otimista + `Idempotency-Key` + locks transacionais no PostgreSQL (escolhida):** o backend é a fonte única de verdade e o cliente coopera explicitamente com versões e chaves de idempotência.

## Decisão

- Mutações críticas de domínio (marcações, perfis públicos, definições) usam controlo de versão otimista; conflitos devolvem `409 Conflict` / `412 Precondition Failed` sem sobrescrever silenciosamente o estado mais recente.
- Operações financeiras e de criação sensível (abertura de caixa, vendas, templates/comunicações, documentos fiscais) suportam `Idempotency-Key` persistente; respostas incertas (`0` / `408`) preservam a mesma chave no cliente para recuperação segura.
- Operações críticas no backend usam transações e advisory/row locks em `GabineteFlow.Persistence.Postgres` para serializar pontos de contenção (caixa, créditos SMS, emissão fiscal).

## Consequências

- **Positivas:** integridade financeira e operacional garantida sob carga concorrente e redes instáveis; zero necessidade de Redis.
- **Trade-offs:** a UI tem de tratar explicitamente conflitos de versão (`409`/`412`) e estados incertos de rede — comportamento coberto por testes Vitest e xUnit dedicados.
