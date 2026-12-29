# GabineteFlow — Agent Instructions

Canonical guide for all coding agents (`agy`, `codex`, `devin`, `opencode`). Keep context lean.

## Stack
- **Backend:** .NET 10 (`backend/global.json`: SDK `>= 10.0.301`), EF Core, PostgreSQL 18 (`compose.yaml`, `127.0.0.1:55432`).
- **Frontend:** Angular 22 (Node 24), Tailwind CSS, Vitest, Playwright (`msedge`).
- **Secrets:** Local dev credentials live in gitignored `.env` (`POSTGRES_PASSWORD`, `ADMIN_DEV_PASSWORD`). Never print, copy, or commit `.env`.

## Token-Saving Workflow
1. Search with `rg` / `fd` first; read targeted line ranges. Never dump whole large files or unbounded test logs.
2. Prefer no-`cd` invocations: `dotnet test backend/...`, `npm --prefix frontend ...`, `git -C ...`.
3. Filter tests while iterating (`--filter <Test>`, `--include "<spec>"`) and keep output short (`-v q`, `--verbosity minimal`, `git diff --stat`).
4. **Parallel writes:** isolate each writer in its own `git worktree` (or `jj` workspace) and pass `--artifacts-path .local/<task>` to `dotnet test` to avoid `bin/`/`obj/` locks.

## Repo Map
- `backend/src/Core/` — `GabineteFlow.Domain`, `GabineteFlow.Application`, `GabineteFlow.Infrastructure`, `GabineteFlow.Persistence.Postgres`
- `backend/src/Hosts/` — `GabineteFlow.Api`, `GabineteFlow.Admin.Api`, `GabineteFlow.Hosting`
- `backend/src/Modules/` — `Admin`, `Communications`, `Invoicing`, `Scheduling`
- `backend/Tests/` — **Unit (no DB):** `Domain.Tests`, `Application.Tests`, `Infrastructure.Tests` · **Integration (Postgres 18):** `Admin.Tests`, `Infrastructure.Integration.Tests`, `Api.Integration.Tests`
- `frontend/src/app/` — `core/`, `shared/`, `domain/`, `layout/`, `features/{account,agenda,availability,cash-register,communications,equipment,establishments,login,modules,online-booking,patients,personal,reports,sales,screen-lock,settings,signing,smart-scheduling,team,today}`

## Exact Commands
- **Backend format (pinned `csharpier 1.3.0`):**
  `cd backend && dotnet csharpier check .` (or `dotnet csharpier format .`)
- **Backend build & unit tests:**
  `dotnet build GabineteFlow.slnx -v q`
  `dotnet test backend/Tests/Domain.Tests/Domain.Tests.csproj --no-build --verbosity minimal`
  *(same for `Application.Tests`, `Infrastructure.Tests`; add `--filter "FullyQualifiedName~<Name>"` while iterating)*
- **Backend integration tests** *(requires `docker compose up -d`)*:
  `dotnet test backend/Tests/Api.Integration.Tests/Api.Integration.Tests.csproj --verbosity minimal`
  *(same for `Admin.Tests`, `Infrastructure.Integration.Tests`)*
- **Frontend targeted test:**
  `npm --prefix frontend exec -- ng test --watch=false --include "src/app/features/<area>/**/*.spec.ts"`
- **Frontend CI gate:**
  `npm --prefix frontend run format:check && npm --prefix frontend run lint && npm --prefix frontend run lint:ui && npm --prefix frontend run lint:contrast`
- **Frontend full tests / visual regression (`msedge`, mock API, no DB):**
  `npm --prefix frontend test` · `npm --prefix frontend run e2e:visual`

## Non-Negotiable Invariants
- **Backend:** modular monolith dependency boundaries (enforced by unit tests); explicit `ClinicId` isolation (no implicit RLS); no HTTP coupling in `Infrastructure`/Repositories; optimistic concurrency (`409`/`412`) + `Idempotency-Key`; never log PII or credentials.
- **Frontend:** ESLint layer boundary `core/ → shared/ → domain/ → features/` (`--max-warnings 0`); standalone + `OnPush` + signals; no credentials or patient data in `localStorage`; use `core/format.ts` (`euros`, `countLabel`), `core/clinic-time.ts` (`session.timeZone()`), `shared/ui/primitives.ts`; do not add rules to legacy `src/responsive.css`; do not mock `Dialog.prototype.ngAfterViewInit` in tests.
- **Database safety:** never touch production databases or drop any database outside the `gabineteflow_test_` prefix.

## On-Demand Docs (read only when needed)
- `docs/ARQUITETURA.md` — architecture & module boundaries
- `docs/TESTES.md` — test suites, Postgres/MariaDB env vars, E2E
- `docs/UI-GUIDELINES.md` — design tokens, components, accessibility
- `docs/API-TIPOS-E-CONSULTAS.md` — API contracts & query conventions
- `docs/ESTADO-PRODUTO.md` — product acceptance state & known limits
