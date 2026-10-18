# Organização é a empresa cliente

O Admin central lista empresas por razão social/NIF, com uma subscrição, limite de utilizadores e conjunto de módulos por empresa. Os gabinetes são espaços internos geridos pelo líder na aplicação operacional. Criar um gabinete nunca cria outra organização, contrato ou licença. O formulário central de empresa não gere nomes/fusos de gabinetes; o provisionamento inicial conserva um espaço Sede para acesso do líder.

`AssignModuleRequest` só aceita `Scope=Organization` e `EstablishmentId=null`; o domínio, o serviço e a persistência rejeitam outros âmbitos ativos. O resolver só concede módulos organizacionais, comuns a todos os gabinetes da empresa. Módulos não atribuem por si só acesso a dados: cada funcionário conserva as restrições do seu papel e os gabinetes a que foi associado. Não confundir licenciamento da empresa com autorização individual.

A migration OrganizationOnlyLicensing acrescenta a restrição na base de dados. Registos legados inativos mantêm-se para histórico. Se existirem licenças ativas por gabinete, a migration falha para revisão explícita; não amplia licenças nem apaga histórico. Os 14 módulos da base local auditada já eram organizacionais.

Arranque de desenvolvimento não cria empresas a partir de Clinics, não escolhe a primeira empresa como proprietária, não sobrescreve ClinicOrganizations, não atribui admin a todos os gabinetes e não inventa configuração de fornecedores verificada. Provisionamento e liderança são explícitos.

A primeira auditoria encontrou quatro empresas com um gabinete cada. Durante trabalho concorrente, uma rotina de arranque entretanto removida executou uma fusão na base local: o estado observado passou a uma empresa com quatro gabinetes e 520 pacientes. Esta correção não inferiu nem validou a correspondência comercial desses dados e não os voltou a mover. Backup do estado observado: `.local/backups/before-organization-licensing-20261018-155635.dump`. Foram restauradas e validadas três FKs de Appointments, sem transferir pacientes. Qualquer correção adicional de propriedade requer a correspondência explícita das empresas/gabinetes e análise do histórico; não juntar nem separar dados automaticamente.

O problema de aviso de suspensão foi separado: SubscriptionRestricted conserva 403/code e acrescenta reason (suspensa, expirada, cancelada, futura ou inexistente). Descoberta mantém gabinetes autorizados e assinala operational=false quando a subscrição não permite acesso; entradas automáticas só escolhem opções operacionais, e uma troca recusada conserva o contexto anterior.


Gestão de funcionários: a configuração organizacional apresenta «Criar e gerir funcionários» e ligação a horários, sem pedir uma lista redundante de perfis de agenda. A entrada é exclusiva do líder. Na base local, a liderança apontava ao nome de acesso `admin` em vez do ID real da conta; a associação inválida foi conservada inativa e corrigida com auditoria `Organization.LeaderIdentityCorrected`. Verificação HTTP local confirmou sessão Leader, capacidade Team.Manage e listagem da equipa com HTTP 200.

Validação desta correção: 156 testes Application, 65 Admin e 76 frontend passaram; lint dos ficheiros Settings e compilação/publicação Angular local concluídos. Nenhum SMS/email ou fornecedor externo foi chamado.
