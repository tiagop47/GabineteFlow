# ADR-0001: Isolamento explícito por empresa e gabinete (sem RLS implícito)

- **Estado:** Aceite
- **Contexto:** O GabineteFlow opera com dados clínicos, financeiros e pessoais sujeitos a RGPD. Cada instalação serve uma única empresa com múltiplos gabinetes (`ClinicId`), existindo também operação multi-instância em VPS partilhada com bases de dados separadas por cliente.

## Alternativas consideradas

1. **Row-Level Security (RLS) ou Global Query Filters implícitos no EF Core:** reduzem boilerplate em consultas simples, mas escondem o filtro de âmbito, dificultam depuração de planos SQL e criam risco silencioso quando um job de fundo ou query raw executa sem contexto de sessão preenchido.
2. **Isolamento explícito por instalação + filtro explícito por `ClinicId` / `OrganizationId` (escolhida):** cada instalação tem a sua própria base de dados PostgreSQL, e todas as queries de leitura e escrita recebem explicitamente o identificador de gabinete ou organização.

## Decisão

- Cada cliente/empresa corre na sua própria base de dados e pilha isolada. A aplicação valida no arranque que não existem dados ambíguos de múltiplas empresas.
- Todas as queries nos repositórios filtram explicitamente por `ClinicId` / `OrganizationId` através do contexto do chamador (`ICallerContextAccessor`) e dos contratos de serviço.
- Os testes de integração (`Api.Integration.Tests`, `Infrastructure.Integration.Tests`) verificam explicitamente negação de acesso cruzado entre gabinetes e papéis.

## Consequências

- **Positivas:** zero "magia" implícita nas queries; planos SQL previsíveis; blast radius mínimo entre clientes; fácil auditoria de código e RGPD.
- **Trade-offs:** exige disciplina explícita na passagem de `ClinicId`/`OrganizationId` (mitigada por testes de âmbito e revisões automatizadas).
