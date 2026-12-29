# Interface GabineteFlow

Angular 22, componentes standalone, OnPush, signals, formulários reativos e rotas por funcionalidade. A interface usa a API real com cookies/CSRF; não guarda credenciais ou dados de pacientes no localStorage.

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

## Onde mudar o quê

Cada ecrã é uma pasta em `src/app/features/`; o componente principal tem o nome da pasta (`.ts` com a lógica, `.html` com o que se vê, `.spec.ts` com os testes). Secções grandes de um ecrã vivem em componentes ao lado, com o nome do ecrã como prefixo (por exemplo `online-booking-quality-card`).

Rota (`app.routes.ts`) → pasta: `/hoje` today · `/agenda` agenda · `/pacientes` patients · `/caixa` cash-register · `/vendas` e `/artigos` sales · `/relatorios` reports · `/comunicacoes` communications · `/marcacao-online` e páginas públicas online-booking · `/configuracao` settings · `/funcionarios`, `/gabinetes` e `/equipa` team · `/horarios` availability · `/meu-gabinete` personal.

| Quero mudar…                            | Onde                                                                                                                                               |
| --------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| O menu lateral                          | `layout/shell.ts` (entradas) e `layout/shell.css`.                                                                                                 |
| Dinheiro ou plurais («1 sessão»)        | `core/format.ts`: `euros` e `countLabel`. Não escrever `n === 1 ? …` nos ecrãs.                                                                    |
| Datas, horas e fusos                    | `core/clinic-time.ts`: sempre no fuso do gabinete (`session.timeZone()`); `dateTimeLabel` dá «25/12/2026, 14:30».                                  |
| Botões, cartões, campos, avisos, badges | `shared/ui/primitives.ts` (`gfButton`, `gfCard`, `gfField`, `gf-alert`, `gf-badge`) e regras em [UI-GUIDELINES](../docs/UI-GUIDELINES.md).         |
| Falha ao carregar com nova tentativa    | `shared/load-error.ts` (`<gf-load-error>`): aviso de erro, referência para o suporte e botão «Tentar novamente».                                   |
| Cores, espaçamentos e tipografia        | `src/tokens.css`; nos ecrãs, classes Tailwind. `src/responsive.css` é CSS antigo com `!important` que vence as classes: não acrescentar regras lá. |
| Mensagens de erro da API                | `core/errors.ts` (`errorMessage`).                                                                                                                 |
| Quem vê o quê                           | Capacidades em `core/auth.ts` (`Session`) e guards nas rotas; a regra verdadeira está no backend.                                                  |

Ao alterar um ecrã: correr os testes da pasta (`npx ng test --watch=false --include "src/app/features/<pasta>/**/*.spec.ts"`) e, se mudou o aspeto, a suite visual (`npx playwright test -c playwright.visual.config.ts`; ver [TESTES](../docs/TESTES.md)).

## Aplicação instalável (PWA)

`public/manifest.webmanifest`, os ícones em `public/icons/` e `public/sw.js` permitem instalar a aplicação no telemóvel e no PC. O service worker é registado em `core/pwa.ts`, só no build de produção. **Nunca guarda dados clínicos.** Só ficam em cache os ficheiros com hash do build e a página `offline.html`. `/api`, `/webhooks` e `/health` passam sempre pela rede. A navegação também vem sempre da rede, por isso um `atualizar.sh` chega aos utilizadores no carregamento seguinte. Sem rede, aparece a página «Sem ligação». No fundo da navegação lateral, `layout/install-app.ts` mostra «Instalar aplicação» enquanto a aplicação está num separador do browser. Nas páginas públicas (`/g/*` e `/marcar/*`) não há registo do service worker nem oferecimento de instalação: `core/public-route.ts` partilha a deteção com `core/auth.ts`, `core/pwa.ts` e `layout/install-app.ts`. Em Edge, Chrome e Android, o clique abre a janela de instalação do browser. No iPhone e no iPad, mostra como usar «Partilhar → Adicionar ao ecrã principal». «Agora não» esconde a entrada neste browser (`localStorage`). Ao mudar a estratégia de cache, mude o nome `CACHE` em `sw.js`: assim a versão anterior é apagada.

`start_url` é `/hoje` para a aplicação instalada abrir a área de trabalho e registar o service worker; o `theme_color` acompanha o cabeçalho claro. Os ícones (`public/icons/`), o `apple-touch-icon` e os 72 ecrãs de arranque iOS (`public/splash/`) são gerados a partir de `public/app-icon-source.svg` (opção C) e das cores de `src/tokens.css`:

```powershell
npm run pwa:assets
```

O comando usa o Edge do Playwright como rasterizador, sem dependências novas. Gera também o favicon arredondado e os links estáticos de arranque em `src/index.html` (iPhones, incluindo Air, e iPads, em ambas as orientações e esquemas de cor). Os metadados iOS e o viewport existem antes de JavaScript. A aplicação tem tema claro; ambos os `theme-color` acompanham o cabeçalho claro. O backend remove estes metadados, repõe o viewport normal e a cor pública em `/lojas`, `/g/*`, `/marcar/*` e `/assinar/*`. O servidor Angular de desenvolvimento não aplica esta transformação do backend. As capturas em `public/screenshots/` usam dados sintéticos e não são geradas por este comando.

`/hoje` passa pelo guard `agendaReader`: uma conta sem acesso à agenda segue para `/meu-gabinete`, disponível a qualquer funcionário autenticado; nunca abre um 403. As transições só animam o conteúdo na aplicação instalada e respeitam movimento reduzido; cabeçalho e gaveta conservam o empilhamento normal.

Guias: [UI/componentes](../docs/UI-GUIDELINES.md), [modelo de funcionários](../docs/MODELO-FUNCIONARIOS.md), [contratos API](../docs/API-TIPOS-E-CONSULTAS.md) e [documentação por área](../docs/README.md).

## Validação

```powershell
npm run format:check
npm run lint
npm run lint:ui
npm run lint:contrast
npm run build
npm test
```

O build também gera o CSS local do Admin. A validação completa corre também automaticamente no GitHub Actions (`.github/workflows/ci.yml`) em cada push ou PR para `main` ou `dev`. E2E usa Playwright/Edge e uma API/base de testes preparadas; nunca apontar a produção. Antes de usar os auxiliares antigos de preparação E2E, confirmar que suportam o provisionamento Admin atual e não dependem de `--bootstrap`.

`GF_E2E_URL`, `GF_E2E_USER` e `GF_E2E_PASSWORD` permitem apontar os E2E a um ambiente de testes existente. Introduzir a password só no processo e removê-la ao terminar. Traces/screenshots podem conter dados: não publicar artefactos de pacientes reais. Requisitos em [TESTES.md](../docs/TESTES.md); limitações de browser/telemóvel em [ESTADO-PRODUTO.md](../docs/ESTADO-PRODUTO.md).
