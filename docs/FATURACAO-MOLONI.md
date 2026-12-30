# Faturação certificada (módulo `Invoicing`, Moloni)

Contrato do plano aprovado pelo utilizador em 04/12/2026. A GabineteFlow **não** é software de faturação certificado e não passa a ser. Com o módulo `Invoicing`, a app prepara documentos e pede a sua emissão ao software certificado da empresa cliente, através da API do fornecedor. O primeiro fornecedor é a Moloni. A empresa cliente é o emitente e responde pelo conteúdo, pelas taxas, pelas isenções e pelo NIF (DL 28/2019, art. 5.º, n.º 1).

Sem o módulo, o POS continua a registar vendas e a fatura é emitida à parte (XD ou Portal das Finanças), como em [Artigos e vendas](ARTIGOS-E-VENDAS.md). O risco do talão atual mantém-se nesse caso (ver [Talões e documentos ao cliente](#talões-e-documentos-ao-cliente)).

## Princípios invioláveis

1. **A app nunca fecha um documento que não identificou.** Só se fecha, por `document_id`, um rascunho criado e verificado por esta intenção. Rascunhos não são documentos fiscais; o fecho é o único passo que cria um.
2. **Um evento de negócio, um documento lógico.** Cada venda, recebimento ou anulação dá origem, no máximo, a um documento lógico por ação fiscal, com índice único. As várias tentativas técnicas ficam por baixo desse documento.
3. **Nenhuma chamada externa dentro de uma transação ou bloqueio de negócio.** A intenção grava-se na mesma transação da venda; as chamadas à Moloni acontecem depois, num processador próprio.
4. **O documento entregue ao cliente é o da Moloni.** Com o módulo ativo, nenhum percurso da app (POS, Agenda, Caixa) entrega ao cliente um talão com linhas e preços.
5. **Dados mínimos.** Para a Moloni vão só a designação fiscal aprovada, quantidades, preços, impostos, pagamentos e a identificação do comprador quando exigida ou pedida. Nunca observações, notas, diagnósticos ou outro texto clínico.
6. **Falha fechada e visível.** Configuração incompleta, ligação inválida, empresa Moloni diferente ou licença retirada bloqueiam a emissão e aparecem no ecrã. Não se recorre a outra conta, série ou empresa.
7. **Fornecedor substituível.** O domínio fala com `IFiscalDocumentProvider`. A Moloni é um adaptador.

## Módulo comercial

- Código `Invoicing` em `ModuleCatalog`, dependência `Core`. Licença da organização ([Módulos](MODULOS.md)).
- Assembly `GabineteFlow.Invoicing`, composto como `GabineteFlow.Communications` (`AddInvoicing`/`UseInvoicing`). Esquema PostgreSQL `invoicing` na base da API.
- **Saídas HTTP.** `ExternalHttpSafety` passa a ser uma lista de permissões partilhada por módulos: cada módulo regista os seus anfitriões quando o canal está pronto. A Moloni regista `api.moloni.pt`. Hoje o filtro bloqueia tudo o que não é uSendit ou Resend.
- **Um emitente por evento.** Com `Invoicing` ativo, a app é o canal de emissão das vendas e recebimentos que regista. A empresa não emite manualmente esses mesmos documentos na Moloni ou no XD. A série usada pela integração é **exclusiva da integração** (sem uso manual). A ativação exige confirmação explícita do líder.
- **Licença retirada.** Sem licença não se planeiam novas intenções (o POS volta ao comportamento atual) e o processador para. As intenções pendentes ficam visíveis num aviso ao líder e só se resolvem manualmente. O histórico de documentos continua acessível em leitura.
- **Reconciliação XD.** Cada `CashMovement` de receita ganha a coluna `FiscalChannel`, gravada na mesma transação do recebimento: `Moloni`, `Xd`, `Externo` (Portal das Finanças, profissional independente) ou `SemDocumento`. `ReconcileWithXdAsync` compara com o XD só a soma dos movimentos `Xd` do mesmo âmbito e data; se o âmbito do XD não for verificável, mostra «Reconciliação indisponível». Movimentos anteriores ao módulo ficam `Xd` quando a organização tem `XdSync`, senão `Externo`; entradas manuais ficam `SemDocumento`.

## Enquadramento fiscal resumido

Fonte: investigação de 04/12/2026 com versões consolidadas da AT. Confirmar com o contabilista de cada cliente antes da ativação.

| Tema | Regra a aplicar |
| --- | --- |
| Tipo de documento | **Fatura-recibo (FR)** quando o cliente paga no ato. Fatura simplificada não é usada na primeira versão (limite de 100 € em serviços, CIVA art. 40.º). Fatura + recibo fica para pagamentos a crédito. |
| Prazo | Até ao 5.º dia útil após o serviço. **Pagamentos recebidos antes ou no momento do serviço faturam-se na data do recebimento** (CIVA art. 36.º, n.º 1, c)). Na prática, a FR deve sair no próprio dia. |
| Data do documento | A data do documento é a da emissão. O rascunho leva a data do dia em que é criado e o fecho substitui-a pela data do dia do fecho. Enquanto um fecho está incerto, a data enviada fica congelada; se a reconciliação confirmar que o documento continua rascunho, o novo fecho usa a data desse dia, nunca anterior à do último documento da série. A Moloni exige datas crescentes por série. Quando a data do serviço ou do pagamento difere da emissão, o documento indica-a numa nota fixa («Data da prestação: dd/mm/aaaa»), sem outro texto (CIVA art. 36.º, n.º 5, f)). |
| Comprador | Consumidor: NIF só se o pedir (o antigo limite de 1 000 € do art. 36.º, n.º 15 foi revogado). Empresa: nome, morada e NIF obrigatórios. Se a Moloni ainda recusar consumidor final a partir de 1 000 € (validação antiga, a testar abaixo, no limite e acima), a emissão fica `Failed` com essa indicação e a receção só acrescenta identificação se o cliente a fornecer. A app nunca envia o nome da ficha sem pedido do cliente. NIF com dígito de controlo validado antes de enviar. NIF errado obriga a anular e reemitir. |
| IVA | Taxa **e** motivo de isenção por linha. Atos de saúde de profissionais habilitados com finalidade terapêutica: isento (art. 9.º, `M07`). Estética sem finalidade terapêutica e ginásios: taxa normal. Serviços paramédicos em ginásios faturam-se à parte. |
| Packs | Tratamento por confirmar com o contabilista (adiantamento com fatura final ou venda do serviço completo). Até essa confirmação, a venda de um pack fica com canal `Externo` e o POS avisa, antes de aceitar o pagamento, que a fatura é emitida fora da app. |
| Correções | **Nota de crédito** quando muda o valor ou o IVA. **Anulação** quando a venda nunca existiu ou há erro formal. A regularização a favor da empresa exige prova externa de reembolso ou conhecimento do cliente (CIVA art. 78.º, n.º 5); um movimento interno de caixa não basta. |
| Comunicação à AT | Feita pela Moloni (séries comunicadas, ATCUD, QR, SAF-T). A empresa confirma rejeições na Moloni. |
| Indisponibilidade | A lei prevê impressos tipográficos autorizados, depois registados no software certificado. O talão da app não os substitui. |
| Conservação | 10 anos (DL 28/2019, art. 19.º). |
| Coima | 1 500 € a 18 750 € por não usar software certificado (RGIT art. 128.º). |

## Ligação à Moloni

**Sem password guardada.** OAuth 2.0 com `authorization_code`. A pessoa autentica-se no site da Moloni; a app guarda só tokens.

- **Credenciais de programador.** Cada instalação usa um *Developer ID* e *Client Secret* próprios (gratuitos), porque a Moloni documenta um único callback por Developer ID. O operador grava-os no Admin, cifrados com `IntegrationSecretProtection` (prefixo `gf:moloni:v1:`, organização como dados autenticados adicionais). `IntegrationProvider` ganha `Moloni`; o prefixo, o serializador e a página do Admin passam a conhecê-lo.
- **Quem liga.** Só o líder, na app (Configuração → Faturação), com licença e `Invoicing.Manage`. Escolhe «Ligar à Moloni», autentica-se na Moloni e confirma a empresa.
- **Callback.** A Moloni redireciona para uma rota Angular (`/configuracao/faturacao/moloni`). O cookie de sessão é `SameSite=Strict` e não acompanha essa navegação; a página limpa `code` e `state` do endereço e envia-os por `POST /api/invoicing/connection/complete`, já com sessão e CSRF. A API revalida líder, licença e versão da ligação.
- **`state`.** Aleatório, guardado no servidor com o utilizador, a organização e a versão da ligação; uso único, caduca em 10 minutos, comparação em tempo constante. PKCE se a Moloni o suportar. A documentação da Moloni não refere `state`: sem confirmação (pergunta 7), não se ativa. A verificação do NIF da empresa já impede ligar uma conta Moloni alheia.
- **Empresa Moloni.** `companies/getAll` lista as empresas acessíveis. Só se aceita a que tem NIF igual a `Organization.VatNumber` normalizado. O `company_id` fica fixo na ligação e em cada documento. Mudar de empresa exige desligar e ligar de novo.
- **Tokens.** Guardados cifrados (mesma proteção) numa tabela `invoicing.provider_tokens` da base da API, que o papel de execução pode escrever; as tabelas do Admin continuam só de leitura para a API. O access token dura 1 h e o refresh token 14 dias; cada renovação devolve um par novo, gravado numa única escrita. Uma renovação de cada vez por ligação (bloqueio `invoicing-token:{connectionId}`), **nunca dentro do bloqueio de emissão**. Renovação diária mesmo sem vendas. Falha ou resposta perdida: ligação «Requer nova autorização», emissão em pausa, aviso ao líder.
- **Voltar a ligar.** Uma nova ligação só herda as intenções pendentes se a empresa Moloni for a mesma (`company_id` e NIF); senão, ficam em `Review`.
- **Desligar.** Só o líder. Apaga os tokens, mantém o histórico, para a emissão; pendentes ficam visíveis.
- **Segredos fora de logs.** Os tokens viajam na query string: os registos HTTP removem query e corpo. Links de PDF nunca se registam.

## Configuração fiscal

Por organização, com versões (`If-Match`) e auditoria. Uma intenção sem configuração completa fica `Blocked` e o ecrã diz o que falta.

| Item | Regra |
| --- | --- |
| Série por gabinete | De `documentSets/getAll`, exclusiva da integração. A primeira emissão confirma que está comunicada à AT para FR e NC; se não estiver, `Blocked`. |
| Métodos de pagamento | Mapeamento explícito de cada `PaymentMethod` para `payment_method_id`. |
| Consumidor final | `customer_id` do cliente `999999990`, resolvido e verificado na empresa ligada. |
| Classe fiscal de artigos **e serviços** | Artigos do POS e serviços da Agenda (`Service`) ganham taxa, motivo de isenção quando a taxa é 0 e designação fiscal. Taxa 0 sem motivo bloqueia a emissão. A app não decide se um ato é terapêutico: o líder classifica com o contabilista. Alterações versionadas; cada documento guarda a classe usada. |
| Artigo na Moloni | Associado ou criado por referência imutável `GF-A-{id}` (artigo) ou `GF-S-{id}` (serviço), com `products/getByReference` (`exact=1`, confirmando a referência na app) antes de `products/insert`, dentro do bloqueio da empresa para não criar artigos repetidos. Guarda-se o `product_id`. O preço dos serviços passa a ser, como o dos artigos, **com IVA**: a ativação mostra os serviços existentes e o líder confirma essa leitura antes de emitir; o valor líquido calcula-se por linha com arredondamento ao cêntimo, verificado contra o rascunho. |
| Profissionais independentes | Marca por profissional «Fatura em nome próprio». Consultas desses profissionais não geram documento da empresa. |
| Taxas de IVA | Lidas de `taxes/getAll` da empresa; nada fixo no código. |

## Eventos que geram documentos

| Evento | Documento | Notas |
| --- | --- | --- |
| Venda no POS | FR | Packs só depois da confirmação do contabilista. |
| Recebimento de consulta (`CashMovement` Income com `AppointmentId`) | FR | Designação fiscal do serviço. Pagamento antes da consulta também é faturado no recebimento. |
| `settle-free` (preço 0), `settle-pack` (consumo) | Nenhum | |
| Anulação de venda com FR `Issued` | Nota de crédito total | Reembolsos parciais ficam para depois. |
| Anulação de venda sem FR fechada | Nenhum | Ver [Anulação durante a emissão](#anulação-durante-a-emissão). |
| Cancelamento de consulta já paga | Nenhum automático | A FR mantém-se. Um reembolso usa a nova ação «Reembolsar recebimento» (Admin, motivo, `Idempotency-Key`), só para recebimentos em dinheiro com FR `Issued` (nunca `settle-free` nem `settle-pack`): grava a saída de caixa e a intenção `Credit` ligada à FR, na mesma transação (F5). A nota de crédito não leva pagamentos. |
| Movimento manual de caixa | Nenhum | Com o módulo ativo, o backend recusa entradas manuais com paciente associado ou motivo comercial; vendas e consultas passam sempre pelo POS ou pelo recebimento da consulta. |

Uma venda de total 0 não gera documento. Taxas de falta, sinais e vales: fora da primeira versão.

## Modelo de dados (`invoicing`)

- **`FiscalDocument`** (documento lógico). `OrganizationId`, `ClinicId`, `SourceType` (`Sale`, `CashMovement`), `SourceId`, `Action` (`Issue`, `Credit`, `Cancel`), `RelatedDocumentId`. `Revision` (1 por omissão). Índice único `(OrganizationId, SourceType, SourceId, Action, Revision)`. Uma nova revisão só nasce da transição explícita «Corrigir e reemitir» (erro formal, por exemplo NIF errado), por esta ordem: intenção `Cancel` da revisão anterior (`documentCancel`), confirmação por `getOne` de `status=2`, e só então a revisão seguinte (ou após a nota de crédito total, descrita a seguir). Se a Moloni recusar a anulação (por exemplo, já comunicada à AT), a correção faz-se com nota de crédito total, conforme o contabilista. A revisão seguinte só nasce depois de a anulação confirmada (`status=2`) **ou** de a nota de crédito total estar `Issued`; cada revisão tem no máximo uma sucessora. Fixa `ConnectionId`, `ProviderCompanyId`, `DocumentSetId`, `DocumentType`, datas do facto, do pagamento e da emissão (fuso do gabinete, separadas da `CashDate`), classe fiscal usada, comprador e payload mínimo com hash. Estado, `Version`, `VoidRequested`, `AuthorizedDraftId` (o único `document_id` que pode ser fechado; muda só numa transição atómica que aposenta a tentativa anterior). Resultado: `ProviderDocumentId`, `Number`, `Atcud`, totais, `IssuedAt`.
- **`FiscalDocumentLine`**. Linha, designação, quantidade, preço líquido, taxa, motivo de isenção, total; `ProviderDocumentProductId` lido depois do fecho, necessário para a nota de crédito.
- **`FiscalDocumentAttempt`** (tentativas técnicas). Número da tentativa, `Reference` opaca própria (ex.: `GF-7K2M9Q4T-2`, sem dados pessoais), `ProviderDraftId`, `ClaimedAt`, `LeaseUntil`, `SendStartedAt`, resultado, código de erro. Único `(FiscalDocumentId, AttemptNumber)`.
- **`FiscalDocumentEvent`**. Histórico imutável de transições (estado anterior e novo, código, ator ou processo, data).
- **Comprador.** NIF só quando pedido ou exigido; nome e morada só para empresas; nome de consumidor só quando o próprio o fornece para a fatura. Nunca nome de consumidor sem NIF.

Todas as entidades entram em `ProtectHistory`. Nenhuma entra em `DataRetentionService` ou outras purgas. Um gatilho PostgreSQL `BEFORE DELETE` recusa apagar linhas do esquema (`ExecuteDeleteAsync` contorna `ProtectHistory`). Conservação de 10 anos.

## Motor de emissão

```text
Pending ──▶ Drafting ──▶ Drafted ──verifica──▶ Closing ──▶ Issued
  │            │             │                    │
  │            ├─ recusa de validação ─▶ Failed    ├─ incerto ─▶ CloseUnknown
  │            └─ incerto ─▶ DraftUnknown          └─ recusa ─▶ Review
  │                          └─ conteúdo diferente ─▶ Review
  ├─ configuração em falta ─▶ Blocked ─▶ Pending
  └─ venda anulada antes do fecho ─▶ Cancelled   (também a partir de Blocked, Failed, Drafted)
```

1. **Planear.** O `FiscalDocument` (`Pending`) grava-se na transação da venda ou do recebimento, com a auditoria. Repetir o pedido com a mesma `Idempotency-Key` devolve a venda original sem nova intenção. A chave de idempotência da venda passa a incluir os dados fiscais do comprador.
2. **Acordar.** Depois do commit, a API sinaliza o processador (canal em memória) para a emissão começar em segundos; a sondagem periódica cobre falhas desse sinal.
3. **Reclamar.** `FOR UPDATE SKIP LOCKED` sobre uma linha, com concessão (`LeaseUntil`, 15 minutos) e bloqueio `invoicing-company:{companyId}` para uma escrita de cada vez por empresa. Ordem de bloqueios fixa: token, depois empresa. Antes do pedido externo grava `SendStartedAt` numa transação própria e verifica que a concessão continua sua.
4. **Rascunho.** `invoiceReceipts/insert` com `status=0`, `your_reference` da tentativa, `date` e `expiration_date` com a data do dia do envio (a data de emissão só se fixa no fecho). Com `document_id`: `Drafted`. Recusa com código de validação de campo documentado: `Failed`, com o código. Qualquer outro erro, timeout, resposta perdida ou concessão expirada durante o envio: `DraftUnknown`.
5. **Verificar.** `getOne` pelo `document_id`: cliente, linhas, impostos, pagamentos e totais têm de coincidir com o payload. Diferença (rascunho editado, arredondamento): `Review`.
6. **Fechar.** `invoiceReceipts/update` para o `AuthorizedDraftId`, com o **payload completo verificado**, a data de emissão e `status=1`. Antes, uma transição atómica `Drafted → Closing` falha se `VoidRequested` estiver marcado. Sucesso: `getOne` lê número, ATCUD e `document_product_id`; grava `Issued`. Incerto: `CloseUnknown`.
7. **Serializar com a anulação.** A anulação e cada transição do processador bloqueiam a mesma linha `FiscalDocument` (`FOR UPDATE`). Sempre que uma transição deixa a linha `Issued` com `VoidRequested`, cria na mesma transação a intenção `Credit` (única pelo índice). Regressão: anulação concorrente com o fecho termina sempre com nota de crédito.
8. **Gravar com cerca.** Cada resultado grava-se só se o estado e a concessão lidos ainda forem os mesmos (`ExecuteUpdate ... WHERE`), como em `OutboxProcessor`.
9. **Concessões expiradas.** Em `Closing`, a concessão expirada passa a `CloseUnknown`. Em `Drafting`, o `SendStartedAt` da tentativa ativa decide: sem o selo nada foi enviado, e o documento volta a `Pending` (ou `Cancelled`, se `VoidRequested`); com o selo passa a `DraftUnknown`; se a tentativa ativa não existir, passa a `Review` para verificação manual, sem reenvio. `DraftUnknown` gravados antes desta distinção são ambíguos (não se sabe se houve envio): reconciliam-se por pesquisa como antes e uma nova tentativa só nas condições da reconciliação, com ação manual do líder. Não há varrimento ao arranque; vários processos podem coexistir durante uma atualização.

### Reconciliação

- **`CloseUnknown`.** Só leitura: `getOne` pelo `document_id`. `status=1` com conteúdo igual: `Issued`. `status=0`: volta a verificar com intervalos crescentes. Voltar a fechar o mesmo `document_id` só depois de a Moloni confirmar que fechos sobrepostos são seguros (pergunta 5), automaticamente ou por ação do líder; até lá fica em `Review` ao fim de 30 minutos. Outro estado ou conteúdo diferente: `Review`. Um `Review` vindo de fecho incerto guarda `CloseUncertain` e continua a ser reconciliado pelo ID; enquanto estiver marcado, não se apaga o rascunho, não se cria nova tentativa nem se resolve como «Emitido fora da app». Com `VoidRequested`, nunca se volta a fechar; se o primeiro fecho se confirmar, cria-se a nota de crédito.
- **`DraftUnknown`.** `getAll` com `your_reference` da tentativa, na empresa e série fixadas, todas as páginas; a referência compara-se exatamente na app e o conteúdo verifica-se com `getOne`. Só a tentativa ativa (a mais recente) pode ser adotada: um candidato igual com a referência dela passa a `AuthorizedDraftId` (`Drafted`). Candidatos de tentativas anteriores são sempre órfãos. Vários ou diferentes: `Review`.
- **Nova tentativa.** Sem candidato ao fim de 15 minutos, cria-se uma nova tentativa com nova referência. É seguro porque um rascunho não é documento fiscal e só se fecham rascunhos identificados. Condição: a Moloni confirmar que rascunhos não recebem número nem vão à AT (pergunta 4). Até lá, a nova tentativa exige ação manual do líder.
- **Rascunhos órfãos.** Um rascunho com referência de uma tentativa abandonada que apareça mais tarde é apagado (`invoiceReceipts/delete`, só aceita rascunhos). Um apagamento incerto confirma-se com `getOne` e repete-se até o rascunho desaparecer. Se aparecer fechado, alguém o fechou fora da app: `Review` com alerta de duplicado.
- **Resolução manual** (`Invoicing.Resolve`, com motivo e auditoria): «Associar documento existente» (a app lê e verifica o número indicado), «Emitido fora da app» (regista número e motivo), «Nova tentativa» (nas condições acima), «Anular venda» (segue a anulação), «Apagar rascunho» (só `status=0` e sem `CloseUncertain`), «Corrigir e reemitir» (erro formal num documento emitido), «Corrigir comprador e reenviar» (só antes da emissão, em `Failed`: nova versão do payload e nova tentativa, com motivo e auditoria).
- **Restauro.** O script de restauro grava `invoicing.settings.paused = true` na base restaurada. Antes de retomar, a reconciliação lista na Moloni (`getModifiedSince` desde a data da cópia, com sobreposição) todos os documentos da empresa com referências `GF-`, em qualquer série (incluindo séries configuradas depois da cópia). Cada um sem documento lógico local fica em quarentena (número, data, total, gabinete). A origem perdida não é recuperável pela referência, que é opaca. Enquanto houver quarentena, a emissão fica parada e as vendas ou recebimentos registados de novo ficam `Pending`. O líder resolve cada documento em quarentena: «Corresponde a esta venda ou recebimento» (associa-o, sem nova emissão) ou «Sem correspondência» (nota de crédito ou anulação, conforme o contabilista). As notas de crédito e anulações que resolvem a quarentena emitem-se durante a pausa; só as vendas e recebimentos ficam `Pending`. A emissão normal só retoma com a quarentena vazia.

### Transporte HTTP

Cliente nomeado, só `api.moloni.pt` e uma lista fixa de anfitriões de PDF confirmada pela Moloni (pergunta 10), em HTTPS, sem redirecionamentos, timeout de 30 s, **sem políticas de repetição**. HTTP 429 ou falha de autenticação antes do envio: tentativa não feita, espera crescente (1, 4, 16, 64 minutos) com limite. Erros registam só tipo, código HTTP e código Moloni.

## Anulação durante a emissão

A anulação de uma venda grava `VoidRequested` na mesma transação, com o reembolso.

| Estado do documento | Resultado |
| --- | --- |
| `Pending`, `Blocked`, `Failed` | `Cancelled`, sem chamada. |
| `Drafted` | Apaga o rascunho na Moloni e passa a `Cancelled`. |
| `Drafting`, `DraftUnknown` | `Drafting` com concessão expirada e sem `SendStartedAt` cancela sem chamada. Caso contrário aguarda a reconciliação. Rascunho encontrado: apaga-o, `Cancelled`. `Drafting` sem tentativa ativa: `Review` manual. Nunca fecha. |
| `Closing`, `CloseUnknown` | Aguarda, sem novo fecho. Se acabar `Issued`, cria a nota de crédito. |
| `Review` | Fica para resolução manual, com a anulação indicada; nunca fecha. Se o documento for um rascunho sem `CloseUncertain`, a ação «Apagar rascunho» apaga-o e passa a `Cancelled`. |
| `Issued` | Cria logo a intenção `Credit`. |

A anulação com FR emitida pede o método e a referência do reembolso (por exemplo, o comprovativo do terminal) ou a indicação de que o cliente foi informado; ficam ligados à nota de crédito como prova para a regularização do IVA, que o contabilista decide. A nota de crédito usa `associated_documents` com o `document_id` da FR e `products[].related_id` com o `document_product_id` de cada linha, copiado de `FiscalDocumentLine.ProviderDocumentProductId` para cada linha do payload imutável (`FiscalPayloadLine.RelatedProviderDocumentProductId`) aquando do planeamento da nota de crédito; antes de fechar o rascunho da nota de crédito, o processador valida a correspondência linha-a-linha com a FR emitida e encaminha qualquer divergência para `Review` sem fechar. Mesmo motor, verificação, fecho e reconciliação. `documentCancel` só por ação manual para duplicados comprovados ou erro formal.

## Talões e documentos ao cliente

**Risco identificado em 04/12/2026, independente da Moloni.** Os talões de venda e de recebimento atuais (`shared/thermal-ticket.ts`, usados no POS, Agenda e Caixa) mostram cliente, linhas, preços, total e pagamento. Um documento assim, apresentado ao cliente para conferir o fornecimento, é «fiscalmente relevante» (DL 28/2019, art. 2.º, b)) e deveria sair de software certificado; a frase «não serve de fatura» não basta. Decisão D2.

Com o módulo ativo:

- O cliente recebe o PDF da Moloni (`documents/getPDFLink` com assinatura), sem alterações. A API descarrega o ficheiro e devolve-o com `Cache-Control: no-store`; o link da Moloni nunca chega ao browser nem aos logs.
- O talão térmico da app deixa de ter linhas e preços em todos os percursos. Fica um comprovativo interno com o número do documento Moloni, ou «Documento fiscal em emissão».
- Envio por email: pela Moloni, se a API o permitir, ou pelo módulo `Communications`, com consentimento e sem guardar o PDF.

## Caixa, fecho e avisos

- O POS, o histórico de vendas e o detalhe da consulta mostram o estado: «Emitido (FR 2026/123)», «Em emissão», «Por resolver», «Bloqueado».
- A Caixa mostra quantos documentos do dia estão por emitir ou por resolver, pela data do facto. **O fecho avisa mas não bloqueia.**
- Qualquer documento por emitir no fim do dia do recebimento gera aviso ao líder; ao 3.º dia útil fica em destaque (prazo legal de 5 dias úteis só para serviços pagos depois). O aviso indica a contingência legal (impressos autorizados).

## RGPD e privacidade

- **Designações.** Só designações fiscais aprovadas pelo líder, sem detalhe clínico.
- **Bases legais.** Obrigação legal (art. 6.º, n.º 1, c)) para os dados fiscais. Uma designação de ato de saúde ligada a um NIF é dado de saúde: tratamento necessário à prestação de cuidados e ao cumprimento da obrigação fiscal (art. 9.º, n.º 2, h)), limitado ao necessário. O líder pode escolher designações genéricas («Consulta», «Sessão»).
- **Na Moloni.** Um cliente com NIF fica registado na conta Moloni da empresa (software do próprio cliente, que é responsável pelo tratamento). A app não envia nome de consumidor sem NIF.
- **Anonimização do paciente.** Remove nome e contactos projetados; **mantém** o registo fiscal (número, ATCUD, data, totais e NIF se foi pedido) durante 10 anos. Os payloads de tentativas sem emissão são reduzidos ao hash 30 dias depois do fecho do documento lógico.
- **Exportação RGPD.** Inclui os documentos fiscais ligados ao paciente.
- **Logs, métricas e erros.** Nunca NIF, payloads, tokens ou links de PDF.
- **Acordo de tratamento.** Atualizar o contrato com o cliente (art. 28.º, alojamento na UE, Moloni como fornecedor do cliente, notificação de violação).

## Autorização

- Licença `Invoicing` na API e no frontend; sem licença, 403 `ModuleNotLicensed`.
- **`Invoicing.Manage` (só o líder):** ligar e desligar, configuração fiscal da organização, séries.
- **`Invoicing.Resolve` (líder e Admin do gabinete, só no seu gabinete):** resolução manual, anulação de documentos.
- **`Invoicing.Read` (Admin e Receção do gabinete):** estado e PDF dos documentos do gabinete; acessos ao PDF auditados.
- Profissionais bloqueados por omissão (`EmployeeAccessFilter`); cada ação tem política própria no backend.
- Consultas filtram explicitamente por organização e gabinete; documento de outro gabinete devolve 404.

## API prevista

| Rota | Uso |
| --- | --- |
| `GET /api/invoicing/connection` | Estado da ligação (sem tokens). |
| `POST /api/invoicing/connection/authorize` | Cria o `state` e devolve o URL da Moloni. |
| `POST /api/invoicing/connection/complete` | Recebe `code` e `state` da rota Angular. |
| `DELETE /api/invoicing/connection` | Desliga (`If-Match`). |
| `GET/PUT /api/invoicing/settings` | Séries, pagamentos, consumidor final (`If-Match`). |
| `GET/PUT /api/invoicing/fiscal-classes/{articles\|services}/{id}` | Classe fiscal e mapeamento. |
| `GET /api/invoicing/documents?date=&status=` | Lista do gabinete. |
| `GET /api/invoicing/documents/{id}/pdf` | PDF descarregado pela API (`no-store`). |
| `POST /api/invoicing/documents/{id}/resolve` | Resolução manual (`If-Match`, motivo, `Idempotency-Key`). |

Códigos HTTP segundo o [contrato da API](API-TIPOS-E-CONSULTAS.md).

## Fases

| Fase | Conteúdo | Sem |
| --- | --- | --- |
| F1 | Módulo e licença; esquema, migration, gatilho e permissões mínimas do papel de execução da VPS sobre `invoicing` (`app-runtime-role.sql`), provadas com venda, recebimento e anulação nesse papel; documento, linhas, tentativas e eventos; planeamento nas transações de venda, recebimento e anulação; motor e reconciliação com fornecedor simulado; regressões de concorrência. | HTTP real, UI. |
| F2 | Classe fiscal de artigos e serviços, séries, pagamentos, comprador, validação de NIF, profissionais independentes, bloqueios. | Moloni real. |
| F3 | Adaptador Moloni (OAuth, tokens, rascunho, verificação, fecho, pesquisa, PDF) com servidor HTTP simulado e respostas gravadas; lista de saídas partilhada. | Contas reais. |
| F4 | UI: Configuração → Faturação, estados no POS, histórico, Agenda e Caixa, painel de resolução, talões sem linhas. | |
| F5 | Notas de crédito e anulações. | Reembolsos parciais. |
| F6 | Aceitação na conta demo da Moloni, depois piloto numa empresa de teste do primeiro cliente. | Documentos reais antes da aprovação do contabilista. |

## Testes obrigatórios

Dados fictícios e fornecedor simulado, exceto F6.

- **Duplicados.** Dois processadores na mesma intenção; repetição do pedido de venda; reinício entre o envio e a resposta; rascunho perdido seguido de pesquisa vazia (nova tentativa só nas condições previstas, nunca dois fechos); fecho perdido (reconcilia pelo ID); rascunho órfão que aparece tarde (apagado, nunca fechado); rascunho órfão fechado fora da app (`Review`).
- **Cerca e concessões.** Processador lento não sobrepõe resultado; concessão expirada durante o envio.
- **Conteúdo.** Rascunho editado na Moloni; arredondamentos com várias taxas, isenção `M07`, quantidades e cêntimos; documento atrasado para o dia seguinte com data da emissão.
- **Configuração.** Taxa 0 sem motivo, série ou pagamento em falta, empresa com NIF diferente, tokens caducados, licença retirada com pendentes.
- **Anulação.** Em cada estado da tabela, incluindo concorrente com o fecho.
- **Incerteza e revisões.** `Review` com fecho incerto que conclui tarde (nunca apagado nem substituído); «Corrigir e reemitir» com anulação recusada (sucessora só após nota de crédito); uma única sucessora por revisão.
- **Restauro.** Documento na Moloni posterior à cópia, sem intenção local, e repetição da mesma venda depois do restauro: fica em quarentena e `Review`, nunca emite.
- **Permissões.** Venda, recebimento, anulação e processador com o papel de execução da VPS.
- **Autorização.** Sem licença, sem capacidade, Admin a desligar a ligação, profissional, outro gabinete.
- **Privacidade.** Logs sem NIF, tokens, links ou corpos; payload sem notas; anonimização mantém o registo fiscal; PDF com `no-store`.
- **OAuth.** `state` repetido, caducado, de outro utilizador; renovação perdida; renovações concorrentes; ordem de bloqueios.

## Condições para ativar num cliente

1. Respostas da Moloni às perguntas 1 a 5 e 7, ou testes na conta demo que as resolvam, incluindo resposta perdida, fecho concorrente e rascunho tardio.
2. Contabilista do cliente valida classes fiscais, tipo de documento, série e tratamento de packs.
3. Fases F1 a F5 com gate integral aprovado.
4. Aceitação F6 na conta demo: FR, nota de crédito, reconciliação após timeout simulado, PDF, consumidor final abaixo, no limite e acima de 1 000 €.
5. Acordo de tratamento atualizado e contingência explicada ao cliente.

## Perguntas para a Moloni

1. Há chave de idempotência ou consulta do resultado de um pedido para `insert`, fecho, anulação e notas de crédito?
2. `your_reference` é pesquisável por valor exato, incluindo rascunhos? Limites de tamanho e caracteres? É único?
3. Depois de uma resposta perdida, quanto tempo pode o pedido ainda concluir e quando fica visível? Que erros garantem que nada foi gravado?
4. **Um rascunho (`status=0`) recebe número, assinatura ou comunicação à AT?** Pode apagar-se sempre por API?
5. Fechar duas vezes o mesmo rascunho é seguro? O fecho é atómico quanto a numeração, stock e AT? `update` exige o documento completo?
6. `products[].price` é sem IVA? Precisão, arredondamento e se o modo é legível pela API.
7. Um Developer ID pode ter vários callbacks? `state`, PKCE e revogação? Quando deixa de valer o par de tokens anterior?
8. Como confirmar que uma série está comunicada à AT? Quando são atribuídos número e ATCUD?
9. Que leitura devolve `number`, `atcud` e `document_product_id` de uma FR? `creditNotes/insert` e `update` aceitam e preservam `associated_documents` e `products[].related_id` ao fechar um rascunho?
10. Em que anfitriões ficam os links de `getPDFLink` e quanto tempo valem? Há sandbox programável sem comunicação à AT? Limites de pedidos? Webhooks? Envio de documentos por email e PDF de talão térmico?
11. Regra exata para consumidor final a partir de 1 000 €.

## Perguntas para o contabilista

1. Que serviços de cada cliente são isentos (art. 9.º) e quais pagam IVA?
2. Ginásios: separação de serviços paramédicos e packs mistos.
3. Packs, sinais, taxas de falta e vales: tratamento de IVA e tipo de documento.
4. FR ou fatura + recibo para seguradoras, ADSE e empresas.
5. O talão atual da app é aceitável? Vale a pena pedir uma informação vinculativa à AT?
6. Uma série por gabinete ou por canal?
7. Procedimento e prova de reembolsos a consumidores.
8. Algum cliente no regime do art. 53.º (`M10`) ou nas regiões autónomas?
9. Que profissionais faturam em nome próprio?

## Decisões do utilizador

| ID | Decisão | Recomendação |
| --- | --- | --- |
| D1 | Quem liga a conta Moloni. | Só o líder, na app, com login na Moloni; o operador grava o Developer ID no Admin. |
| D2 | Talões com linhas e preços, com e sem o módulo. | Com o módulo, sem linhas em todos os percursos. Sem o módulo, perguntar ao contabilista se passam a comprovativo sem linhas. |
| D3 | Fecho de caixa com documentos por emitir. | Avisar, não bloquear. |
| D4 | Preço do módulo. | Por decidir; o cliente paga a sua assinatura Moloni (Flex, cerca de 11 €/mês sem IVA). |
| D5 | Nova tentativa automática após rascunho perdido. | Automática só depois de a Moloni confirmar a pergunta 4; até lá, manual pelo líder. |
