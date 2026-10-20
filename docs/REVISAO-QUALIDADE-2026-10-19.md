# Revisão de segurança e qualidade — 19/10/2026

**Estado posterior:** os dez pontos abaixo foram corrigidos no código. As alterações de contrato, a migration e a configuração necessária para publicação estão descritas em [Contratos e operação](CONTRATOS-REVISAO-2026-10-19.md). As observações originais são conservadas como registo da revisão; os testes indicados no fim desta versão inicial referem-se à análise anterior às correções.

Âmbito: revisão do código da API ASP.NET Core, persistência PostgreSQL/EF, interface Angular, painel administrativo e configuração de publicação. Não foram alteradas funcionalidades nem efetuados ataques à instalação em produção.

P1 = prioridade alta; P2 = prioridade média. A severidade considera o impacto possível, não a existência de exploração observada. Os problemas abaixo foram identificados por inspeção do código; os testes existentes executados são indicados no fim e não constituem reprodução individual de todos os problemas.

## 1. P1 — Healthcheck incompatível com a autorização da API

**Local:** [compose.yaml](../deploy/vps/compose.yaml#L75), [DependencyInjection.cs](../backend/src/GabineteFlow.Api/DependencyInjection.cs#L391).

O healthcheck envia um GET HTTP para `/health/ready`, sem cookie, e exige resposta 200. O endpoint exige a política `Admin`, que requer autenticação. Mesmo que a ligação HTTP passe pela configuração HTTPS, o pedido anónimo não satisfaz essa política. O proxy depende de `app: service_healthy`, pelo que uma instalação limpa pode ficar bloqueada antes de disponibilizar o site.

**Verificação proposta:** iniciar a stack numa instalação isolada e observar o estado de saúde da aplicação e a dependência do proxy.

**Correção:** disponibilizar um probe interno de prontidão com acesso limitado à rede interna, ou outro mecanismo de verificação que não dependa de uma sessão de utilizador. Manter a resposta sem detalhes sensíveis. Confirmar também o transporte HTTP usado pelo probe.

## 2. P1 — Edições clínicas podem sobrescrever alterações de outro utilizador

**Local:** [UpdateClinicalRecord.cs](../backend/src/GabineteFlow.Application/Dtos/UpdateClinicalRecord.cs#L5), [ClinicApplication.cs](../backend/src/GabineteFlow.Application/Services/ClinicApplication.cs#L879), [ClinicalRecordConfiguration.cs](../backend/src/GabineteFlow.Infrastructure/Configuration/ClinicalRecordConfiguration.cs#L8).

O pedido de atualização e a resposta clínica não transportam versão. A entidade clínica também não tem token de concorrência configurado. O servidor lê o registo e substitui os campos recebidos. Se duas pessoas abrirem a mesma nota, a segunda gravação pode apagar silenciosamente a primeira, incluindo diagnóstico, prescrição e confidencialidade.

**Verificação proposta:** abrir a mesma nota em duas sessões; guardar alterações distintas sequencialmente. A segunda deve receber conflito, mas o contrato atual não permite identificar que o formulário está desatualizado.

**Correção:** acrescentar versão ao contrato, configurar concorrência na persistência e exigir a versão lida no PUT, devolvendo conflito quando já mudou. Para recuperação de conteúdo clínico, considerar também histórico de revisões; o evento de auditoria atual não guarda o texto anterior.

## 3. P2 — Repetir uma marcação online não recupera o pedido já criado

**Local:** [OnlineBookingService.cs](../backend/src/GabineteFlow.Application/Services/OnlineBookingService.cs#L195), [AppointmentApplication.cs](../backend/src/GabineteFlow.Scheduling/Services/AppointmentApplication.cs#L68).

O pedido público verifica limites de pendentes e horários livres antes de chegar à recuperação pela chave de idempotência. Depois da primeira criação, o próprio pedido ocupa o horário. Repetir o mesmo corpo e chave, para um profissional específico, chega a `free.Count == 0` e devolve conflito, sem recuperar o comprovativo anterior. No modo de profissional indiferente, a seleção também pode mudar antes de chegar à chave por profissional.

O frontend conserva deliberadamente a chave quando a resposta se perde. Contudo, a API pode indicar que o horário ficou ocupado e a interface regressa à seleção, apesar de existir uma marcação criada. Isso incentiva um segundo pedido com outra chave e outro horário.

**Verificação proposta:** submeter um pedido válido e repetir exatamente o corpo e a chave, simulando perda da primeira resposta.

**Correção:** resolver a idempotência do pedido público antes das verificações de disponibilidade e dos limites mutáveis, com resultado e identidade do pedido estáveis.

## 4. P2 — Pedidos anónimos permitem ocupar a agenda com contactos inventados

**Local:** [OnlineBookingService.cs](../backend/src/GabineteFlow.Application/Services/OnlineBookingService.cs#L172), [AppointmentApplication.cs](../backend/src/GabineteFlow.Scheduling/Services/AppointmentApplication.cs#L90), [DependencyInjection.cs](../backend/src/GabineteFlow.Api/DependencyInjection.cs#L248).

Um pedido anónimo com telefone sintaticamente válido reserva imediatamente o horário. Não há verificação da posse do contacto nem prazo de expiração próprio para pedidos por aprovar. O limite de dois pendentes usa o telefone fornecido pelo visitante; variar números permite contorná-lo. O limite por IP e o honeypot reduzem o ritmo, mas não impedem este abuso. A receção precisa de cancelar os pedidos para libertar os horários.

**Impacto:** indisponibilidade artificial de vagas e criação de fichas não verificadas. O reaproveitamento automático de uma ficha existente por nome e telefone também pode associar pedidos falsos a um paciente real.

**Correção:** combinar verificação de contacto ou outra medida contra automação com expiração de reservas pendentes e limites adequados por gabinete. Tratar a associação automática a pacientes existentes como não verificada até confirmação.

## 5. P2 — A ficha esconde consultas além das primeiras 20

**Local:** [patient-detail.ts](../frontend/src/app/features/patients/patient-detail.ts#L112), [clinic-api.ts](../frontend/src/app/core/clinic-api.ts#L105), [patient-detail.html](../frontend/src/app/features/patients/patient-detail.html#L218).

O endpoint devolve um resultado paginado, mas a ficha chama sempre a primeira página de 20 elementos e conserva apenas `res.items`. Descarta o total e não apresenta navegação ou carregamento adicional. Um paciente com 21 ou mais consultas fica com histórico incompleto na interface, sem indicação de truncagem.

**Correção:** guardar os metadados de paginação e permitir consultar as páginas seguintes, apresentando o número de resultados. O teste de paginação da API não cobre a utilização desse contrato nesta página.

## 6. P2 — Limites do editor clínico divergem do servidor

**Local:** [clinical-record-editor.ts](../frontend/src/app/features/patients/clinical-record-editor.ts#L43), [ClinicalRecord.cs](../backend/src/GabineteFlow.Domain/Entities/ClinicalRecord.cs#L48).

O formulário aceita título até 200 caracteres e diagnóstico até 500; o domínio aceita apenas 150 e 250. As notas não têm limite no formulário, enquanto o servidor aceita 4000. Assim, um formulário considerado válido pode ser rejeitado ao guardar, depois de o utilizador escrever conteúdo extenso.

**Verificação proposta:** preencher um título de 151 caracteres, diagnóstico de 251 ou notas de 4001 e tentar guardar.

**Correção:** alinhar validadores e atributos HTML com os limites do domínio, com mensagens específicas por campo. Acrescentar uma verificação dos contratos para evitar novas divergências.

## 7. P2 — Pesquisa pública de vagas faz várias consultas por profissional

**Local:** [OnlineBookingService.cs](../backend/src/GabineteFlow.Application/Services/OnlineBookingService.cs#L144), [SlotRepository.cs](../backend/src/GabineteFlow.Infrastructure/Repositories/SlotRepository.cs#L29).

Sem filtro de profissional, o serviço percorre sequencialmente toda a equipa. Cada chamada de pesquisa volta a consultar profissional, duração do serviço, disponibilidade, associação ao funcionário e marcações ocupadas. O custo em consultas e latência cresce com a equipa; a submissão sem profissional escolhido repete um percurso semelhante. Sendo uma rota pública, vários visitantes multiplicam esse custo.

**Limite da conclusão:** o crescimento das consultas é visível no código; não foi medido um limiar de saturação em carga nesta revisão.

**Correção:** carregar em lote os dados comuns e as ocupações da equipa, calcular as vagas com esses dados e medir consultas/latência para equipas maiores. Não paralelizar operações sobre o mesmo DbContext.

## 8. P2 — Painel administrativo executa JavaScript remoto sem versão fixa

**Local:** [_Layout.cshtml](../backend/src/GabineteFlow.Admin.Api/Pages/Shared/_Layout.cshtml#L7), [AdminDependencyInjection.cs](../backend/src/GabineteFlow.Admin.Api/AdminDependencyInjection.cs#L283).

O painel carrega `https://cdn.tailwindcss.com` como script executável, sem versão fixa nem integridade, em todas as páginas que usam o layout. Esse script corre no contexto do painel. Um comprometimento do recurso externo permitiria executar operações com a sessão administrativa; uma indisponibilidade também afeta a apresentação. A CSP autoriza ainda scripts inline.

**Correção:** compilar e servir o CSS localmente, retirar o script remoto e restringir scripts inline com ficheiros locais ou nonces. Este é um risco de dependência externa; não foi observada uma intrusão ou vulnerabilidade no fornecedor.

## 9. P2 — Publicação por SSH desativa verificação da identidade do servidor

**Local:** [tests.yml](../.github/workflows/tests.yml#L214).

A ligação de publicação usa `StrictHostKeyChecking=no`, sem preparar uma chave conhecida. Num runner novo, o primeiro servidor que responder pode ser aceite. Um atacante capaz de intercetar essa ligação poderia fazer-se passar pela VPS e receber a sessão e o comando de publicação. A condição necessária é um ataque à ligação; não há evidência de que tenha ocorrido.

**Correção:** provisionar a chave pública ou impressão digital esperada da VPS através de um canal confiável e usar verificação estrita. Obter a chave pela mesma ligação sem a validar não resolve a autenticidade.

## 10. P2 — Job anuncia publicação concluída sem atualizar a aplicação

**Local:** [tests.yml](../.github/workflows/tests.yml#L199), [permissoes-runtime.sh](../deploy/vps/permissoes-runtime.sh#L1).

O job descarrega o frontend, mas o único comando remoto executa `permissoes-runtime.sh`. Esse script aplica permissões PostgreSQL; não transfere artefactos, atualiza o checkout, recompila a imagem nem reinicia a aplicação. Um push pode terminar com a mensagem de publicação concluída enquanto a VPS mantém o código anterior, incluindo eventuais vulnerabilidades já corrigidas no repositório. Sem secrets configurados, o job também termina com sucesso sem publicar.

**Correção:** implementar uma publicação de uma revisão identificável, com transferência ou obtenção dos artefactos, migrations quando necessárias, atualização dos serviços e verificação da versão em execução. Distinguir explicitamente publicação ignorada, falhada e concluída.

## Verificação efetuada e limites

- `npm test`, em `frontend/`: **152 testes passaram, em 33 ficheiros**. A primeira tentativa foi impedida pela sandbox ao criar o processo esbuild; a repetição autorizada passou.
- `dotnet test Tests/Domain.Tests/Domain.Tests.csproj --no-restore --verbosity minimal`, em `backend/`: **70 testes passaram**.
- `dotnet test Tests/Application.Tests/Application.Tests.csproj --no-restore --filter 'FullyQualifiedName~OnlineBookingTests|FullyQualifiedName~PractitionerClinicalAccessTests|FullyQualifiedName~PaginationTests' --verbosity minimal`: **7 testes passaram**, sem testes ignorados. A suite usa PostgreSQL e bases de dados de teste próprias.
- Os testes selecionados verificam percursos existentes. Não cobrem todos os cenários adversos descritos neste relatório, em particular repetição pública após sucesso, edições clínicas concorrentes e histórico com navegação além da primeira página.
- Não foram executados testes de carga, uma publicação real da VPS, uma auditoria de dependências/CVEs ou testes visuais de acessibilidade no navegador. Esta revisão não certifica a ausência de outras vulnerabilidades.

Ordem sugerida: corrigir o probe da VPS e a concorrência clínica; depois a idempotência e a proteção das reservas públicas; em seguida histórico, validação e publicação; por fim otimizar as consultas e reforçar as dependências do painel.
