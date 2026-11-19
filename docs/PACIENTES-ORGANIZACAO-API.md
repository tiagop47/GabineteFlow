# Pacientes e histórico da empresa

`Patient.OrganizationId` identifica a única empresa instalada. A ficha é partilhada pelos gabinetes; a empresa é resolvida pelo servidor a partir do gabinete autorizado, nunca do corpo. Consultas, caixa, registos clínicos e referências XD conservam o gabinete de origem.

- `GET /api/patients`, `/api/patients/page`, `/api/patients/{id}`, PUT/POST mantêm o contrato de ficha da empresa. Os DTOs devolvem `organizationId`; versões/conflitos continuam obrigatórios.
- Nome/contactos e data de nascimento opcional são dados pessoais. A data local é usada sem XD; numa ficha ligada, a origem/data XD prevalece e não é editada como alternativa local.
- NIF opcional, normalizado e único por empresa quando preenchido. Não fundir fichas automaticamente; primeira ligação/sugestões XD conforme [XD-VALIDACAO.md](XD-VALIDACAO.md).
- Funcionários não recebem o catálogo global: a seleção e os percursos próprios têm projeções e autorização específicas. Recursos fora do âmbito devolvem 404.
- O mesmo paciente não pode ter consultas ativas sobrepostas entre gabinetes. As relações e validações de propriedade mantêm-se mesmo sem filtros globais/RLS.
- `GET /api/patients/{id}/appointments?page=1&pageSize=20` devolve histórico paginado com gabinete/nome e consulta, apenas nos gabinetes autorizados. Não usar a agenda operacional para agregar todos os gabinetes.
- Timeline clínica global exige acesso clínico adequado e agrega só os gabinetes autorizados. Não alargar permissões da receção/funcionário. Alterações conservam o gabinete de origem.
- Exportação RGPD inclui dados próprios, compras e estados de contactos XD. Anonimização remove identidade/contactos e vínculos identificadores, revoga preferências e impede reimportação através do registo de supressão XD. Preserva histórico operacional. Limites da supressão em [XD-VALIDACAO.md](XD-VALIDACAO.md#anonimização-e-exportação).

### Sessão da área do paciente

A «Área de cliente» está em `/marcar/:slug/conta`. O cliente introduz o email e confirma a entrada depois de abrir o link. O primeiro acesso cria uma conta Identity sem palavra-passe, com papel exclusivo `Patient` e âmbito do estabelecimento. Uma conta nova guarda um identificador derivado do email e da chave estável `Communications:RecipientHashKey`, que tem de ser preservada em backups e atualizações. A conta permite acompanhar os pedidos que enviou nessa sessão ou em sessões anteriores da mesma conta. A ficha interna permanece acessível apenas pelos percursos autorizados da equipa.

- `POST /api/patient-portal/session/{slug}/link` recebe `{ email }` com CSRF de `GET /api/auth/csrf`. O envio usa o Mailgun já configurado, os limites de entrega e a lista de destinatários autorizados. Há um intervalo de um minuto por endereço normalizado e estabelecimento. Cada link pode ser usado uma vez durante 15 minutos. Pedir outro, mesmo quando o envio falha, conserva os anteriores até ao consumo ou à expiração. A conta distingue maiúsculas e minúsculas antes do @ e ignora essa diferença no domínio. Contas da versão anterior conservam os dados, mas a nova sessão exige outra autenticação e não recebe automaticamente o histórico antigo de titularidade incerta. O 202 indica que o pedido foi aceite, sem comprovar entrega nem revelar se existe conta.
- O link é construído pelo servidor com a origem HTTPS configurada em `PatientPortal:PublicOrigin`. O segredo fica no fragmento da página e é retirado da barra de endereço. Visitar a página permite confirmar a entrada. Só `POST /api/patient-portal/session/{slug}/redeem`, com `{ token }` e CSRF, consome o segredo. A validação e criação da conta são atómicas. O link expira em 15 minutos e não pode ser usado noutro estabelecimento ou reaproveitado.
- `GET /api/patient-portal/session/{slug}` valida a sessão e devolve o CSRF dessa identidade. `POST /api/patient-portal/session/logout` exige esse token. O cookie próprio dura até oito horas. Em cada pedido autenticado validam-se o âmbito, a confirmação, o papel exclusivo, o bloqueio e o selo de segurança da conta.
- `GET /api/patient-portal/session/{slug}/requests?page=1` usa apenas a conta da sessão e o estabelecimento resolvido, revalida a licença e responde com `no-store`. Devolve `{ timeZone, items, hasMore }` em páginas de 30, ordenadas da data de marcação mais recente para a mais antiga. Cada item tem identificador, início, serviço, profissional e estado (`Pending`, `Accepted`, `Cancelled`, `Completed`, `NoShow`). Um pendente já expirado é apresentado como encerrado por cancelamento, mesmo antes de a limpeza o persistir. Contactos, notas, ficha e estados internos de pagamento ficam fora da resposta.
- `POST /api/patient-portal/session/{slug}/requests` exige a sessão do portal, o seu CSRF e `Idempotency-Key`. A propriedade é gravada na mesma transação do pedido e mantém-se na aprovação. Pedidos anónimos ou anteriores à ligação de propriedade só ficam no percurso da receção. Coincidências de email ou telefone não concedem acesso.

O portal agrupa no browser os pedidos das páginas já carregadas. «Próximas» apresenta os pendentes ou aceites com início atual ou futuro, do mais próximo ao mais distante. «Anteriores» apresenta os horários passados e os pedidos cancelados, concluídos ou marcados como falta, do mais recente ao mais antigo. O agrupamento usa os dados existentes do endpoint.

### Alcance da anonimização

`POST /api/patients/{id}/anonymize` retira também nome, contacto, assunto, conteúdo e erro livre das mensagens ligadas às consultas ou aniversários desse paciente e remove a ligação dos pedidos dessa ficha à conta do portal, em todos os gabinetes da empresa, na mesma transação da ficha e das preferências. Não procura por telefone/email: pessoas diferentes podem partilhar um contacto. Repetir o pedido de uma ficha já anonimizada remove cópias que tenham ficado de versões anteriores, sem voltar a identificá-la.

Estados de envio, datas, chaves de evento e identificadores do fornecedor são conservados para auditoria e reconciliação; um envio desconhecido não é apagado nem repetido. Mensagens pendentes sem tentativas ou reserva de créditos são canceladas; as restantes conservam o percurso de reconciliação/devolução, sem recuperar dados identificadores. No email, guarda-se apenas uma impressão HMAC por mensagem para validar o destinatário dos relatórios assinados, usando a chave estável `Communications:RecipientHashKey`. Sem essa chave, a remoção de mensagens de email é recusada e a transação não altera a ficha nem as preferências. O histórico de comunicações apresenta «Paciente anonimizado», sem contacto ou impressão HMAC.

Um planeamento atrasado não pode voltar a gravar contactos do paciente anonimizado e um worker antigo não pode repô-los ao guardar o resultado. Uma chamada já efetuada ao fornecedor não pode ser retirada pela anonimização. Notas clínicas/administrativas, documentos financeiros e arquivos de backup anteriores podem conter dados pessoais escritos livremente: não são reescritos nem apagados automaticamente. A conservação e eventual remoção desses elementos exige revisão autorizada; retirar os campos identificadores da ficha não garante anonimato de todo o histórico.

## Edição e tipos

Paciente: `PUT /api/patients/{id}` com nome, contactos, NIF, data opcional e versão. Serviços e profissionais têm PUT próprio com versão e `typeId` opcional. `GET /api/catalog-types`, POST e PUT por Admin gerem tipos Service/Practitioner; rejeitar tipos de outro gabinete/catálogo. Marcações existentes conservam o nome/preço registados.

## Migração e conservação

Uma base antiga sem correspondência de propriedade, com NIFs normalizados duplicados ou sobreposições incompatíveis exige revisão explícita. Não atribuir gabinete/empresa por suposição, fundir ou apagar. Uma ficha partilhada não volta automaticamente a um gabinete: recuperar de backup revisto quando necessário. Modelo operacional em [INSTALACAO-EMPRESA-UNICA.md](INSTALACAO-EMPRESA-UNICA.md).
