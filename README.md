# GabineteFlow

[![CI](https://github.com/tiagop47/GabineteFlow/actions/workflows/ci.yml/badge.svg)](https://github.com/tiagop47/GabineteFlow/actions/workflows/ci.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=tiagop47_GabineteFlow&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=tiagop47_GabineteFlow)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](backend/global.json)
[![Angular 22](https://img.shields.io/badge/Angular-22-DD0031?logo=angular&logoColor=white)](frontend/package.json)
[![PostgreSQL 18](https://img.shields.io/badge/PostgreSQL-18-4169E1?logo=postgresql&logoColor=white)](compose.yaml)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](Dockerfile)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Plataforma full-stack de gestão para clínicas e gabinetes de saúde (.NET 10, Angular 22, PostgreSQL 18), desenhada para operação real com isolamento por empresa/gabinete, conformidade RGPD, concorrência otimista e deploys automatizados em VPS.

**[Arquitetura](docs/ARQUITETURA.md)** · **[Guia de testes](docs/TESTES.md)** · **[Documentação](docs/README.md)**

---

## O que inclui

- **Agenda & Marcação Online:** multi-gabinete, regras de sobreposição/deslocação, equipamentos e marcação pública (`/marcar/:slug`).
- **Pacientes & RGPD:** fichas clínicas com acesso restrito por papel, auditoria de leituras, exportação e anonimização segura.
- **POS, Caixa & Faturação:** vendas, packs de sessões, fecho de caixa, integração opcional [XD Software](docs/XD-VALIDACAO.md) e módulo de faturação certificada ([Moloni](docs/FATURACAO-MOLONI.md)).
- **Comunicações (SMS & Email):** módulo isolado (`GabineteFlow.Communications`) para lembretes e aniversários com outbox persistente, saldo por empresa e proteção contra duplicados.
- **Operação & Segurança:** painel Admin isolado em loopback (túnel SSH), backups cifrados com restauro verificado e deploy via Docker + Caddy.

---

## Arquitetura

```mermaid
flowchart LR
    User["Equipa / Pacientes"] --> Caddy["Caddy (HTTPS / TLS)"]
    Caddy --> Spa["Angular 22 SPA"]
    Operator["Operador (SSH)"]

    subgraph Backend["Monólito Modular (.NET 10)"]
        Api["GabineteFlow.Api (REST, ETags, Auth)"]
        AdminApi["GabineteFlow.Admin.Api (Razor, Loopback)"]

        subgraph Core["Core"]
            Application["Application (Casos de Uso)"]
            Domain["Domain (Invariantes Puros)"]
            Infrastructure["Infrastructure (EF Core, Identity, XD)"]
            PgLocks["Persistence.Postgres (Locks)"]
        end

        subgraph Modules["Módulos Isolados"]
            Scheduling["Scheduling"]
            Communications["Communications (Outbox)"]
            Invoicing["Invoicing"]
            AdminCore["Admin.Core"]
        end

        Api --> Application
        Api --> Infrastructure
        AdminApi --> AdminCore
        Application --> Domain
        Application --> Scheduling
        Scheduling --> Domain
        Communications --> Domain
        Invoicing --> Domain
        Invoicing --> PgLocks
        AdminCore --> Application
        AdminCore --> Communications
        Infrastructure --> Application
        Infrastructure --> PgLocks
    end

    subgraph External["Dados e Integrações"]
        Pg[("PostgreSQL 18")]
        Xd[("XD Software (ERP · MariaDB)")]
        Comms["uSendit / Resend"]
        Moloni["Moloni"]
    end

    Caddy --> Api
    Operator --> AdminApi
    Infrastructure --> Pg
    AdminCore --> Pg
    Infrastructure <-->|"MariaDB (direto)"| Xd
    Communications -. "Outbox SMS/Email" .-> Comms
    Invoicing -. "Faturação certificada" .-> Moloni
```

- **Monólito modular com fronteiras em CI:** testes de arquitetura `.NET` validam direção de dependências e proíbem acoplamento HTTP em `Infrastructure/Repositories`; ESLint valida `core/ → shared/ → domain/ → features/` com `--max-warnings 0`.
- **Concorrência & Idempotência:** controlo otimista (`409`/`412`), `Idempotency-Key` ponta a ponta e locks transacionais no PostgreSQL.
- **Privacidade por defeito:** isolamento explícito por `ClinicId` sem RLS implícito e logs sem PII ou credenciais.

### Estrutura

| Pasta | Conteúdo |
| --- | --- |
| `backend/src/Hosts/` | `Api`, `Admin.Api`, `Hosting` |
| `backend/src/Modules/` | `Admin`, `Communications`, `Invoicing`, `Scheduling` |
| `backend/src/Core/` | `Domain`, `Application`, `Infrastructure`, `Persistence.Postgres` |
| `backend/Tests/` | Unitários, arquitetura, HTTP e integração (PostgreSQL 18 / MariaDB 10.11) |
| `frontend/` | Angular 22 + Tailwind CSS (`core/`, `shared/`, `domain/`, `features/`) |
| `deploy/` · `scripts/` | Deploy VPS/local, backups, auditoria de dependências e gate de validação |

---

## Arranque rápido

Pré-requisitos: .NET 10 ([`backend/global.json`](backend/global.json)), Node.js 24 e Docker.

```powershell
# 1. Configurar .env a partir de .env.example e subir PostgreSQL
docker compose up -d

# 2. Arrancar API (https://localhost:7240) e Admin (https://localhost:7241)
dotnet run --project backend/src/Hosts/GabineteFlow.Api
dotnet run --project backend/src/Hosts/GabineteFlow.Admin.Api
```

Para servir o frontend em desenvolvimento, consultar [`frontend/README.md`](frontend/README.md). Para deploy em VPS Ubuntu/Debian, ver [`deploy/vps/README.md`](deploy/vps/README.md).

## Validação e testes

O pipeline completo corre automaticamente no GitHub Actions ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)): auditoria de dependências, formatação, lint, Vitest, integração PostgreSQL 18 / MariaDB 10.11 e testes VPS.

O **SonarQube Cloud** (`tiagop47_GabineteFlow`, UE) reúne a análise estática e a cobertura de testes do backend .NET e do frontend Angular. Quando [ativado](docs/SONAR.md), o [workflow de CI](.github/workflows/sonar.yml) verifica o Quality Gate em `main` e nos PRs do mesmo repositório para `main` ou `dev`. Exclui PRs de forks e do Dependabot para proteger o `SONAR_TOKEN`.

```powershell
# Backend (unitários e arquitetura)
dotnet test backend/Tests/Domain.Tests/Domain.Tests.csproj
dotnet test backend/Tests/Application.Tests/Application.Tests.csproj

# Frontend (dentro de frontend/)
npm run lint && npm test
```

---

## Licença

MIT — ver [`LICENSE`](LICENSE).
