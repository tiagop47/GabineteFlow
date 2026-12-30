#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
  echo "Usage: scripts/sonar-scan.sh"
  echo "Runs in GitHub Actions only. Requires SONAR_TOKEN (secret), SONAR_ORGANIZATION"
  echo "and SONAR_PROJECT_KEY (defaults: tiagop47 / tiagop47_GabineteFlow)."
  echo "Set SONAR_QUICK=true to collect coverage from unit test projects only (Domain, Application, Infrastructure)."
  echo "Set SONAR_WAIT=true to wait for the quality gate."
  exit 0
fi
if (($#)); then
  echo "Unexpected arguments: $*" >&2
  exit 2
fi

if ! command -v dotnet >/dev/null 2>&1; then
  echo "dotnet is required." >&2
  exit 2
fi

SONAR_TOKEN="${SONAR_TOKEN:-}"
SONAR_ORGANIZATION="${SONAR_ORGANIZATION:-tiagop47}"
SONAR_PROJECT_KEY="${SONAR_PROJECT_KEY:-tiagop47_GabineteFlow}"
SONAR_QUICK="${SONAR_QUICK:-}"
SONAR_WAIT="${SONAR_WAIT:-}"

export SONAR_HOST_URL="https://sonarcloud.io"

if [[ -z "${SONAR_TOKEN//[[:space:]]/}" ]]; then
  echo "SONAR_TOKEN is not set." >&2
  exit 2
fi
export SONAR_TOKEN

ARTIFACTS_DIR=".local/sonar"
COVERAGE_XML="$ARTIFACTS_DIR/coverage/coverage.xml"
mkdir -p "$ARTIFACTS_DIR/coverage"

dotnet tool restore

BEGIN_ARGS=(
  /n:GabineteFlow
  "/d:sonar.projectBaseDir=${ROOT_DIR}"
  "/d:sonar.host.url=${SONAR_HOST_URL}"
  "/d:sonar.token=${SONAR_TOKEN}"
  /d:sonar.scanner.scanAll=true
  "/d:sonar.inclusions=**/*.cs,**/*.ts,**/*.html,**/*.css,**/*.cshtml" \
  "/d:sonar.test.inclusions=backend/Tests/**/*.cs,frontend/src/**/*.spec.ts" \
  "/d:sonar.exclusions=**/bin/**,**/obj/**,**/Migrations/**,**/*.Designer.cs,**/*.g.cs,**/*.generated.cs,**/node_modules/**,**/dist/**,**/vendor/**,**/generated/**,**/.sonarqube/**,**/.env*,.local/**,frontend/coverage/**,scripts/**,frontend/scripts/**,frontend/e2e/**,deploy/**,**/*.md,**/*.csproj,**/*.slnx,**/*.props,**/*.targets,**/playwright*.config.ts" \
  "/d:sonar.coverage.exclusions=backend/Tests/**,backend/src/**/Migrations/**,**/*.Designer.cs,**/*.g.cs,**/bin/**,**/obj/**,**/.env*,frontend/src/**/*.spec.ts,frontend/e2e/**" \
  /d:sonar.cs.vscoveragexml.reportsPaths=.local/sonar/coverage/coverage.xml \
  "/d:sonar.javascript.lcov.reportPaths=frontend/coverage/**/lcov.info"
  "/k:${SONAR_PROJECT_KEY}"
  "/o:${SONAR_ORGANIZATION}"
)

if [[ "${SONAR_WAIT:-}" == "true" ]]; then
  BEGIN_ARGS+=(/d:sonar.qualitygate.wait=true)
fi

dotnet tool run dotnet-sonarscanner -- begin "${BEGIN_ARGS[@]}"

dotnet build GabineteFlow.slnx -m:2 --artifacts-path .local/sonar

if [[ "${SONAR_QUICK:-}" == "true" ]]; then
  dotnet tool run dotnet-coverage collect \
    -f xml \
    -o "$COVERAGE_XML" \
    -- bash -c 'set -e; for p in Domain.Tests Application.Tests Infrastructure.Tests; do dotnet test "backend/Tests/$p/$p.csproj" -m:1 --no-build --artifacts-path .local/sonar; done'
else
  dotnet tool run dotnet-coverage collect \
    -f xml \
    -o "$COVERAGE_XML" \
    -- dotnet test GabineteFlow.slnx -m:1 --no-build --artifacts-path .local/sonar
fi

if [[ ! -s "$COVERAGE_XML" ]]; then
  echo "Coverage report was not produced at $COVERAGE_XML." >&2
  exit 1
fi

dotnet tool run dotnet-sonarscanner -- end "/d:sonar.token=${SONAR_TOKEN}"
