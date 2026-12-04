# Faturação certificada (módulo `Invoicing`, Moloni)

Contrato aprovado como plano em 04/12/2026. A GabineteFlow **não** é software de faturação certificado e não passa a ser. Com o módulo `Invoicing`, a app prepara documentos e pede a sua emissão ao software certificado da empresa cliente através da API do fornecedor. O primeiro fornecedor é a Moloni. A empresa cliente é o emitente e responde pelo conteúdo, pelas taxas, pelas isenções e pelo NIF (DL 28/2019, art. 5.º, n.º 1).

Sem o módulo, nada muda: o POS regista vendas e a fatura é emitida à parte (XD ou Portal das Finanças), como descrito em [Artigos e vendas](ARTIGOS-E-VENDAS.md).

## Princípios invioláveis

1. **Nunca duplicar um documento fiscal.** Um resultado desconhecido nunca autoriza uma segunda emissão automática. Uma pesquisa vazia na Moloni também não.
2. **Um evento de negócio, uma intenção fiscal.** Cada venda, recebimento ou anulação dá origem, no máximo, a uma intenção por ação fiscal, garantida por índice único.
3. **Nenhuma chamada externa dentro de uma transação ou bloqueio de negócio.** A intenção grava-se na mesma transação da venda; a chamada à Moloni acontece depois, num processo próprio.
4. **O documento entregue ao cliente é o da Moloni.** Com o módulo ativo, a app não entrega ao cliente um talão discriminado próprio (ver [Talões e documentos ao cliente](#talões-e-documentos-ao-cliente)).
5. **Dados mínimos.** Para a Moloni vão só a designação aprovada do serviço ou produto, quantidades, preços, impostos, pagamentos e NIF quando pedido. Nunca observações, notas, diagnósticos ou outro texto clínico.
6. **Falha fechada.** Configuração incompleta, ligação inválida ou empresa Moloni diferente bloqueiam a emissão e ficam visíveis. Não se recorre a outra conta, série ou empresa.
7. **Fornecedor substituível.** O domínio fala com `IFiscalDocumentProvider`. A Moloni é um adaptador; InvoiceXpress ou Vendus podem vir depois sem mudar o motor.

## Módulo comercial

- Código `Invoicing` em `ModuleCatalog`, dependência `Core`. Licença da organização, como os restantes módulos ([Módulos](MODULOS.md)).
- Assembly próprio `GabineteFlow.Invoicing`, composto como `GabineteFlow.Communications` (`AddInvoicing`/`UseInvoicing`). Esquema PostgreSQL próprio `invoicing`.
- Planeamento e processamento verificam a licença. Sem licença, as intenções já existentes ficam como estão e o processador não as envia.
- **Um emitente por instalação.** Com `Invoicing` ativo, a app passa a ser o canal de emissão das vendas e recebimentos que regista. A empresa deixa de emitir manualmente na Moloni ou no XD esses mesmos documentos. A reconciliação com o XD (`ReconcileWithXdAsync`) deixa de comparar com faturas XD para estes documentos. A ativação exige confirmação explícita no Admin.

## Enquadramento fiscal resumido

Fonte: investigação de 04/12/2026 com leitura das versões consolidadas da AT. Confirmar com o contabilista de cada cliente antes da ativação.

| Tema | Regra a aplicar |
| --- | --- |
| Tipo de documento | **Fatura-recibo (FR)** quando o cliente paga no ato (POS ou consulta). Fatura simplificada só até 100 € em serviços (CIVA art. 40.º); não é usada na primeira versão. Fatura + recibo fica para pagamentos a crédito (seguradoras, empresas). |
| Prazo | Até ao 5.º dia útil após o serviço. **Pagamentos antecipados (packs, sinais) faturam-se no próprio dia** (CIVA art. 36.º, n.º 1, c)). |
| NIF | Consumidor: só se o pedir. Empresa: nome, morada e NIF obrigatórios. Validar o dígito de controlo antes de enviar. Um NIF errado obriga a anular e reemitir, não a nota de crédito. |
| IVA | Taxa e **motivo de isenção** por linha. Atos de saúde de profissionais habilitados com finalidade terapêutica: isento (art. 9.º, `M07`). Estética sem finalidade terapêutica e ginásios: taxa normal (23 % no continente; 22 % Madeira, 16 % Açores). Serviços paramédicos em ginásios faturam-se à parte. |
| Correções | **Nota de crédito** quando muda o valor ou o IVA (reembolso, desconto). **Anulação** quando a venda nunca existiu (duplicado) ou há erro formal (NIF, designação). |
| Comunicação à AT | Feita pela Moloni (séries comunicadas, ATCUD, QR, SAF-T até dia 5). |
| Indisponibilidade | A lei prevê impressos tipográficos autorizados, depois registados no software certificado. O talão da app não os substitui. |
| Conservação | 10 anos (DL 28/2019, art. 19.º). |
| Coima | 1 500 € a 18 750 € por usar software não certificado (RGIT art. 128.º). |

## Ligação à Moloni

**Sem password guardada.** A ligação usa OAuth 2.0 (`authorization_code`). A pessoa autentica-se no site da Moloni; a app recebe e guarda apenas tokens.

- **Credenciais de programador.** Cada instalação usa um *Developer ID* e *Client Secret* próprios (gratuitos), porque a Moloni documenta um único callback por Developer ID. O operador grava-os no Admin, cifrados com `IntegrationSecretProtection` (prefixo `gf:moloni:v1:`, organização como dados autenticados adicionais). `IntegrationProvider` ganha o valor `Moloni`.
- **Quem liga.** O líder, na app (Configuração → Faturação), com a licença e a capacidade `Invoicing.Manage`. Clica «Ligar à Moloni», autentica-se na Moloni e escolhe a empresa.
- **Callback público.** `https://<hostname do cliente>/integrations/moloni/callback`, fora de `/api` (como os webhooks da Resend), com limite de pedidos. O `state` é aleatório, assinado, de uso único, expira em 10 minutos e fica ligado ao utilizador, à organização e à sessão. O Admin, só em loopback, nunca recebe o callback.
- **Empresa Moloni.** Depois da autorização, `companies/getAll` lista as empresas acessíveis. Só se aceita a empresa cujo NIF é igual a `Organization.VatNumber`. O `company_id` fica fixo na ligação e em cada intenção. Mudar de empresa exige desligar e voltar a ligar, com auditoria.
- **Tokens.** O access token dura 1 h e o refresh token 14 dias; cada renovação devolve um par novo. A API renova no processador, um pedido de cada vez por ligação (bloqueio `invoicing-token:{connectionId}`), e grava o par novo numa única escrita. Renova-se pelo menos uma vez por dia, mesmo sem vendas, para o refresh token nunca caducar. Se a renovação falhar ou a resposta se perder, a ligação passa a «Requer nova autorização», a emissão fica em pausa e o líder vê o aviso.
- **Desligar.** Apaga os tokens, mantém o histórico de documentos e para a emissão. As intenções por emitir ficam em pausa, visíveis.
- **Segredos fora de logs.** Os tokens viajam na query string: os registos HTTP removem a query e o corpo. Links de PDF não se registam.

## Configuração fiscal

Tudo por organização, com versões (`If-Match`) e auditoria. A emissão fica bloqueada (`Blocked`) enquanto faltar algum item obrigatório; o ecrã diz qual.

| Item | Origem e regra |
| --- | --- |
| Série por gabinete | `documentSets/getAll`. Cada gabinete escolhe uma série. A primeira emissão confirma que a série está comunicada à AT; se a Moloni recusar, a intenção fica `Blocked` com o código. |
| Métodos de pagamento | Mapeamento explícito de `PaymentMethod` (numerário, cartão, MB WAY, transferência, outro) para `payment_method_id`. Sem mapeamento, não se emite. |
| Consumidor final | `customer_id` do cliente `999999990` resolvido e verificado na empresa ligada. |
| Classe fiscal do artigo | Cada artigo vendável tem taxa **e** motivo de isenção quando a taxa é 0. A taxa 0 sem motivo bloqueia a venda com faturação ativa. A app não decide se um ato é terapêutico: o líder classifica, com o apoio do contabilista. |
| Artigo na Moloni | Criado ou associado por referência estável `GF-{código do artigo}` (`products/getByReference` exato, depois `products/insert`). Guarda-se o `product_id`. Artigos do XD continuam só de leitura no catálogo, mas podem ter mapeamento fiscal próprio. |
| Região de IVA | Taxas lidas de `taxes/getAll` da empresa. Não se fixam 23/22/16 no código. |

## Eventos que geram documentos

| Evento na app | Documento | Notas |
| --- | --- | --- |
| Venda no POS | FR | Inclui venda de packs (pagamento antecipado, prazo no próprio dia). |
| Recebimento de consulta (`CashMovement` Income com `AppointmentId`) | FR | Designação do serviço da consulta. |
| `settle-free` (preço 0) | Nenhum | Nada a faturar. |
| `settle-pack` (consumo de sessão) | Nenhum | Já faturado na compra do pack. |
| Anulação de venda já emitida | Nota de crédito ligada à FR | Total. Reembolsos parciais ficam para uma fase seguinte. |
| Anulação de venda cuja FR ainda não foi emitida | Nenhum | A intenção passa a `Cancelled` se ainda não foi enviada; se estiver em curso ou desconhecida, aguarda reconciliação. |
| Duplicado comprovado | Anulação (`documentCancel`) | Só por ação manual de `Invoicing.Manage`, com motivo. |
| Movimento manual de caixa | Nenhum | Não é venda. |

Uma venda com valor total 0 não gera documento. Taxas de falta, sinais e vales: fora da primeira versão até o contabilista confirmar o tratamento.

## Modelo de dados (`invoicing`)

`FiscalDocument` (um por ação fiscal; nunca apagado):

- **Âmbito:** `Id`, `OrganizationId`, `ClinicId`, `SourceType` (`Sale`, `CashMovement`), `SourceId`, `Action` (`Issue`, `Credit`, `Cancel`), `RelatedDocumentId` (para nota de crédito ou anulação).
- **Unicidade:** índice único `(OrganizationId, SourceType, SourceId, Action)`.
- **Fixado na criação:** `ConnectionId`, `ProviderCompanyId`, `DocumentSetId`, `DocumentType`, `Reference` (opaca, ex.: `GF-7K2M9Q4T`, sem dados pessoais), payload mínimo (`jsonb`) e o seu hash, datas do facto e do pagamento (separadas da `CashDate`).
- **Comprador:** NIF (só se pedido), nome e morada só para empresas. Nunca o nome de um consumidor.
- **Estado:** `Status`, `Version`, `ClaimedAt`, `NextAttemptAt`, `AttemptCount`, `SendStartedAt`, `LastErrorCode` (código, nunca texto do fornecedor).
- **Resultado:** `ProviderDocumentId`, `Number`, `Atcud`, totais devolvidos (bruto, IVA, líquido), `IssuedAt`.

`FiscalDocumentEvent`: histórico imutável de transições (estado anterior, estado novo, código, ator ou processo, data). Entra na lista de entidades protegidas de `ProtectHistory`.

Nenhuma destas tabelas entra em `DataRetentionService` ou noutras purgas. A conservação é de 10 anos.

## Estados e motor de emissão

```text
Pending ──claim──▶ Drafting ──ok──▶ Drafted ──verify ok──▶ Closing ──ok──▶ Issued
   │                   │                  │                      │
   │                   └─timeout/perda─▶ DraftUnknown            └─timeout/perda─▶ CloseUnknown
   │                   └─recusa comprovada─▶ Failed              └─recusa─▶ Review
   │                                      └─verify diferente─▶ Review
   └─config em falta─▶ Blocked ──config corrigida─▶ Pending
Pending (não enviado) ──anulação da venda──▶ Cancelled
```

**Emissão em rascunho e fecho**, como recomendado pela investigação da API:

1. **Planear.** A intenção (`Pending`) grava-se na mesma transação da venda ou do recebimento, junto com a auditoria. Uma repetição com a mesma `Idempotency-Key` devolve a venda original e não cria nova intenção (índice único).
2. **Reclamar.** Um processador por instalação reclama uma linha com `FOR UPDATE SKIP LOCKED` e um bloqueio por empresa Moloni (`invoicing-company:{companyId}`), para que só haja uma escrita de cada vez por empresa. Antes do pedido externo, grava `Drafting` e `SendStartedAt` numa transação própria.
3. **Rascunho.** `invoiceReceipts/insert` com `status=0` e `your_reference = Reference`. Com `document_id` devolvido: `Drafted`. Erro de validação documentado (HTTP 400 com códigos de campo): `Failed`, com o código; nada foi criado. Timeout, resposta perdida, erro 5xx ou falha do processo depois de `Drafting`: `DraftUnknown`.
4. **Verificar.** Ler o rascunho por `document_id` e comparar cliente, linhas, impostos, pagamentos e totais com o payload fixado. Diferença (por exemplo, alguém editou o rascunho na Moloni ou o arredondamento não bate): `Review`, sem fechar.
5. **Fechar.** `invoiceReceipts/update` com `status=1` para esse `document_id`. Sucesso: ler número e ATCUD e gravar `Issued`. Timeout ou resposta perdida: `CloseUnknown`.
6. **Gravar com cerca.** Toda a gravação do resultado é condicional ao estado e à reclamação lidos (`ExecuteUpdate ... WHERE Status = @esperado AND ClaimedAt = @reclamado`). Um processador que perdeu a linha não sobrepõe o resultado de outro.

**Reconciliação** (nunca reenvia):

- `CloseUnknown`: `getOne` pelo `document_id`. `status=1` com conteúdo igual: `Issued`. `status=0`: mantém e volta a verificar mais tarde (o pedido ainda pode concluir); após 30 minutos sem mudança, pode voltar a fechar o mesmo `document_id`, porque fechar um rascunho conhecido não cria outro documento (a confirmar com a Moloni). Outro estado ou conteúdo diferente: `Review`.
- `DraftUnknown`: pesquisar `getAll` por `your_reference` na empresa e série fixadas, comparar a referência exatamente na app e verificar o conteúdo. Um único candidato igual: adota o `document_id` e segue para verificar e fechar. Vários candidatos ou conteúdo diferente: `Review`. **Nenhum candidato: continua `DraftUnknown`.** Repete com intervalos crescentes (5, 15, 60 minutos, depois de hora a hora).
- **Resolução manual** (`Invoicing.Manage`, com motivo e auditoria), só para `DraftUnknown`, `Review` e `Failed`:
  - «Associar documento existente»: indica o número da Moloni; a app lê-o e verifica-o antes de aceitar.
  - «Confirmo que não existe na Moloni, emitir de novo»: só ao fim de pelo menos 30 minutos desde o último envio, depois de nova pesquisa vazia, e cria uma nova tentativa com nova referência ligada à anterior.
  - «Emitido fora da app»: regista número e motivo, sem chamada.
- **Arranque e restauro.** Ao arrancar, linhas em `Drafting` ou `Closing` passam a `DraftUnknown` ou `CloseUnknown`. Depois de restaurar uma cópia de segurança, a emissão arranca **em pausa** até o líder confirmar a reconciliação, porque a Moloni pode ter documentos posteriores à cópia.

**Transporte HTTP:** cliente nomeado, só `api.moloni.pt` em HTTPS (lista de permissões como em `ExternalHttpSafety`), sem redirecionamentos, timeout de 30 s, **sem políticas de repetição**. HTTP 429 ou 401 antes do envio: tentativa não feita, nova tentativa com espera crescente (1, 4, 16, 64 minutos) e limite. Os erros registam só tipo, código HTTP e código Moloni.

## Notas de crédito e anulações

- A anulação de uma venda com FR `Issued` cria, na mesma transação, a intenção `Credit` ligada à FR. A nota de crédito usa `associated_documents` com o `document_id` original e `products[].related_id` com o `document_product_id` de cada linha original (lido e guardado na emissão).
- Mesmo motor de rascunho, verificação, fecho e reconciliação.
- Se a FR ainda não estiver `Issued`, a intenção `Credit` espera (`Blocked` com motivo «Documento original por emitir»).
- A prova de reembolso (movimento de caixa da anulação) fica ligada à nota de crédito para a regularização do IVA (CIVA art. 78.º, n.º 5).
- `documentCancel` só por ação manual para duplicados comprovados ou erro formal, com motivo.

## Talões e documentos ao cliente

**Risco identificado em 04/12/2026, independente da Moloni:** o talão de venda atual (`shared/thermal-ticket.ts`) mostra cliente, linhas, preços, total e pagamento. Um documento assim, apresentado ao cliente para conferir o fornecimento, é «fiscalmente relevante» (DL 28/2019, art. 2.º, b)) e deveria sair de software certificado; a frase «não serve de fatura» não basta. Decisão pendente do utilizador e do contabilista (ver D2).

Com o módulo ativo:

- O cliente recebe o documento da Moloni: PDF por `documents/getPDFLink` (sem alterar o ficheiro) ou impressão desse PDF. O link não se guarda em logs nem se envia a terceiros.
- O talão térmico da app deixa de listar linhas e preços para o cliente. Mantém-se um **comprovativo interno** sem linhas, com o número do documento Moloni quando já existe, ou «Documento fiscal em emissão».
- Envio por email do PDF: pela própria Moloni, se a API o permitir (por confirmar), ou pelo módulo `Communications`, com consentimento e sem guardar o PDF.

## Caixa, fecho e avisos

- O POS, o histórico de vendas e o detalhe da consulta mostram o estado fiscal: «Emitido (FR 2026/123)», «Em emissão», «Por resolver», «Bloqueado».
- A Caixa mostra quantos documentos do dia estão por emitir ou por resolver. **O fecho de caixa avisa mas não bloqueia**: o fecho é sobre dinheiro e a emissão continua depois.
- Pagamentos antecipados sem FR no fim do dia, e qualquer intenção por resolver há mais de 24 h, geram um aviso visível ao líder. Após 3 dias úteis, o aviso fica em destaque (prazo legal de 5 dias úteis).
- O fecho mantém as datas de caixa (`CashDate`) separadas da data fiscal do documento.

## RGPD e privacidade

- **Base legal:** obrigação legal (RGPD art. 6.º, n.º 1, c)) para os dados fiscais mínimos.
- **Anonimização do paciente:** remove nome e contactos projetados, mas **mantém** o registo fiscal (número, ATCUD, data, totais e NIF, se foi pedido) durante os 10 anos. O payload enviado nunca tem o nome de um consumidor.
- **Exportação RGPD:** inclui os documentos fiscais ligados ao paciente (número, data, total).
- **Logs, métricas e erros:** nunca NIF, payloads, tokens ou links de PDF. Testes com texto livre e exceções encadeadas usam dados fictícios.
- **Acordo de tratamento:** atualizar o contrato com o cliente (subcontratante art. 28.º, alojamento na UE, Moloni como fornecedor do próprio cliente, notificação de violação).

## Autorização

- Licença `Invoicing` na API e no frontend. Sem licença: 403 `ModuleNotLicensed`.
- `Invoicing.Manage` (líder e Admin do gabinete): ligar e desligar, configuração fiscal, resolução manual, anulação de documentos.
- `Invoicing.Read` (Admin e Receção): ver estado e imprimir o documento Moloni.
- Profissionais bloqueados por omissão (`EmployeeAccessFilter`).
- Todas as consultas filtram explicitamente por organização e gabinete. Um documento de outro gabinete devolve 404.

## API prevista

| Rota | Uso |
| --- | --- |
| `GET /api/invoicing/connection` | Estado da ligação (sem tokens). |
| `POST /api/invoicing/connection/authorize` | Inicia OAuth e devolve o URL da Moloni. |
| `GET /integrations/moloni/callback` | Callback público (fora de `/api`). |
| `DELETE /api/invoicing/connection` | Desliga (`If-Match`). |
| `GET/PUT /api/invoicing/settings` | Séries, métodos de pagamento, consumidor final (`If-Match`). |
| `GET/PUT /api/invoicing/articles/{id}` | Classe fiscal e mapeamento do artigo. |
| `GET /api/invoicing/documents?date=&status=` | Lista do dia e pendentes. |
| `GET /api/invoicing/documents/{id}/pdf` | Pede o link de PDF à Moloni e redireciona sem o guardar. |
| `POST /api/invoicing/documents/{id}/resolve` | Resolução manual (`If-Match`, motivo, `Idempotency-Key`). |

Códigos HTTP segundo o [contrato da API](API-TIPOS-E-CONSULTAS.md): 409 para conflito de estado, 412 para versão obsoleta.

## Fases

| Fase | Conteúdo | Sem |
| --- | --- | --- |
| F1 | Módulo, esquema e migration; `FiscalDocument` e eventos; planeamento nas transações de venda, recebimento e anulação; motor de estados com fornecedor simulado; regressões de concorrência. | HTTP real, UI. |
| F2 | Configuração fiscal (classe fiscal dos artigos, séries, pagamentos) na API; validação de NIF; bloqueios. | Moloni real. |
| F3 | Adaptador Moloni (OAuth, tokens, insert/update/getOne/getAll, PDF) testado com respostas gravadas e servidor HTTP simulado. | Contas reais. |
| F4 | UI: Configuração → Faturação, estado no POS, histórico, consulta e Caixa, painel de resolução; talão interno sem linhas. | |
| F5 | Notas de crédito e anulação manual. | Reembolsos parciais. |
| F6 | Aceitação na conta demo da Moloni (após respostas do suporte), depois piloto numa empresa de teste do primeiro cliente. | Documentos reais antes da aprovação do contabilista. |

## Testes obrigatórios

Todos com dados fictícios e fornecedor simulado, exceto F6.

- **Duplicados:** dois processadores sobre a mesma intenção; repetição do pedido de venda com a mesma chave; reinício do processo entre `Drafting` e a resposta; timeout no rascunho seguido de pesquisa vazia (fica `DraftUnknown`, zero novos inserts); timeout no fecho (reconcilia por ID, sem novo rascunho).
- **Cerca:** um processador lento não sobrepõe o resultado gravado por outro.
- **Conteúdo:** rascunho alterado na Moloni vai para `Review`; arredondamentos com várias taxas, isenção `M07`, quantidades e cêntimos fracionários.
- **Configuração:** artigo com taxa 0 sem motivo, série ou método de pagamento em falta, empresa Moloni com NIF diferente, tokens caducados.
- **Anulação:** antes do envio (`Cancelled`), durante (espera), depois (nota de crédito), concorrente com a emissão.
- **Autorização:** sem licença, sem capacidade, profissional, outro gabinete, empresa de outra organização.
- **Privacidade:** logs sem NIF, tokens, links ou corpos; payload sem notas nem observações; anonimização mantém o registo fiscal.
- **OAuth:** `state` repetido, caducado, de outro utilizador; resposta de renovação perdida; renovações concorrentes.

## Condições para ativar num cliente

1. Respostas da Moloni às perguntas críticas (1 a 4 abaixo) ou testes na conta demo que as resolvam.
2. Contabilista do cliente valida a classe fiscal dos artigos, o tipo de documento e a série.
3. Fases F1 a F5 com gate integral aprovado.
4. Aceitação F6 na conta demo com FR, nota de crédito, reconciliação após timeout simulado e PDF.
5. Acordo de tratamento atualizado.
6. Procedimento de indisponibilidade (impressos autorizados) explicado ao cliente.

## Perguntas para a Moloni

1. Existe chave de idempotência ou consulta do resultado de um pedido para `insert`, fecho, anulação e notas de crédito?
2. `your_reference` é pesquisável por valor exato, incluindo rascunhos? Limites de tamanho e caracteres? É único?
3. Depois de uma resposta perdida, quanto tempo pode o pedido ainda concluir e quando fica visível? Que erros garantem que nada foi gravado?
4. Fechar duas vezes (`update` com `status=1`) o mesmo rascunho é seguro? Fechar é atómico quanto a numeração, stock e comunicação à AT?
5. `products[].price` é sem IVA? Precisão, modo de arredondamento e se é legível pela API.
6. Um Developer ID pode ter vários callbacks? Há suporte para `state`, PKCE e revogação? Quando deixa de valer o par de tokens anterior?
7. Como confirmar que uma série está comunicada à AT? Quando são atribuídos o número e o ATCUD?
8. Que leitura devolve `number`, `atcud` e `document_product_id` de uma FR?
9. Há sandbox programável sem comunicação à AT? Limites de pedidos? Webhooks?
10. A API permite enviar o documento por email ao cliente? E PDF em formato de talão térmico?

## Perguntas para o contabilista

1. Que serviços de cada cliente são isentos (art. 9.º) e quais pagam IVA?
2. Ginásios: como separar serviços paramédicos e packs mistos?
3. Packs, sinais, taxas de falta e vales: tratamento de IVA e tipo de documento.
4. FR ou fatura + recibo para seguradoras, ADSE e empresas.
5. O talão atual da app é aceitável? Vale a pena pedir uma informação vinculativa à AT?
6. Uma série por gabinete ou por canal?
7. Procedimento e prova de reembolsos a consumidores.
8. Algum cliente no regime do art. 53.º (`M10`) ou nas regiões autónomas?
9. Profissionais independentes que alugam sala faturam com o seu NIF?

## Decisões do utilizador

| ID | Decisão | Recomendação |
| --- | --- | --- |
| D1 | Quem liga a conta Moloni. | O líder na app, com login na Moloni; o operador só grava o Developer ID no Admin. |
| D2 | Talão atual com linhas e preços, com e sem o módulo. | Com o módulo, talão interno sem linhas. Sem o módulo, perguntar ao contabilista se deve passar a comprovativo sem linhas. |
| D3 | Fecho de caixa com documentos por emitir. | Avisar, não bloquear. |
| D4 | Preço do módulo. | Por decidir; o cliente paga a sua própria assinatura Moloni (Flex, cerca de 11 €/mês sem IVA). |
| D5 | Estratégia para documentos com resultado desconhecido. | Manual depois de 30 minutos, como descrito, até a Moloni confirmar idempotência. |
