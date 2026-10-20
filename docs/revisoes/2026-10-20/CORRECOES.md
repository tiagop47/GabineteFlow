# Correções das cinco falhas — 20/10/2026

## Contrato implementado

### Acesso clínico

Uma marcação só estabelece uma relação de cuidados consultável pelo profissional quando `clinicalAccessAuthorized=true`, não está cancelada e não aguarda aprovação online. Mantêm-se o gabinete autorizado, o perfil profissional ativo e a filtragem das notas confidenciais dos colegas.

Marcações criadas pela receção/administração recebem essa autorização na mesma transação, com auditoria. Pedidos públicos só a recebem após aprovação pela receção/administração. Criar, confirmar, concluir ou reagendar a própria marcação não concede autorização. Enviar o campo no corpo da criação também não a concede.

`POST /api/appointments/{id}/authorize-clinical-access` exige Admin ou Reception, CSRF e `If-Match` com o ETag atual. Atualiza a versão e regista `Appointment.ClinicalAccessAuthorized` na mesma transação. Profissionais recebem 403; versões antigas recebem 412. Marcações canceladas ou pendentes não podem ser autorizadas. A interface disponibiliza o botão no detalhe da marcação aos operadores autorizados.

### Caixa

Tipos de movimento e meios de pagamento desconhecidos, incluindo valores omitidos que resultem em zero, são recusados pelo domínio com 400. Constraints PostgreSQL recusam valores inválidos mesmo quando se contorna a aplicação. Valores numéricos correspondentes a enums definidos continuam compatíveis com o contrato existente.

O fluxo existente suporta **um recebimento integral por consulta**. Uma receita associada à consulta deve ter exatamente o preço previsto; valores inferiores ou superiores devolvem 400 antes de alterar `PaymentRecorded`, criar movimento ou emitir auditoria de recebimento. O pagamento integral continua protegido por comparação e atualização atómica: duas cobranças concorrentes não são aceites. Um segundo recebimento integral devolve 409. A interface apresenta o montante integral como não editável.

Movimentos manuais sem consulta mantêm a validação normal do respetivo montante. Esta alteração não implementa pagamentos parciais, repartidos ou descontos sobre consultas já criadas.

### Agenda e relatórios

`GET /api/appointments` devolve o conjunto completo até 5.000 marcações. Acima desse limite responde 400 e pede um intervalo menor, sem devolver um subconjunto silencioso. O intervalo máximo mantém-se em 32 dias.

Os relatórios executam agregações SQL sobre todas as marcações elegíveis do intervalo, sem o limite da agenda. Totais e distribuições por profissional/serviço usam a mesma transação de leitura com isolamento Repeatable Read. Mantêm-se os filtros de organização, gabinete, intervalo e pedidos pendentes.

### Conferência de caixa

`Exato` exige diferenças zero em numerário, cartão e MBWay. `Quebra` e `Sobra` identificam diferenças apenas negativas ou apenas positivas. O novo estado `Divergente` identifica diferenças de sinais opostos, mesmo quando o total global é zero. A interface apresenta esses estados sem uma confirmação enganadora. São recusadas contagens negativas e excessivas.

## Migração e dados existentes

Aplicar `20261020173503_BusinessRuleGuards` pelo procedimento de atualização existente, antes de iniciar esta versão. Não foi aplicada à base de utilização nesta tarefa.

**Marcações antigas começam sem autorização clínica.** Não é seguro inferir a autorização a partir de uma marcação que podia ter sido criada pelo próprio interessado. A receção/administração deve rever a relação e usar «Autorizar acesso clínico» no detalhe de uma marcação não cancelada. Os administradores mantêm o acesso clínico previsto pelas suas permissões. Nenhuma nota ou recibo é apagado. O teste de atualização verifica esse comportamento sobre uma base com marcação e recibo existentes.

As novas constraints recusam a migração se já existirem enums financeiros inválidos. Antes de atualizar uma instalação que possa ter recebido pedidos inválidos, identificar essas linhas e reconciliá-las com a operação real:

```sql
SELECT "Id", "ClinicId", "Type", "Method", "Amount"
FROM "CashMovements"
WHERE "Type" NOT IN ('Income','Expense','Float','Withdrawal')
   OR "Method" NOT IN ('Cash','Card','MbWay','BankTransfer','Other');
```

Recebimentos parciais anteriormente registados também precisam de reconciliação; não são convertidos em pagamentos integrais fictícios pela migração:

```sql
SELECT a."Id", a."ClinicId", a."ExpectedPrice", SUM(m."Amount") AS "Received"
FROM "Appointments" a
JOIN "CashMovements" m ON m."ClinicId" = a."ClinicId" AND m."AppointmentId" = a."Id"
WHERE m."Type" = 'Income'
GROUP BY a."Id", a."ClinicId", a."ExpectedPrice"
HAVING SUM(m."Amount") <> a."ExpectedPrice";
```

## Verificação

As reproduções originais deram origem a testes permanentes em `BusinessRuleSecurityTests`, testes de domínio para enums financeiros e testes da interface para autorização, recebimento integral e classificação do fecho. Incluem 5.001 marcações reais em PostgreSQL, tentativa de autoautorização, versão antiga, cancelamento e escrita SQL com enums inválidos.

A coleção Postman foi atualizada com recusas de pagamentos parciais/enums inválidos e verificações de autorização clínica e fecho. A sua execução contra uma instalação real não faz parte desta verificação: a API foi exercitada por testes HTTP com PostgreSQL descartável.

Resultados finais:

- .NET: **475 testes passaram** — 118 administrativos, 281 de aplicação e 76 de domínio. Um teste opcional de grande volume foi ignorado, pois exige ativação explícita. O teste de 5.001 marcações desta correção foi executado.
- Interface: **161 testes passaram** em 35 ficheiros.
- Compilação Angular de produção, ESLint, regras de interface, Prettier dos ficheiros alterados, CSharpier e validação JSON da coleção Postman passaram.
- Foi necessário executar a suite .NET final com permissão de Event Log do Windows; a primeira execução no sandbox tinha bloqueado um teste por essa permissão. A execução final terminou sem falhas.
- A base descartável foi removida após os testes. Não foi feita publicação nem atualização da base de utilização.
