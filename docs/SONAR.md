# SonarQube Cloud

Análise de qualidade de código (backend .NET + frontend Angular) é **opcional**
e controlada por variáveis do repositório no GitHub Actions
(`.github/workflows/sonar.yml` → `scripts/sonar-scan.sh`). O destino é sempre o
**SonarQube Cloud** (`https://sonarcloud.io`, região EU) — não há modo servidor
self-hosted nem execução local do scan.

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

- Push em `main` e `workflow_dispatch` em `main`.
- PRs do **mesmo repositório** contra `main`/`dev`. PRs de forks e do Dependabot
  são excluídos — o `SONAR_TOKEN` nunca é exposto a código não confiável.

**Nota**: o plano free da organização só expõe dados do branch `main` — pushes
diretos para `dev` não são analisados. As alterações de `dev` ficam cobertas
pela análise de PRs (contra `dev` ou `main`) e pelo próximo merge para `main`.

Em CI o scanner recebe `SONAR_ORGANIZATION` e `SONAR_PROJECT_KEY` via ambiente;
não são passadas flags de branch nem parâmetros de PR — a deteção do GitHub é
automática.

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

## Segredos

- O CI **não carrega nem envia** nenhum ficheiro `.env` — o token chega apenas
  via `secrets.SONAR_TOKEN`.
- Nunca imprimir, copiar ou commitar o token; não logar PII nem credenciais.
- O scanner exclui `**/.env*` das inclusions — ficheiros `.env` nunca são
  analisados nem enviados.

## Execução

O script só corre dentro do GitHub Actions:

```bash
# Disparo manual (só main):
gh workflow run sonar.yml --ref main
```

`SONAR_QUICK=true` (variável de ambiente do job) corre só as suites unitárias do
backend; sem ela corre a solução inteira, incluindo testes de integração que
precisam do PostgreSQL efémero que o workflow sobe.
