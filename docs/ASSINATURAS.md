# Assinaturas no tablet da receção

Contrato da v1 por implementar. Recolher assinatura eletrónica simples, desenhada no tablet, para **consentimento informado** e **consentimento RGPD/marketing**. CMD e Cartão de Cidadão ficam fora da v1.

## Percurso e invariantes

1. Na ficha, um funcionário autorizado confirma presencialmente a identidade do cliente, escolhe um documento publicado e identifica a testemunha da equipa. Para consentimento informado, o profissional com acesso clínico prepara o documento. A receção pode iniciar a recolha de um documento já preparado sem obter acesso ao seu conteúdo clínico.
2. O tablet entra em **modo assinatura**, bloqueado a um único cliente e a um único documento. A sessão isolada dá acesso apenas à versão renderizada e às ações de leitura e assinatura. O operador entrega o tablet depois de entrar neste modo.
3. O cliente lê o texto, escolhe as opções de consentimento aplicáveis, indica o nome e desenha a assinatura. Qualquer alteração às opções que integram o documento atualiza a versão renderizada antes da confirmação. O cliente confirma explicitamente o documento que viu.
4. O servidor valida a sessão, atividade, âmbito e integridade do documento. Guarda a assinatura, consome a sessão e regista a auditoria numa transação. Quando o documento altera consentimento promocional, a mesma transação grava as escolhas confirmadas pelo cliente, separadas por canal e sem opções pré-selecionadas. A receção testemunha a assinatura. A alteração é atribuída ao cliente.
5. Disponibilizar uma cópia exata e confirmar a gravação. Após conclusão, cancelamento ou expiração, o tablet fica no modo bloqueado sem apresentar dados da ficha. Sair exige PIN validado no servidor, com limite de tentativas, e um contexto de equipa autorizado.

O modo assinatura corre num contexto de browser isolado da sessão de equipa. A rota funciona com um segredo de uso único, curto, ligado ao pedido e armazenado apenas na forma de hash. O PIN permite sair do modo. A autenticação e as permissões próprias da equipa continuam obrigatórias para voltar à ficha. Atualizar a página, usar o histórico ou chamar diretamente a API deve manter o isolamento. Sessão, pedidos e cópias pessoais usam `Cache-Control: no-store`. O tablet permanece online e mantém o traço em memória apenas durante uma tentativa recuperável.

## Entidades e prova

| Entidade | Dados e regras |
| --- | --- |
| `DocumentTemplateVersion` | Empresa, tipo fechado da v1, revisão publicada e texto. Cada publicação cria uma versão imutável. |
| `SigningRequest` | Empresa, gabinete, cliente, versão e documento renderizado, funcionário que inicia, testemunha, prazo, hash do segredo e estado. Consulta associada quando aplicável. |
| `SignedDocument` | Identidade técnica do pedido, empresa, gabinete, cliente, texto exato e versão, documento renderizado, SHA-256 dos bytes apresentados para assinatura, traços, nome do signatário, data/hora UTC do servidor e ID do funcionário testemunha. |
| `DocumentRevocation` | Evento com referência à prova original, âmbito da revogação, ator autorizado e instante. Revogar o consentimento mantém a prova original e altera o seu estado efetivo por novo evento. |

O servidor renderiza o documento e calcula o hash. A submissão confirma o hash e a versão que o cliente viu. A prova fica imutável após assinatura durante a retenção aplicável. Publicar uma revisão, repetir uma submissão ou revogar preserva a prova original. O traço usa polilinhas com coordenadas normalizadas, contagem e tamanho limitados. Pressão, velocidade e inclinação ficam fora da recolha. Manter o teto HTTP global de 256 KiB e rejeitar vetores inválidos antes de gravar.

## API e autorização

Rotas previstas. Validar explicitamente empresa, gabinete e permissões atuais. Nas mutações com sessão, exigir CSRF. Entregar o segredo em contexto isolado e retirá-lo do URL visível. Todos os acessos aos documentos ficam auditados.

| Método e rota | Acesso e resposta |
| --- | --- |
| `POST /api/documents/signing-requests` | Líder ou profissional autorizado prepara o documento clínico. Líder ou receção prepara consentimento RGPD/marketing. A receção pode iniciar uma sessão clínica já preparada mediante autorização explícita. 201 com sessão limitada, sem conteúdo clínico na projeção da receção. |
| `GET /api/signing/session` | Sessão de assinatura válida para este pedido. 200 com o documento e ações permitidas. |
| `POST /api/signing/session/preview` | Mesma sessão. Recebe as opções do cliente e devolve a nova renderização e o respetivo hash (200), sem gravar consentimentos. |
| `POST /api/signing/session/sign` | Cliente na sessão isolada. 201 na primeira gravação. Repetição da mesma submissão confirma o mesmo resultado (200); submissão diferente após consumo devolve 409. |
| `POST /api/signing/session/unlock` | Percurso de saída no tablet, com PIN e validação no servidor. 204 ao desbloquear. O acesso à ficha requer sessão de equipa autorizada. |
| `GET /api/documents/{id}` | Líder ou profissional com acesso clínico autorizado para documento clínico. Líder para RGPD/marketing. O cliente recebe a própria cópia por percurso limitado. |
| `POST /api/documents/{id}/revocations` | Ator com legitimidade para a revogação e âmbito verificados. 201 para novo evento. Para consentimento promocional aplica-se o [contrato CRM](CRM.md#consentimento-sms-e-rgpd). |

Erros: 400 pedido, traço ou confirmação inválidos, 401 sessão/segredo necessário, 403 papel ou capacidade insuficiente ou PIN inválido, 404 documento ou pedido fora de âmbito, 409 conflito de estado ou versão/hash diferente, 410 sessão expirada do próprio pedido, 413 corpo acima do limite e 429 limite de frequência. O acesso de profissional a documentos clínicos exige autorização individual conforme o [contrato da ficha](PACIENTES-ORGANIZACAO-API.md). O papel de testemunha, por si só, não concede leitura.

## RGPD e cópia

- Incluir prova, documento e eventos na exportação RGPD autorizada. Disponibilizar a cópia correspondente aos bytes apresentados, com a prova da assinatura. Uma falha na entrega da cópia permite recuperá-la sem voltar a assinar.
- Na anonimização, cancelar sessões abertas e eliminar dados de documentos sem fundamento para conservação. A prova que precise de ser conservada por obrigação aplicável permanece íntegra, com acesso restrito e prazo documentado. A anonimização revoga preferências promocionais ativas.
- Proteger traços, nomes, documentos e cópias, incluindo em backups. Ficam fora de logs, auditoria técnica, URLs de pedido e caches. Auditoria guarda IDs técnicos, ação, ator e instante.

## Interface e regressões obrigatórias

- Ficha do cliente para preparar, iniciar e consultar conforme o papel. Vista isolada no tablet com documento, opções, «Assine na área abaixo», «Limpar» e «Confirmar assinatura». Mostrar erros recuperáveis e estado da cópia. Respeitar rotação, foco, teclado e alvos táteis.
- Provar que voltar atrás, atualizar, expirar, tentar sair com PIN incorreto ou chamar a API diretamente não expõe a sessão da equipa ou outra ficha. Cobrir acesso revogado, outro gabinete, profissional sem relação clínica, receção sem acesso clínico e segredo reutilizado.
- Submeter em paralelo e repetir após perda de rede. Verificar gravação única, hash contra os bytes apresentados, rejeição de traços inválidos/corpos em excesso, imutabilidade e evento separado de revogação. Forçar falha parcial e verificar rollback de prova, preferências e auditoria.
- Provar exportação, limpeza e retenção autorizada na anonimização, recuperação da cópia sem segunda assinatura e percurso completo no tablet em ambas as orientações.

## Questões em aberto

- **Validar com advogado e encarregado de proteção de dados.** Para cada ato clínico, verificar se a assinatura simples com testemunha basta, que identificação e texto são obrigatórios, como entregar cópia, que alternativas de assinatura assistida são admissíveis e que prazos e fundamentos permitem conservar ou eliminar a prova. Validar o tratamento dos traços, a capacidade para consentir, a representação e quem pode revogar cada tipo de documento.
- **Decisão de produto.** Licença própria ou inclusão em `Core`, gestão e validade do PIN e das sessões, formato, armazenamento e entrega da cópia, e percurso assistido após validação jurídica.
