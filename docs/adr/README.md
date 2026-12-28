# Architecture Decision Records (ADRs)

Registo conciso das decisões arquiteturais estruturantes do GabineteFlow, incluindo contexto, alternativas consideradas, decisão e consequências verificáveis.

| ADR | Título | Estado |
| --- | --- | --- |
| [ADR-0001](0001-isolamento-explicito-por-instalacao.md) | Isolamento explícito por empresa e gabinete (sem RLS implícito) | Aceite |
| [ADR-0002](0002-concorrencia-otimista-e-idempotencia.md) | Concorrência otimista (`409 Conflict`) e `Idempotency-Key` ponta a ponta | Aceite |
| [ADR-0003](0003-arquitetura-modular-e-fronteiras-automaticas.md) | Monólito modular (`Hosts / Modules / Core`) e guardas automáticos de fronteira | Aceite |
| [ADR-0004](0004-isolamento-admin-e-backups-cifrados.md) | Isolamento do painel Admin em loopback/SSH e backups cifrados verificados | Aceite |
