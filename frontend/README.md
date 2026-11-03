# Interface GabineteFlow

Angular 21, componentes standalone, OnPush, signals, formulários reativos e rotas por funcionalidade. A interface usa a API real com cookies/CSRF; não guarda credenciais ou dados de pacientes no localStorage.

## Executar

Requer Node.js 24 e API configurada em `https://localhost:7240`, com empresa/líder provisionados pelo Admin conforme o [README da raiz](../README.md).

```powershell
cd frontend
npm ci
npm start
```

Abrir `https://localhost:4200`. O proxy de desenvolvimento encaminha `/api` para a API; a exceção do certificado local aplica-se apenas a esse proxy. Não existe bootstrap operacional nem password padrão da API.

Para interface na mesma origem da API: `npm run publish:api` em `frontend/`, seguido de publish .NET. Rotas da interface têm fallback para `index.html`; caminhos API desconhecidos continuam a devolver 404.

## Organização e contratos

- `core`: contratos HTTP, sessão, erros e conversão temporal.
- `features`: páginas/casos de uso; `shared`: componentes reutilizados.
- Signals para estado local e RxJS para cancelar pesquisas e ignorar respostas antigas. Não repetir mutações automaticamente; conservar a chave idempotente da intenção e versões/ETags.
- Guards/capacidades organizam a UI; a autorização é repetida no backend. Trocar gabinete limpa contexto/vistas; conta, pessoa e perfil clínico são entidades diferentes.
- Datas no fuso do gabinete; Temporal rejeita horas ambíguas/inexistentes. Tipos e números mantêm o contrato da API.

Guias: [UI/componentes](../docs/UI-GUIDELINES.md), [modelo de funcionários](../docs/MODELO-FUNCIONARIOS.md), [contratos API](../docs/API-TIPOS-E-CONSULTAS.md) e [documentação por área](../docs/README.md).

## Validação

```powershell
npm run format:check
npm run lint
npm run lint:ui
npm run build
npm test
```

O build também gera o CSS local do Admin. Não há CI GitHub Actions; a validação é local. E2E usa Playwright/Edge e uma API/base de testes preparadas; nunca apontar a produção. Antes de usar os auxiliares antigos de preparação E2E, confirmar que suportam o provisionamento Admin atual e não dependem de `--bootstrap`.

`GF_E2E_URL`, `GF_E2E_USER` e `GF_E2E_PASSWORD` permitem apontar os E2E a um ambiente de testes existente. Introduzir a password só no processo e removê-la ao terminar. Traces/screenshots podem conter dados: não publicar artefactos de pacientes reais. Requisitos em [TESTES.md](../docs/TESTES.md); limitações de browser/telemóvel em [ESTADO-PRODUTO.md](../docs/ESTADO-PRODUTO.md).
