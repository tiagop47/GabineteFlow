# Coesão e dados operacionais — 2026-10-19

## Regra de produto

Dados operacionais vêm da base de dados, da sessão autorizada ou de configuração explícita. Um valor desconhecido não se apresenta como zero, saldo real, autorização ou entrega confirmada. Estados e códigos de domínio, traduções da interface, regras GSM, nomes de rotas e defaults técnicos seguros continuam a ser contratos definidos no código; não são registos fictícios.

## Correções desta revisão

| Problema confirmado | Resultado |
|---|---|
| `SmsCreditsTotal` sempre igual a zero, sem total verificado | Campo nullable; devolve `null`. Saldo interno continua a vir da carteira na BD. Não existe consulta automática do saldo uSendit. |
| Quotas ausentes autorizavam 300/1000/2000/5000 unidades | As quatro quotas ficam a zero quando ausentes ou inválidas; organização e plataforma exigem limites explícitos. O bloqueio global de envios mantém-se. |
| Mensagens WhatsApp escritas no detalhe da consulta e na ficha do paciente | Removido conteúdo predefinido. Atalho partilhado abre apenas conversa manual, sem texto clínico no URL; modelos de SMS/email continuam no módulo e na BD. |
| Atalhos assumiam +351 para qualquer número com nove dígitos | Só números internacionais explícitos (+ ou 00) geram link WhatsApp. Telefone original continua disponível no link de chamada. |
| Catálogo online podia mostrar perfis órfãos que a agenda da organização já excluía | No modo organização usa `TeamPractitioners.Active`, tal como a agenda. Mantém a exigência adicional de horários explicitamente ativados. Standalone conserva a compatibilidade do catálogo anterior. |
| Informação da ficha dizia isolamento por gabinete | Texto corrigido para ficha da organização partilhada entre gabinetes autorizados. |
| Cores fixas e aliases de tokens inexistentes em equipa/gabinetes | Substituídos pelos tokens reais, incluindo bordas, superfícies e estados. `lint:ui`: 159 → 134, sem regressões; baseline destes ficheiros apertada. |
| URL da instalação e credenciais preenchidos no gerador/coleção Postman | Valores iniciais vazios no gerador e nos dois JSON; exige preencher destino e credenciais de teste. Descrição identifica operações com escrita e BD descartável. Não foi executada a coleção contra a instalação em uso. |

## Fontes de verdade e limites

- **Pessoas:** conta/equipa na organização; perfil de agenda ligado à pessoa e ao gabinete. Perfis antigos com consultas não são apagados.
- **Disponibilidade:** horários na BD; presets do editor são ações explícitas do utilizador, não horários reais automaticamente criados.
- **Comunicações:** templates, preferências, definições, carteira e histórico no módulo consolidado pelo Claude; aceite pelo fornecedor é diferente de entregue.
- **Constantes legítimas:** enums de estados, respetivas etiquetas PT-PT, limites dos protocolos e defaults de segurança. Não criar tabelas dinâmicas só para substituir estes contratos.
- **Objetos de teste:** exemplos e dados aleatórios continuam nos testes e na coleção de testes, onde são necessários. Não são catálogo de produção. A presença de dados de teste antigos na BD em uso não foi auditada ou eliminada nesta revisão.
- **Dívida visual:** ainda 134 ocorrências fora dos tokens em 18 pontos. Estão identificadas pelo lint; não se declara ausência absoluta de valores fixos em toda a solução.

## Evidência

- Build da solução: zero avisos/erros.
- Backend completo: Admin 111, Application 243, Domain 70 — **424 aprovados**, um skip opt-in de volume.
- Angular: **132 aprovados**.
- E2E: **3 aprovados**, API/BD descartáveis, incluindo marcação, reagendamento/cancelamento, marcação online e configuração do gabinete. BD eliminada pelo runner.
- ESLint dos TS alterados aprovado; `lint:ui` aprovado com a dívida acima.
- JSON Postman e sintaxe do gerador validados localmente, sem execução de pedidos.
- Frontend recompilado/publicado localmente após a limpeza dos tokens. Para aplicar alterações backend à instalação em uso é necessário recompilar/reiniciar a API; migrations do Claude continuam num processo de atualização separado.

Logs: `.local/cohesion-{build,backend-tests,angular,frontend-build,e2e,eslint,ui,publish}.log`. O E2E foi executado antes da última troca de cores por tokens; o build final inclui essa troca. Não houve chamadas uSendit/Mailgun, envio real ou alteração da BD de utilização.
