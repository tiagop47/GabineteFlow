# Correções da revisão de 22/10/2026

## Contas partilhadas

`POST /api/team/members/{id}/reset-password` devolve 409 quando a identidade tem ligações a outra organização. A verificação inclui acessos e liderança, mesmo inativos, registos de colaborador e o gabinete de origem da conta. O âmbito alarga-se apenas para obter respostas booleanas; dados de outra empresa não são devolvidos ao líder.

Remover um colaborador continua a revogar os acessos e perfis da organização atual. Quando a identidade é partilhada, não altera a password, o bloqueio global ou o security stamp, preservando as sessões nas outras organizações. Para contas exclusivas, mantém-se o bloqueio global já existente. A recuperação de identidades partilhadas fica a cargo do titular ou do suporte da plataforma.

Os testes HTTP verificam a recusa de reposição, ausência de password temporária na resposta, conservação do hash/stamp, preservação de uma sessão já aberta e de um novo login na outra organização, e revogação efetiva do acesso local. Cobrem também liderança estrangeira sem acesso explícito, registo de colaborador estrangeiro sem acesso e acesso estrangeiro inativo.

## Anonimização

O paciente passa a ter o estado persistido `IsAnonymized`, exposto como `isAnonymized` na resposta HTTP. A anonimização remove as referências XD desse paciente em todos os gabinetes da organização, na mesma transação da atualização do paciente, preferências de comunicação e auditoria. Conserva marcações e registos clínicos. O detalhe da marcação não carrega referências externas nem chama o XD para um paciente anonimizado, mesmo que ainda encontre dados de uma versão anterior.

A edição de identificação de um paciente anonimizado devolve 400; a interface desativa «Editar paciente». A repetição da anonimização usa o estado explícito em vez de deduzir a operação pelo nome. Uma constraint impede contactos/NIF ou um estado ativo num paciente marcado como anonimizado.

Os testes verificam o percurso HTTP de paciente ligado ao XD antes e depois da anonimização, remoção de referências em dois gabinetes, preservação de referências de outro paciente e recusa de reidentificação. O XD é simulado nesses testes, sem acesso ao MariaDB real. Um teste unitário exige que o serviço nem sequer carregue a referência ou invoque a integração depois de anonimizar.

## Caixa e datas

O saldo físico esperado usa exclusivamente fundos, entradas, despesas e sangrias com `Method=Cash`. Os totais contabilísticos continuam a incluir os restantes métodos. Assim, uma despesa por cartão aumenta o total de despesas e não retira dinheiro da gaveta.

O parâmetro `date` do resumo/reconciliação aceita `yyyy-MM-dd`. Se omitido, é resolvido no fuso do gabinete. Uma data fornecida mas inválida devolve 400. A reconciliação usa a mesma data do resumo para consultar os totais XD; o fecho apresenta a data efetivamente resolvida. Os testes cobrem Lisboa no verão/inverno, um fuso a oeste de UTC, movimentos em todos os métodos não monetários e datas inválidas.

A coleção Postman inclui agora verificações de despesa por cartão sem alteração do saldo físico, recusa de data inválida, estado explícito de anonimização e recusa de edição após anonimizar.

## Migração e publicação

Aplicar `20261022135609_PatientAnonymization` pelo procedimento de atualização existente antes de iniciar esta versão. A migração reconhece pacientes antigos com o nome exato `Paciente anonimizado`, inativos e sem email/telefone/NIF, marca-os como anonimizados e remove as suas referências XD. Pacientes apenas inativos conservam as referências.

A eliminação das ligações identificativas é intencional e não é desfeita por um downgrade do esquema. O teste de migração parte da versão anterior e verifica a transformação e a preservação dos restantes dados.

Nesta tarefa, a migração é aplicada apenas em bases descartáveis de teste. Não foi publicada a aplicação nem atualizada a base de utilização.

## Resultados finais

- Suite .NET completa: **504 testes passaram** — 118 administrativos, 306 de aplicação e 80 de domínio. Um teste opcional de grande volume foi ignorado por exigir ativação explícita. Compilação sem avisos nem erros.
- Testes de regressão selecionados, incluindo HTTP/PostgreSQL e atualização da versão anterior do esquema: **134 passaram** antes da execução completa.
- Angular: **175 testes passaram**, em 36 ficheiros. Compilação de produção, ESLint, regras de interface, Prettier dos ficheiros alterados e CSharpier passaram.
- Coleção Postman contra API HTTPS real com PostgreSQL descartável: **224 pedidos e 894 asserções, sem falhas**, código de saída 0. O inventário estático contém 220 pedidos e representa 95/95 operações dos controllers; o executor faz também pedidos auxiliares. Resultados apenas locais em `.local/postman-1792677871931/`, sem publicação no Postman.
- Servidor de testes exclusivo em `127.0.0.1:55439`, sem utilizar o PostgreSQL de desenvolvimento na porta 55432. Os fornecedores externos ficaram desligados no anfitrião Postman. As verificações do XD usam a implementação simulada da fixture, não uma ligação real ao MariaDB.
- Não foram executados testes E2E de navegador, carga opcional ou publicação na VPS.

Evidência local das regressões: `.local/fixes-2026-10-22/results/regressions.trx`. Artefactos da suite completa: `.local/tests/9c303ce1cca646218d356565fd5d9bf9/`.
