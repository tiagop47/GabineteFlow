# GabineteFlow

[![CI](https://github.com/tiagop47/GabineteFlow/actions/workflows/ci.yml/badge.svg)](https://github.com/tiagop47/GabineteFlow/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](backend/global.json)
[![Angular 22](https://img.shields.io/badge/Angular-22-DD0031?logo=angular&logoColor=white)](frontend/package.json)
[![PostgreSQL 18](https://img.shields.io/badge/PostgreSQL-18-4169E1?logo=postgresql&logoColor=white)](compose.yaml)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](Dockerfile)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Plataforma full-stack de gestão para clínicas e gabinetes de saúde, concebida para operação real em produção com foco em **segurança**, **RGPD**, **concorrência** e **fiabilidade de integrações**.

Cada [instalação](docs/INSTALACAO-EMPRESA-UNICA.md) serve uma empresa com múltiplos gabinetes, com suporte planeado para [VPS partilhada multi-instância](docs/PLATAFORMA-MULTI-INSTANCIA.md) (uma base de dados e pilha isolada por cliente).

**[Documentação por área](docs/README.md)** · **[Arquitetura](docs/ARQUITETURA.md)** · **[ADRs](docs/adr/README.md)** · **[Estado do produto](docs/ESTADO-PRODUTO.md)** · **[Guia de testes](docs/TESTES.md)**

---

## Funcionalidades principais

- **Agenda e Marcação Online:** gestão multi-gabinete com regras de sobreposição, deslocação entre gabinetes, disponibilidade opcional, máquinas/equipamentos e páginas públicas de marcação (`/marcar/:slug`) com aprovação pela receção.
- **Pacientes e Conformidade RGPD:** fichas clínicas com acesso restrito por papel e âmbito, auditoria de leituras clínicas, exportação de dados e anonimização com preservação de integridade de auditoria/reconciliação.
- **POS / Caixa e Faturação Certificada:** registo de vendas, packs de sessões, abertura/fecho de caixa, integração opcional com [XD Software](docs/XD-VALIDACAO.md) e módulo de faturação certificada ([Invoicing / Moloni](docs/FATURACAO-MOLONI.md)).
- **Comunicações Críticas (SMS e Email):** módulo isolado (`GabineteFlow.Communications`) para lembretes 24 h antes e mensagens de aniversário com agendamento persistente, gestão de créditos/saldo por empresa, consentimentos e proteção contra reenvios duplicados.
- **Equipa e Controlo de Acessos:** gestão de gabinetes, funcionários e profissionais com permissões granulares sempre validadas no backend (`EmployeeAccessFilter` por omissão).
- **Administração e Operação:** painel Admin isolado (apenas em loopback, acessível por túnel SSH), backups cifrados com verificação de restauro e deploy automatizado em VPS com Docker e Caddy.

---

## Arquitetura

```mermaid
flowchart LR
    User["Equipa / Pacientes"] --> Caddy["Caddy (HTTPS / Reverse Proxy)"]
    Caddy --> Api["GabineteFlow.Api (.NET 10) + Angular 22 SPA"]
    Operator["Operador (Túnel SSH)"] --> Admin["GabineteFlow.Admin.Api (Loopback)"]

    Api --> Pg[("PostgreSQL 18")]
    Admin --> Pg

    Api -. "SMS / Email" .-> Comms["uSendit / Resend"]
    Api -. "Faturação (opcional)" .-> Moloni["Moloni API"]
    Api -. "ERP (opcional)" .-> Xd["XD Software"]
```

### Decisões técnicas de destaque

- **Isolamento explícito por instalação:** sem RLS nem filtros globais implícitos; todas as consultas filtram explicitamente por gabinete (`ClinicId`) ou empresa, e a aplicação recusa arrancar se detetar dados ambíguos de múltiplas empresas.
- **Idempotência e concorrência:** reservas de créditos SMS, marcações e emissão de documentos fiscais usam transações, locks e controlo de versão — um resultado desconhecido numa chamada externa nunca origina reenvio automático cego.
- **Privacidade por defeito:** logs estruturados apenas com identificadores técnicos e códigos de erro, sem PII, dados clínicos, NIFs ou credenciais.
- **Fronteiras arquiteturais verificadas em CI:** testes de arquitetura `.NET` impõem direção estrita de dependências (e ausência de acoplamento HTTP nos repositórios de `Infrastructure`) e o ESLint aplica fronteiras entre camadas no Angular (`core/` → `shared/` → `domain/` → `features/`) com `--max-warnings 0`.
- **Testes orientados ao comportamento:** suites unitárias, HTTP e de integração contra PostgreSQL real descartável (xUnit no backend e Vitest no frontend).

### Estrutura do repositório

| Pasta | Conteúdo |
| --- | --- |
| `backend/src/Hosts/` | Pontos de entrada e hosting partilhado (`Api`, `Admin.Api`, `Hosting`) |
| `backend/src/Modules/` | Módulos de negócio isolados (`Admin`, `Communications`, `Invoicing`, `Scheduling`) |
| `backend/src/Core/` | Núcleo partilhado (`Domain`, `Application`, `Infrastructure`, `Persistence.Postgres`) |
| `backend/Tests/` | Suites unitárias, arquitetura, HTTP e integração (PostgreSQL / MariaDB) |
| `frontend/` | Aplicação Angular 22 + TypeScript + Tailwind CSS (`core/`, `shared/`, `domain/`, `features/`) |
| `deploy/vps/`, `deploy/local/` | Scripts e Compose de instalação, atualização e recuperação |
| `scripts/` | Automação de validação, auditoria de dependências, demo e túnel SSH |
| `docs/` | Contratos de domínio, arquitetura, segurança e operação |

---

## Desenvolvimento local

Pré-requisitos: SDK definido em [`backend/global.json`](backend/global.json) (.NET 10), Node.js 24 e PostgreSQL 18 (ou Docker Compose).

1. Copiar `.env.example` para `.env` e configurar as variáveis locais (nunca commitar `.env`).
2. Iniciar o PostgreSQL de desenvolvimento (`docker compose up -d`).
3. Arrancar a API e o Admin em terminais separados:

```powershell
dotnet run --project backend/src/Hosts/GabineteFlow.Admin.Api
dotnet run --project backend/src/Hosts/GabineteFlow.Api
```

- **API / App:** `https://localhost:7240`
- **Admin:** `https://localhost:7241`
- **Frontend em desenvolvimento:** ver [`frontend/README.md`](frontend/README.md). Para servir o Angular na mesma origem da API, correr `npm ci` e `npm run publish:api` em `frontend/` antes do publish .NET.
- **Stack local equivalente à VPS:** ver [`deploy/local/README.md`](deploy/local/README.md).

### Dados de demonstração

`scripts/Popular-Demo.ps1` preenche uma instalação **de demonstração** com catálogo, máquinas, packs de sessões, clientes e marcações fictícios através da API (idempotente; nunca correr em instalações com dados reais):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Popular-Demo.ps1 `
    -BaseUrl https://gabinete.exemplo.pt -Utilizador lider@exemplo.pt
# -Ensaio: mostra o que faria · -SemClientes: só catálogo · -Gabinete "Nome"
```

---

## Deploy em VPS

Numa VPS Ubuntu/Debian com domínio apontado e portas 80/443 livres:

```bash
sudo bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

A configuração inicial da empresa e do líder é feita no Admin por túnel SSH. Ver o [manual completo da VPS](deploy/vps/README.md) para instalação, atualização e recuperação.

---

## Verificação e testes

```powershell
# Backend
dotnet build GabineteFlow.slnx --artifacts-path .local/build
dotnet test backend/Tests/Application.Tests --artifacts-path .local/application-tests

# Frontend (dentro de frontend/)
npm test
npm run lint
npm run build
# Gate local (rápido para iteração diária ou integral com PostgreSQL/MariaDB em RAM e testes VPS)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1 -Rapido
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Validar.ps1
```

Para detalhes sobre todas as suites, regressão visual e E2E, consultar [`docs/TESTES.md`](docs/TESTES.md).

---

## Licença

Distribuído sob a licença **MIT**. Ver [`LICENSE`](LICENSE) para mais detalhes.
