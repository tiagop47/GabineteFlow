# Interface GabineteFlow

Angular 21, standalone, OnPush, signals, formulários reativos tipados e rotas carregadas por funcionalidade. A interface usa a API real e cookies de sessão; não guarda credenciais ou dados de pacientes no localStorage.

## Executar

Requer Node.js 24 e a API configurada conforme o README da raiz, em `https://localhost:7240`.

```powershell
cd C:\projects\GabineteFlow\frontend
npm ci
npm start
```

Abrir `https://localhost:4200`. O proxy de desenvolvimento encaminha `/api` para a API; a exceção ao certificado autoassinado aplica-se apenas a esse proxy. Usar a conta criada pelo bootstrap da API. Serviços e profissionais começam vazios e são configurados pelo administrador.

Para servir a interface na mesma origem HTTPS da API:

```powershell
npm run publish:api
cd ..\backend
dotnet publish src/GabineteFlow.Api -c Release
```

O build Angular deve preceder o publish .NET. `publish:api` copia os ficheiros estáticos para `wwwroot`; as rotas da interface têm fallback para index.html. Endpoints desconhecidos `/api` continuam a devolver 404. O alojamento final necessita de certificado e configuração de produção próprios.

## Incluído

- Login, sessão, logout e navegação conforme o papel.
- Hoje, próxima consulta, contadores operacionais e agenda diária/semanal com filtro por profissional; lista compacta em telemóvel.
- Criação, confirmação, conclusão, cancelamento, falta e reagendamento, com feedback de conflitos.
- Pesquisa/criação de pacientes, contactos e histórico de consultas por mês.
- Pesquisa/importação XD quando a integração está configurada; detalhes da marcação com estado de enriquecimento XD.
- Configuração do espaço de trabalho atual (nome e fuso horário) para Admin, com passos para preparar profissionais, serviços e pacientes.
- Criação e listagem de serviços/profissionais para Admin.

Ainda não inclui edição completa de fichas/configurações, timeline fiscal agregada, faturas/PDF, email/SMS, tarefas administrativas ou gestão visual de contas. A integração XD necessita de validação na instalação do gabinete.

## Decisões de implementação

`core` concentra contratos HTTP, sessão, erros e conversão temporal; `features` contém páginas e casos de uso; `shared` contém apenas elementos reutilizados. Estado local com signals, pesquisa com cancelamento RxJS, sem biblioteca de estado global adicional. ESLint verifica TypeScript, templates, OnPush e regras de acessibilidade.

O interceptor renova CSRF antes de cada mutação. Não repete escritas automaticamente. A criação conserva a chave de idempotência para a mesma intenção; alterações usam If-Match. Guards organizam navegação, enquanto a API aplica a autorização. O fuso do gabinete vem da sessão e Temporal rejeita horas ambíguas/inexistentes na mudança de hora.

## Verificação

```powershell
npm run lint
npm test
npm run build
```

O E2E usa Edge instalado, API com interface publicada e PostgreSQL de teste. Para preparar e limpar automaticamente uma base e API descartáveis com credenciais geradas, execute na raiz `python scripts/testes_e2e.py` (ou `scripts/Testes.ps1 -Todos` para todas as suites). Requer Python, Node, Edge e o PostgreSQL local do compose, com POSTGRES_PASSWORD no .env; não altera contas ou dados da aplicação local.

Também é possível usar manualmente um ambiente de testes existente. Nesse modo os dados ficam nessa base; nunca executar numa base de produção. Preparar uma conta Admin de teste pelo bootstrap e configurar:

```powershell
$env:GF_E2E_URL = 'https://localhost:7247'
$env:GF_E2E_USER = 'utilizador-de-teste'
$credential = Read-Host 'Password de teste' -AsSecureString
$env:GF_E2E_PASSWORD = [System.Net.NetworkCredential]::new('', $credential).Password
try { npm run e2e }
finally { Remove-Item Env:GF_E2E_PASSWORD; $credential = $null }
```

Playwright aceita o certificado de desenvolvimento apenas neste teste. O fluxo testa sessão, configurações, paciente, marcação, confirmação, reagendamento, cancelamento e logout, incluindo agenda móvel e análise axe. Screenshots e traces podem conter os dados de teste: não publicar artefactos obtidos com dados reais. O workflow CI executa lint, testes unitários e build Angular; E2E requer o ambiente completo descrito acima.

Referências: [Angular signals](https://angular.dev/guide/signals), [Reactive forms](https://angular.dev/guide/forms/reactive-forms), [HTTP interceptors](https://angular.dev/guide/http/interceptors).

O espaço de trabalho corresponde ao gabinete atual: esta entrega não cria nem alterna entre vários gabinetes. A alteração do fuso conserva os instantes das marcações e muda a sua apresentação. Alterações concorrentes são rejeitadas para permitir rever a configuração antes de guardar.
