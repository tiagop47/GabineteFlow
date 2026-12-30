# SonarQube Cloud

Análise de qualidade de código (backend .NET + frontend Angular) é **opcional**
e controlada por variáveis do repositório no GitHub Actions
(`.github/workflows/sonar.yml` → `scripts/sonar-scan.sh`). O destino é sempre o
**SonarQube Cloud** (`https://sonarcloud.io`, região EU) — não há modo servidor
self-hosted.

Projeto fixo: organização `tiagop47`, projeto `tiagop47_GabineteFlow`, host
`https://sonarcloud.io`. A chave do projeto e a organização **não são segredos** —
só o token é. São estes os defaults do script; não é preciso definir outras vars.

## Variáveis e segredos (GitHub Actions)

| Nome | Tipo | Obrigatório | Descrição |
|---|---|---|---|
| `SONAR_ENABLED` | var | sim | `true` ativa o workflow (default off) |
| `SONAR_TOKEN` | secret | sim | Token de análise (user token) |

Não são necessárias outras vars: host, organização e project key estão fixos
como defaults do `scripts/sonar-scan.sh`.

## Triggers

- Push em `main` e `dev`.
- `workflow_dispatch` em `dev`/`main`.
- PRs do **mesmo repositório** contra `main`/`dev`. PRs de forks e do Dependabot
  são excluídos — o `SONAR_TOKEN` nunca é exposto a código não confiável.

Em CI o scanner recebe `SONAR_ORGANIZATION` e `SONAR_PROJECT_KEY` via ambiente;
não são passadas flags de branch nem parâmetros de PR — a deteção do GitHub é
automática. Localmente, o script deteta o branch atual a partir do git.

## Configuração

1. **Antes de ativar**, desativar a **análise automática** do SonarQube Cloud
   (Project Settings → Analysis Method → CI) para não duplicar análises com o
   GitHub Actions.
2. Obter o token em User Settings → Security → Generate Token e guardar em
   `secrets.SONAR_TOKEN`.
3. Definir a var `SONAR_ENABLED=true` em Settings → Secrets and variables →
   Actions.

Projetos públicos no SonarQube Cloud têm análise gratuita; **não é preciso
comprar nada nem criar conexão/pagamento**.

## Primeira análise (baseline)

- Antes do primeiro scan, **não ativar Quality Gate como check obrigatório** no
  branch protection — a baseline ainda não existe e bloquearia todos os PRs.
- Correr o workflow em `dev` (ou dispatch), aguardar o `SONAR_WAIT`, rever o
  Quality Gate no SonarQube Cloud e só depois configurar o gate como required
  check.

## Segredos e `.env`

- O CI **não carrega nem envia** nenhum ficheiro `.env` — o token chega apenas
  via `secrets.SONAR_TOKEN`.
- Nunca imprimir, copiar ou commitar o token; não logar PII nem credenciais.
- Em execução local, o `.env` na raiz é gitignored (`.env*` no `.gitignore`) e
  o script lê **apenas `SONAR_TOKEN`** dele com `--env-file` — nenhum outro
  valor é consumido.

## Execução local (cloud)

Requisitos: **Node 24** (mesma versão do CI) e `SONAR_TOKEN` disponível. Evitar
correr o scan localmente dentro do CI — a deteção de branch/PR é automática lá.

```bash
# 1. Cobertura do frontend (lcov) — a partir de frontend/
cd frontend
npm ci
npm run test:coverage
cd ..

# 2. Scan a partir da raiz. O script deteta o branch atual via git e usa os
#    defaults fixos (sonarcloud.io EU, tiagop47 / tiagop47_GabineteFlow).
#    SONAR_QUICK=true corre só as suites unitárias do backend; sem SONAR_QUICK
#    corre a solução inteira, incluindo testes de integração que precisam de
#    GABINETEFLOW_TEST_POSTGRES apontando para uma base de testes descartável
#    (prefixo gabineteflow_test_, nunca produção).
SONAR_QUICK=true SONAR_WAIT=true bash scripts/sonar-scan.sh --env-file
```

O script também aceita `SONAR_TOKEN` exportado no shell de forma segura
(`export SONAR_TOKEN=...`, nunca inline em comandos partilhados). Não colar
segredos em ficheiros versionados.
