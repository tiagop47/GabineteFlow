# Assinaturas no tablet da receção

Assinatura eletrónica simples, desenhada no tablet, com testemunha da equipa. **Fatia A (backend): só consentimento RGPD/marketing** (`DocumentKind.RgpdMarketingConsent`). O consentimento informado clínico (`ClinicalInformedConsent`) existe só no enum e fica para a Fatia B. CMD e Cartão de Cidadão ficam fora da v1. Incluído no módulo `Core` (sem licença própria).

## Percurso e invariantes

1. Na ficha, líder ou receção (`Admin`/`Reception`) confirma presencialmente a identidade do cliente e cria o pedido com a versão publicada e a testemunha (por omissão, o próprio colaborador). **O pedido exige que a testemunha ou o emissor tenham um PIN de saída utilizável (`409 SigningPinRequired` caso contrário)**; quando o utilizador atual não tem PIN, o diálogo permite defini-lo antes de iniciar. A resposta traz o segredo **uma única vez**. Um novo pedido para o mesmo cliente substitui o pendente (`StatusReason = Superseded`).
2. **Mesmo dispositivo.** O frontend guarda o segredo só em memória (nunca no URL) e chama `open`, que revalida o PIN de saída, consome o segredo e cria o cookie isolado. Recarregar antes do `open` perde o segredo e obriga a criar novo pedido.
3. O cliente lê o texto, escolhe cada opção (SMS e email promocionais, sem pré-seleção), vê a nova renderização (`preview`), indica o nome e desenha a assinatura. O `sign` confirma o hash que viu.
4. Numa transação: lock do paciente (`schedule-patient`, ordem global de `AvailabilityRepository`) → linha do pedido `FOR UPDATE` → prova `SignedDocument` + pedido `Signed` + auditoria + consentimento promocional por canal (`ApplyPromotionalConsentAsync`, upsert atómico que preserva transacionais e aniversário). As alterações de consentimento são atribuídas ao cliente (`patient:{id}`).
5. A cópia fica disponível logo após assinar (`GET /api/signing/session/copy`) e para o líder. Sair do modo exige o PIN da **testemunha ou do emissor do pedido** — mais ninguém: outro `staffMemberId` responde o mesmo 403 de um PIN errado. O diálogo oferece apenas essas duas opções (sem `staffMemberId`/`actor`, o servidor usa a testemunha). O desbloqueio termina a sessão de assinatura (e cancela o pedido se ainda estiver pendente, `Unlocked`); **nunca autentica a API da equipa**.

O cookie isolado `__Host-GabineteFlow-Signing` (HttpOnly, Secure, SameSite=Strict, `Path=/`, sem renovação) só autoriza `/api/signing/session/*`. A sua duração usa o `ExpireTimeSpan` configurado para a autenticação da equipa, contado a partir da abertura da assinatura. O cookie da equipa só autoriza as rotas da equipa. Nas rotas da equipa, `SigningModeLockMiddleware` responde 423 (`SigningModeActive`) enquanto o tablet enviar o cookie de uma sessão sem saída registada. O bloqueio mantém-se após expiração ou cancelamento do pedido noutro dispositivo. O PIN continua a permitir a saída nesses casos. O middleware remove cookies de sessões com saída registada por PIN ou abandono, assim como cookies inválidos ou órfãos. Cada chamada relê pedido, sessão (`SessionId` no cookie e `TabletExitedAtUtc`, gravado só pela saída no tablet), módulo `Core` e estado do cliente — incluindo as leituras (`GET /session`, `preview`, `copy`), que respondem como o `sign` (409 `PatientInactive`, 403 módulo). Respostas com `no-store`.

## Entidades e prova

| Entidade | Dados e regras |
| --- | --- |
| `DocumentTemplateVersion` | Empresa, `TemplateKey` (`rgpd-marketing`), tipo, revisão, título, texto, opções `{key,label}` (exatamente `promotionalSms` e `promotionalEmail`), estado `Published`/`Retired`. Uma publicada por chave. Se ainda não houver versões, a publicação direta pelo líder cria a revisão 1. Se o modelo for usado primeiro na listagem ou num pedido, o serviço cria a revisão 1 com texto provisório, por validar juridicamente. |
| `SigningRequest` | Gabinete, empresa, cliente, versão, testemunha (`StaffMember` + utilizador), criador, prazo (30 min), hash SHA-256 do segredo, resgate, `SessionId`, estado `Pending`/`Signed`/`Cancelled`/`Expired` e motivo técnico. Um pendente por cliente e tipo. As falhas de PIN de saída contam **no pedido**: 5 → pedido cancelado se pendente (`PinAttemptsExceeded`) e desbloqueio da sessão recusado durante 15 min. |
| `SignedDocument` | Imutável. Texto renderizado exato, SHA-256 dos bytes UTF-8, versão do renderizador, opções, nome do signatário (texto livre obrigatório, 2–100), traços, contagens, hash da submissão, instante UTC do servidor, testemunha. |
| `DocumentRevocation` | Imutável. Âmbito `PromotionalSms`/`PromotionalEmail`/`PromotionalAll`, ator e instante. Só pode revogar um âmbito que a prova concedeu (outro → 400). Estado efetivo = prova menos revogações; `CommunicationPreferences` só desliga um canal quando nenhum `SignedDocument` mais recente e não revogado do mesmo cliente o concede. |
| `StaffPinCredential` | Hash (hasher do Identity) de PIN com 4–8 algarismos, sem texto simples. Não tem bloqueio: as falhas contam no pedido. |

Renderizador v1 determinista (sem datas): título, gabinete e revisão, nome do cliente na ficha, corpo informativo (sem caixa de seleção) e linhas `[x]`/`[ ]` por opção. Traços: `int[][][]`, pontos `[x,y]` inteiros 0..4096, ≤6 traços, ≤250 pontos por traço, ≤1200 no total; decimais ou fora do intervalo → 400 antes de gravar. Teto HTTP global de 256 KiB inalterado.

A sequência `ProofSequence` é atribuída sob o lock do paciente e tem um índice único por empresa e paciente, comum a todos os gabinetes. As provas antigas foram numeradas por paciente. A migração do índice interrompe-se com um erro explícito ao detetar duplicados, preservando as provas existentes.

## API e autorização

Equipa: política `Clinic` com papéis `Admin,Reception` (profissional → 403). CSRF de `/api/auth/csrf`. Pedidos e provas filtrados pelo gabinete atual; fora dele → 404.

| Método e rota | Acesso e resposta |
| --- | --- |
| `GET /api/documents/templates?kind=RgpdMarketingConsent` | Versões publicadas (`DocumentTemplateView`). |
| `POST /api/documents/templates/rgpd-marketing/versions` | Só líder. `{title, bodyText, options:[{key,label}]}` → 201; retira a anterior. |
| `POST /api/documents/signing-requests` | `{patientId, templateVersionId?, witnessStaffMemberId?}` → 201 `{requestId, accessSecret, expiresAtUtc}`. 404 cliente/versão/testemunha fora de âmbito; 409 cliente arquivado/anonimizado. |
| `GET /api/documents/signing-requests?patientId=` · `GET …/{id}` | Estado (`SigningRequestView`), sem texto, traços nem nome. |
| `POST /api/documents/signing-requests/{id}/cancel` | 204; 409 se já não estiver pendente. |
| `GET /api/documents/{id}` · `GET /api/documents/{id}/copy` | Só líder (receção → 403). Metadados com revogações e estado efetivo; cópia exata. Leituras auditadas. |
| `POST /api/documents/{id}/revocations` | Só líder. `{scope}` → 201 novo evento e preferências atualizadas na mesma transação; repetição do mesmo âmbito → 200; âmbito que a prova não concedeu → 400. |
| `PUT` · `DELETE /api/team/members/{id}/pin` | `{pin}` no PUT. Sucesso → 204. Líder para colaboradores da empresa, restantes utilizadores só para si. Definir exige colaborador ativo e papel `Admin`/`Reception` num gabinete da empresa ou papel de líder. O DELETE permite remover PINs antigos de colaboradores inativos ou que perderam o papel. |

Onde definir ou remover o PIN na interface:

- **Equipa → Funcionários** (`/funcionarios`, ficha do funcionário) apresenta «PIN do tablet de assinatura» a quem gere a equipa. Para colaboradores inativos, só «Remover PIN» está disponível.
- **A minha conta** (`/conta`) apresenta a secção do próprio PIN a utilizadores com `staffMemberId` e papel `Admin`/`Reception` no gabinete em uso ou papel de líder, fora da mudança forçada de palavra-passe.
- `/api/auth/me` devolve `hasSigningPin` para o próprio utilizador quando tem um destes papéis. A lista da equipa continua sem expor o estado do PIN de terceiros.

Tablet (`[Authorize(AuthenticationSchemes = SigningSession)]`, CSRF do token devolvido pela própria sessão):

| Método e rota | Acesso e resposta |
| --- | --- |
| `POST /api/signing/session/open` | Anónimo (CSRF de `/api/auth/csrf`). `{requestId, secret}` → 204 + cookie. 401 segredo inválido ou já usado; 409 cancelado; 410 expirado; 403 sem `Core`. |
| `GET /api/signing/session` | 200 `{status, csrfToken, kind, title, clinicName, options, renderedText, renderedSha256, rendererVersion, expiresAtUtc, signedDocumentId, signedAtUtc}` (já assinado: sem texto). 409 cancelado, 410 expirado. |
| `POST /api/signing/session/preview` | `{options:{promotionalSms, promotionalEmail}}` → 200 `{renderedText, renderedSha256, rendererVersion}`, sem gravar. |
| `POST /api/signing/session/sign` | `{options, signerName, strokes, expectedRenderedSha256, rendererVersion?}` → 201 `{signedDocumentId, documentSha256, signedAtUtc}`. Repetição idêntica → 200 com o mesmo resultado; outra submissão depois de assinado ou hash diferente da renderização do servidor → 409 (`DocumentChanged`). |
| `GET /api/signing/session/copy` | Cópia exata após assinar. |
| `POST /api/signing/session/unlock` | `{staffMemberId?, pin, actor?}` (`staffMemberId` só aceita a testemunha ou o emissor; `actor: "issuer"` usa o emissor; omissão: testemunha) → 204 e cookie removido. 403 PIN errado, sem PIN, sem acesso, outro colaborador ou sessão bloqueada por 5 falhas (15 min, por pedido); 400 formato. |
| `POST /api/signing/session/abandon` | Saída de emergência sem PIN: termina a sessão de assinatura, cancela pedido pendente (`Abandoned`) e termina também a sessão da equipa (ambos os cookies removidos → `/entrar`). |

Cópia (formato v1, JSON): `title`, `clinicName`, `documentText` exato, `documentSha256`, `options`, `signerName`, `signedAtUtc`, `strokes`, revisão, IDs técnicos e testemunha. **A versão imprimível/PDF é gerada pelo frontend a partir deste JSON**; o backend não gera PDF. Enquanto a janela da cópia está aberta (a carregar, com erro ou carregada), qualquer impressão, incluindo Ctrl+P, mostra só uma cópia isolada da folha; a ficha do cliente nunca vai para o papel. A assinatura é mostrada em 3:1, uma aproximação: os traços guardados não têm a proporção da área de captura.

Erros: 400 corpo, traço, nome ou opção inválidos; 401 sessão ou segredo; 403 papel, PIN ou módulo; 404 fora de âmbito; 409 estado ou hash; 410 pedido expirado; 413 corpo acima do limite; 429 limites `signing-open` (10/min/IP), `signing-session` (60/min/pedido), `signing-unlock` (10/min/pedido).

## RGPD e cópia

- A exportação RGPD (`/api/patients/{id}/export`) inclui `signedDocuments` (cópia exata e revogações) de toda a empresa.
- A anonimização cancela os pedidos pendentes em todos os gabinetes (`Anonymized`), termina as sessões e retira as preferências (como antes). **A prova assinada é conservada íntegra com acesso restrito ao líder, pendente de validação jurídica** do prazo e fundamento.
- Traços, nomes, textos e cópias ficam fora de logs e da auditoria técnica (só IDs, ação, ator e instante).

## Provas

- Unitários (`SigningDocumentTests`): renderização determinista, hash por opção, opções explícitas, limites de traços, nome, hash da submissão e bloqueio do desbloqueio por pedido.
- Fronteira sem base (`RequestBoundarySweepTests`, `SigningTests.An_authenticated_team_session_is_not_a_signing_session`): 400/413 nas novas rotas; sessão da equipa → 401 na API de assinatura.
- PostgreSQL (`SigningTests`, executados): segredo único e reutilizado, isolamento dos dois cookies, bloqueio 423 da API da equipa, preview sem escrita, assinatura atómica com consentimento e auditoria, hash adulterado, traços inválidos, concorrência (prova única), expirado 410, cancelado 409, outro gabinete 404, profissional 403, receção sem leitura da prova, PIN de terceiro recusado, 5 falhas por pedido (cancelamento + bloqueio de 15 min sem afetar o PIN noutros pedidos), revogação por âmbito concedido e prova mais recente, exportação, anonimização, cliente arquivado a meio (leituras respondem como o `sign`), e nova revisão sem alterar provas.
- Por provar: percurso no tablet (frontend), falha parcial forçada com rollback, gate integral.

## Questões em aberto

- **Validar com advogado e encarregado de proteção de dados:** texto do modelo (o texto fornecido pelo sistema é provisório e separa a informação sobre o tratamento dos consentimentos promocionais), se a assinatura simples com testemunha basta, representação e capacidade (o nome do signatário é livre e não tem de coincidir com o da ficha), entrega da cópia, prazos e fundamento para conservar a prova e os traços após a anonimização, e quem pode revogar.
- **Decisão de produto:** tablet separado (exige outro mecanismo de entrega do segredo), saída do modo sem cookie da equipa no mesmo browser, validade do pedido (30 min) e do PIN, percurso assistido.
