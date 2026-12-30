# GabineteFlow

- Start with `git status -sb` and `rg`/`fd`. Read relevant sections only. Filter tests and bound logs. Prefer root-relative commands. Parallel writers need separate worktrees and `--artifacts-path .local/<task>` (3–5 parallel read-only/CODE-ONLY workers OK; max 2 concurrent heavy builds/tests).
- Never print, copy or commit `.env` or credentials. Never log PII or credentials. Never touch production databases or drop databases outside `gabineteflow_test_`.
- Backend (.NET 10, EF Core, PostgreSQL 18): preserve module boundaries, explicit `ClinicId` isolation, optimistic concurrency (409/412) and `Idempotency-Key`. No implicit RLS or HTTP in infrastructure/repositories.
- [Frontend](frontend/README.md) (Angular 22, Node 24): `frontend/src/app` contains layout/ and layers core → shared → domain → features. Standalone, OnPush, signals. Use `core/format.ts` (euros, countLabel), `core/clinic-time.ts` (session.timeZone()) and `shared/ui/primitives.ts`. No patient data or credentials in localStorage. Never extend `src/responsive.css` or mock `Dialog.prototype.ngAfterViewInit`. ESLint zero warnings.

- Before push: from `backend/` run `dotnet tool restore` then `dotnet csharpier check .` (`dotnet csharpier format .` to fix); frontend: `npm run format:check`, `npm run lint`, `npm run lint:ui`, `npm run lint:contrast`.
- SonarQube Cloud scan (opt-in, see [docs/SONAR.md](docs/SONAR.md)): fixed EU host `https://sonarcloud.io`, org `tiagop47`, project `tiagop47_GabineteFlow`. Set only var `SONAR_ENABLED=true` (default off) and secret `SONAR_TOKEN`. Triggers: pushes/dispatch on dev/main and same-repo PRs against main/dev (forks/Dependabot excluded). Disable Cloud automatic analysis before enabling. Run locally with `SONAR_WAIT=true bash scripts/sonar-scan.sh`.

## Find only what you need

- Backend map: [responsibilities](docs/ARQUITETURA.md#responsabilidades). API: [contracts](docs/API-TIPOS-E-CONSULTAS.md).
- UI: [guidelines](docs/UI-GUIDELINES.md). Tests: [commands](docs/TESTES.md#execução) / [frontend](docs/TESTES.md#frontend-unitários-regressão-visual-e-e2e).
- Product and operations: search [index](docs/README.md) by feature. Avoid loading entire reports.
