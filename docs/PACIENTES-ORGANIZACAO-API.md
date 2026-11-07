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

### Alcance da anonimização

`POST /api/patients/{id}/anonymize` retira também nome, contacto, assunto, conteúdo e erro livre das mensagens ligadas às consultas ou aniversários desse paciente, em todos os gabinetes da empresa, na mesma transação da ficha e das preferências. Não procura por telefone/email: pessoas diferentes podem partilhar um contacto. Repetir o pedido de uma ficha já anonimizada remove cópias que tenham ficado de versões anteriores, sem voltar a identificá-la.

Estados de envio, datas, chaves de evento e identificadores do fornecedor são conservados para auditoria e reconciliação; um envio desconhecido não é apagado nem repetido. Mensagens pendentes sem tentativas ou reserva de créditos são canceladas; as restantes conservam o percurso de reconciliação/devolução, sem recuperar dados identificadores. No email, guarda-se apenas uma impressão HMAC por mensagem para validar o destinatário dos relatórios assinados, usando a chave estável `Communications:RecipientHashKey`. Sem essa chave, a remoção de mensagens de email é recusada e a transação não altera a ficha nem as preferências. O histórico de comunicações apresenta «Paciente anonimizado», sem contacto ou impressão HMAC.

Um planeamento atrasado não pode voltar a gravar contactos do paciente anonimizado e um worker antigo não pode repô-los ao guardar o resultado. Uma chamada já efetuada ao fornecedor não pode ser retirada pela anonimização. Notas clínicas/administrativas, documentos financeiros e arquivos de backup anteriores podem conter dados pessoais escritos livremente: não são reescritos nem apagados automaticamente. A conservação e eventual remoção desses elementos exige revisão autorizada; retirar os campos identificadores da ficha não garante anonimato de todo o histórico.

## Edição e tipos

Paciente: `PUT /api/patients/{id}` com nome, contactos, NIF, data opcional e versão. Serviços e profissionais têm PUT próprio com versão e `typeId` opcional. `GET /api/catalog-types`, POST e PUT por Admin gerem tipos Service/Practitioner; rejeitar tipos de outro gabinete/catálogo. Marcações existentes conservam o nome/preço registados.

## Migração e conservação

Uma base antiga sem correspondência de propriedade, com NIFs normalizados duplicados ou sobreposições incompatíveis exige revisão explícita. Não atribuir gabinete/empresa por suposição, fundir ou apagar. Uma ficha partilhada não volta automaticamente a um gabinete: recuperar de backup revisto quando necessário. Modelo operacional em [INSTALACAO-EMPRESA-UNICA.md](INSTALACAO-EMPRESA-UNICA.md).
