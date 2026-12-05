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

## Aplicação instalável (PWA)

`public/manifest.webmanifest`, os ícones em `public/icons/` e `public/sw.js` permitem instalar a aplicação no telemóvel e no PC. O service worker é registado em `core/pwa.ts`, só no build de produção. **Nunca guarda dados clínicos.** Só ficam em cache os ficheiros com hash do build e a página `offline.html`. `/api`, `/webhooks` e `/health` passam sempre pela rede. A navegação também vem sempre da rede, por isso um `atualizar.sh` chega aos utilizadores no carregamento seguinte. Sem rede, aparece a página «Sem ligação». No fundo da navegação lateral, `layout/install-app.ts` mostra «Instalar aplicação» enquanto a aplicação está num separador do browser. Nas páginas públicas (`/g/*` e `/marcar/*`) não há registo do service worker nem oferecimento de instalação: `core/public-route.ts` partilha a deteção com `core/auth.ts`, `core/pwa.ts` e `layout/install-app.ts`. Em Edge, Chrome e Android, o clique abre a janela de instalação do browser. No iPhone e no iPad, mostra como usar «Partilhar → Adicionar ao ecrã principal». «Agora não» esconde a entrada neste browser (`localStorage`). Ao mudar a estratégia de cache, mude o nome `CACHE` em `sw.js`: assim a versão anterior é apagada.

`start_url` é `/hoje` para a aplicação instalada abrir a área de trabalho e registar o service worker; o `theme_color` acompanha o cabeçalho claro. Os ícones (`public/icons/`), o `apple-touch-icon` e os 44 ecrãs de arranque iOS (`public/splash/`) são gerados a partir de `public/favicon.svg` e das cores de `src/tokens.css`:

```powershell
npm run pwa:assets
```

O comando usa o Edge do Playwright como rasterizador, sem dependências novas. Também gera `public/pwa-head.js` a partir de `scripts/pwa-head.template.js`: esse script corre antes do Angular e acrescenta o viewport `cover`, o `theme-color` claro, os metadados iOS e os ecrãs de arranque. Só o faz quando o `manifest` está presente; a API remove o manifesto das páginas públicas, por isso `/lojas`, `/g/*` e `/marcar/*` mantêm o viewport e as cores originais. Depois de substituir o SVG, basta voltar a correr; o `index.html` não precisa de edição. As capturas em `public/screenshots/` são estáticas (dados sintéticos) e não são geradas por este comando.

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
