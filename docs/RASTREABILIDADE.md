# Conservação de registos

Funcionários, contas, pacientes, gabinetes, consultas, caixa, registos clínicos e entidades comerciais não são eliminados pelos fluxos normais. Desativar, revogar ou suspender conserva os IDs e o histórico. SaveChanges síncrono e assíncrono rejeitam hard delete das entidades de negócio; auditoria apenas permite inserção.

A antiga ação de eliminar integração arquiva a ligação (`Status=Archived`) e mantém as associações. A resolução operacional ignora ligações arquivadas. O evento `Integration.Archived`, com ator e data, é gravado na mesma transação. Alterar uma integração arquivada é recusado. Reassociações auditam cada ligação anterior antes de substituir os mapeamentos correntes, sem copiar credenciais para auditoria.

Estas proteções são da aplicação/EF; SQL direto, ExecuteDelete, migrations e acessos administrativos à base de dados exigem controlos próprios. Não existe nesta alteração garantia de imutabilidade perante um administrador da base de dados nem política de conservação indefinida. Nenhuma purga automática de registos de negócio foi introduzida.
