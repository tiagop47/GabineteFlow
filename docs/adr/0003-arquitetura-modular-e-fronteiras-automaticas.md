# ADR-0003: Monólito modular (`Hosts / Modules / Core`) e guardas automáticos de fronteira

- **Estado:** Aceite
- **Contexto:** À medida que o produto cresceu (Agenda, Caixa/POS, Assinaturas, Comunicações, Faturação certificada, Admin), era necessário manter velocidade de entrega e transações ACID locais sem degradar em dependências circulares ou acoplamento entre camadas.

## Alternativas consideradas

1. **Microserviços independentes:** acrescenta latência de rede, transações distribuídas (Sagas) e complexidade operacional desproporcional à dimensão da equipa e do domínio.
2. **Projeto monolítico plano sem fronteiras verificadas:** rápido no início, mas degrada rapidamente com vazamento de HTTP para repositórios e acoplamento cruzado entre features.
3. **Monólito modular com fronteiras impostas em CI (escolhida):** organização física clara + testes automáticos de arquitetura.

## Decisão

- **Backend (`backend/src/`):**
  - `Hosts/`: `GabineteFlow.Api`, `GabineteFlow.Admin.Api`, `GabineteFlow.Hosting`
  - `Modules/`: `Admin`, `Communications`, `Invoicing`, `Scheduling`
  - `Core/`: `Domain`, `Application`, `Infrastructure`, `Persistence.Postgres`
- **Regras impostas automaticamente:**
  - `ApiArchitectureTests` e `AdminControllerArchitectureTests` verificam direção de dependências entre assemblies e proíbem `Microsoft.AspNetCore.Http` / `IHttpContextAccessor` nos repositórios de `Infrastructure` (substituídos por `ICallerContextAccessor`).
  - Controllers consomem interfaces segregadas (ISP) em vez de contratos monolíticos.
- **Frontend (`frontend/src/app/`):**
  - Camadas explícitas `core/` → `shared/` → `domain/` → `features/` + `layout/`, com fronteiras impostas por `eslint.config.mjs` (`--max-warnings 0`).

## Consequências

- **Positivas:** transações ACID locais, deploy simples, baixo acoplamento e prevenção automática de regressões arquiteturais em cada PR.
- **Trade-offs:** exige manter testes de arquitetura e regras de lint sincronizados sempre que novas camadas ou módulos são introduzidos.
