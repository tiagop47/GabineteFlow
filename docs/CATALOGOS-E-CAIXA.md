# Edição de fichas, tipos e Caixa

## Contrato operacional

As respostas de pacientes, serviços e profissionais incluem `version`. As atualizações exigem a versão obtida na leitura. Uma versão desatualizada devolve 409 (ou 412 se outra gravação ocorrer durante a atualização). Todas as operações são limitadas ao gabinete da sessão e auditadas na mesma gravação.

| Operação | Endpoint | Corpo |
| --- | --- | --- |
| Editar paciente | `PUT /api/patients/{id}` | `name`, `email`, `phone`, `taxNumber`, `version` |
| Editar serviço (Admin) | `PUT /api/services/{id}` | `name`, `durationMinutes`, `price`, `typeId`, `version` |
| Editar profissional (Admin) | `PUT /api/practitioners/{id}` | `name`, `typeId`, `version` |
| Consultar tipos | `GET /api/catalog-types` | — |
| Criar tipo (Admin) | `POST /api/catalog-types` | `kind`: `Service` ou `Practitioner`, `name` |
| Renomear tipo (Admin) | `PUT /api/catalog-types/{id}` | `name`, `version` |

As criações de serviços e profissionais aceitam `typeId` opcional. A API rejeita tipos de outro gabinete ou de outro catálogo. A edição do paciente atualiza apenas a ficha local; não altera clientes XD. As marcações existentes conservam o nome/preço do serviço guardados na marcação.

Aplicar a migration `EditableCatalogs` antes de executar a nova API. Em desenvolvimento com inicialização automática, a aplicação aplica as migrations ao arrancar. Em instalações com inicialização desativada, usar o procedimento habitual de migração da API (`--migrate`).

## Caixa

A consulta de movimentos ordena as entidades antes da projeção para o DTO, permitindo a tradução pelo EF/Npgsql. O ecrã carrega primeiro o resumo local. A consulta XD só começa ao abrir o separador de comparação, sem impedir o acesso aos movimentos em caso de falha. Respostas de datas anteriores não substituem o dia selecionado.

Uma falha de leitura XD é comunicada como indisponibilidade; não é convertida em zero faturado. A compatibilidade e a semântica da consulta documental existente ainda precisam de validação contra a versão XD instalada (tipos de documento, anulações, notas de crédito e pagamentos repartidos).

## Abertura de caixa

O saldo da gaveta é calculado por dia: fundo de maneio + entradas em numerário − saídas − levantamentos. Para o saldo passar de um dia para o outro, a Caixa pede a abertura do dia e sugere o valor contado no último fecho não reaberto. A receção confirma ou corrige, e a diferença fica guardada e visível. Só há uma abertura por gabinete e dia. Um fundo registado à mão conta como abertura, para não ser somado duas vezes. Com o dia já fechado, não se abre. A abertura não é obrigatória: vender e registar movimentos nunca dependem dela.

## Evolução pedida: colaboradores, faturação e relatórios XD

Aguarda identificação do produto/versão e contrato API/SDK suportado. Não foram implementados endpoints de faturação fictícios nem escritas nas tabelas fiscais.

- Importação de colaboradores: consultar o catálogo real, permitir selecionar ou associar a um profissional existente e preservar uma referência única por ligação XD e identificador externo. Repetir a importação não deve duplicar profissionais nem criar contas de acesso.
- Emissão: usar a API/SDK suportada, mapear serviço/artigo, cliente, impostos e série; guardar uma chave de idempotência e a referência devolvida pelo XD. Em caso de timeout, consultar o estado antes de repetir a emissão.
- Relatórios: distinguir faturado, recebido, anulado e creditado; cruzar documentos e pagamentos por referências estáveis. A diferença entre dois totais diários, por si só, não identifica documentos por faturar.
- Multiestabelecimento: resolver a ligação XD autorizada de cada estabelecimento; a ligação global continua desativada no modo multi-tenant.

## Verificação

`EditableCatalogTests` exercita HTTP, autenticação, CSRF, migrations e PostgreSQL numa base isolada: persistência de edição, versões desatualizadas, permissões, isolamento entre gabinetes, validação de tipos e resumo da Caixa. Os testes do ecrã verificam falha de reconciliação e respostas fora de ordem. Os testes do adaptador verificam que configuração ausente/inválida não produz totais vazios de sucesso.
