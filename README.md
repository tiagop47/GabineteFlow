# GabineteFlow

Plataforma para clínicas com agenda, pacientes, equipa, POS/caixa, marcação online e comunicações. Cada [instalação](docs/INSTALACAO-EMPRESA-UNICA.md) tem uma empresa e vários gabinetes. A [VPS partilhada](docs/PLATAFORMA-MULTI-INSTANCIA.md) aguarda aceitação numa VPS de teste. ASP.NET Core 10, EF Core, PostgreSQL 18 e Angular 22. O [XD](docs/XD-VALIDACAO.md) é opcional; a emissão pelo módulo [Invoicing/Moloni](docs/FATURACAO-MOLONI.md) está em implementação.

**[Documentação por área](docs/README.md)** · **[Estado e aceitação de produção](docs/ESTADO-PRODUTO.md)** · **[Regras do repositório](AGENTS.md)**

## Instalar na VPS

Numa VPS Ubuntu/Debian, com domínio já apontado e portas 80/443 livres, disponibilizar o código e executar:

```bash
sudo bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

Configurar a empresa e o líder no Admin por túnel SSH. O líder gere gabinetes e funcionários. Ver o [provisionamento](docs/INSTALACAO-EMPRESA-UNICA.md#provisionamento-e-acesso).

Consultar o [manual da VPS](deploy/vps/README.md) para instalar, atualizar e recuperar a instalação. O [estado do produto](docs/ESTADO-PRODUTO.md) reúne a aceitação em falta.

## Desenvolvimento

| Pasta                          | Conteúdo                                                                  |
| ------------------------------ | ------------------------------------------------------------------------- |
| `backend/src/`                 | Domínio, aplicação, Scheduling, persistência, API, Admin e Communications |
| `backend/Tests/`               | Suites unitárias, HTTP e integrações                                      |
| `frontend/`                    | Interface Angular                                                         |
| `deploy/vps/`, `deploy/local/` | Procedimentos de instalação e operação                                    |
| `docs/`                        | Contratos e guias atuais                                                  |

Usar o SDK de `backend/global.json` e Node.js 24. A configuração de desenvolvimento lê o `.env` da raiz; não publicar credenciais. Preparar o PostgreSQL de desenvolvimento conforme o Compose, quando autorizado. A configuração inicial de contas é explícita no [Admin](docs/AUTENTICACAO-ADMIN.md).

Em terminais separados:

```powershell
dotnet run --project backend/src/GabineteFlow.Admin.Api
dotnet run --project backend/src/GabineteFlow.Api
```

API: `https://localhost:7240`; Admin: `https://localhost:7241`. Interface em desenvolvimento: [frontend/README.md](frontend/README.md). Para interface na mesma origem da API, executar `npm ci` e `npm run publish:api` em `frontend/` antes do publish .NET.

## Stack local

- [Stack local de produção](deploy/local/README.md): configuração equivalente à VPS, com base isolada; o script inicia contentores, pelo que não o executar sem intenção de os arrancar.

## Dados de demonstração

`scripts/Popular-Demo.ps1` enche uma instalação **de demonstração** com catálogo, máquinas, um pack de sessões, clientes e marcações fictícios, usando apenas a API. É idempotente (salta pelo nome/email o que já existe; nunca altera dados) e pede a palavra-passe de forma segura. **Nunca correr em instalações com dados reais.**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Popular-Demo.ps1 `
    -BaseUrl https://gabinete.exemplo.pt -Utilizador lider@exemplo.pt
# -Ensaio: só mostra o que faria · -SemClientes: só catálogo · -Gabinete "Nome": escolher o gabinete
```

## Verificar alterações

```powershell
dotnet build GabineteFlow.slnx --artifacts-path .local/build
dotnet test backend/Tests/Application.Tests --artifacts-path .local/application-tests
```

[Suites e gate local](docs/TESTES.md) · [Contentores e hook pre-push](AGENTS.md#comandos).
