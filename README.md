# GabineteFlow

Plataforma operacional para clínicas: agenda, pacientes, equipa, POS/caixa, marcação online e comunicações. As [instalações atuais](docs/INSTALACAO-EMPRESA-UNICA.md) têm uma empresa e vários gabinetes; vários clientes podem partilhar uma VPS ([multi-instância](docs/PLATAFORMA-MULTI-INSTANCIA.md)). ASP.NET Core 10, EF Core, PostgreSQL 18 e Angular 21. XD é opcional e continua responsável pela faturação; só se escrevem contactos de clientes ligados quando essa opção é explicitamente ativada.

**[Documentação por área](docs/README.md)** · **[Estado e aceitação de produção](docs/ESTADO-PRODUTO.md)** · **[Regras do repositório](AGENTS.md)**

## Instalar na VPS

Numa VPS Ubuntu/Debian, com domínio já apontado e portas 80/443 livres, disponibilizar o código e executar:

```bash
sudo bash deploy/vps/instalar.sh gabinete.exemplo.pt admin@exemplo.pt
```

O instalador prepara a infraestrutura. A empresa e o líder são configurados uma vez no painel Admin; o líder cria gabinetes e funcionários na aplicação. Não há conta/password operacional fixa nem criação de utilizadores pela API ao arrancar. O Admin permanece em loopback, aberto por túnel SSH.

Instalação, credenciais, HTTPS, atualização, backups e restauro: [manual da VPS](deploy/vps/README.md). Usar um ambiente real exige a aceitação descrita no estado do produto; testes locais não provam publicação nem entrega de SMS.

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

## Windows e stack local

- [Stack local de produção](deploy/local/README.md): configuração equivalente à VPS, com base isolada; o script inicia contentores, pelo que não o executar sem intenção de os arrancar.
- Os auxiliares `Instalar.cmd`/`scripts/Windows.ps1` e `scripts/Publicar-Windows.ps1` destinam-se ao percurso local. Não substituem o provisionamento da empresa/líder nem a aceitação da instalação.
- `Publicar-Windows.ps1 -Runtime win-x64` gera o pacote para essa arquitetura; o runtime .NET acompanha a aplicação. Não incluir dados, `.env`, credenciais ou chaves no ZIP; conservar os originais e os volumes nas atualizações.

## Verificar alterações

```powershell
dotnet build GabineteFlow.slnx --artifacts-path .local/build
dotnet test backend/Tests/Application.Tests --artifacts-path .local/application-tests
```

Requisitos de todas as suites e validação integral: [TESTES.md](docs/TESTES.md). `scripts/Validar.ps1` cria contentores PostgreSQL/MariaDB próprios e corre os checks completos; uma execução parcial tem de ser identificada como tal quando a criação de contentores não estiver autorizada.

Não há GitHub Actions nem publicação automática por push. O hook pre-push usa validação local e exige árvore limpa; ativar neste clone `git config core.hooksPath .githooks`. Commit/push só com pedido explícito. Coleção e contratos de testes: [Postman](postman/README.md).
