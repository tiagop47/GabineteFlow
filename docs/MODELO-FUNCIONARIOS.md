# Modelo de funcionários, equipa e agenda

Movido sem alterações de `AGENTS.md`. Ler antes de tocar em equipa, permissões, horários ou perfis de agenda. Achados: `docs/SINCRONIZACAO-FUNCIONARIOS.md`.

O projeto divide um «funcionário» em **cinco entidades separadas** para gerir a equipa de uma empresa com vários gabinetes:

1. **Conta de Acesso (`AspNetUsers`)**: Utilizador e palavra-passe para autenticação (`Id`, `UserName`, `Email`). Não contém o nome completo da pessoa.
2. **Colaborador da Organização (`StaffMember`)**: Registo de RH da pessoa a nível da **empresa** (`Id`, `UserId`, `Name`, `Active`, `TransferBufferMinutes`, `Permissions`). Pertence à organização, não ao gabinete.
3. **Acesso ao Gabinete (`EstablishmentAccess`)**: Permissão de aceder a um estabelecimento com papel específico (`Leader`, `Reception`, `Practitioner`).
4. **Perfil Clínico de Agenda (`Practitioner`)**: Recurso da agenda com horários e consultas (`Id`, `ClinicId`, `Name`, `Active`). Pertence a **um gabinete específico**, não à organização.
5. **Ligação Colaborador-Perfil (`PractitionerStaffLink`)**: Tabela que liga `StaffMember` (empresa) a `Practitioner` (gabinete).

### Causas comuns de desfasamento ou aparente desincronização:

- **Líder sem agenda por omissão**: Ao criar uma organização no Admin, o líder (`LeaderUserName`) é criado apenas com conta de liderança e `StaffMember`. **Não tem `Practitioner` associado**. No ecrã Equipa aparece como `Líder da organização · Sem agenda neste gabinete` e **não aparece no dropdown nem nas colunas da Agenda**. Para realizar consultas, tem de clicar em «Ativar a minha agenda» no ecrã Equipa.
- **Receção sem agenda**: Um colaborador com papel `Reception` (ex.: rececionista) existe na equipa, mas **não dá consultas nem tem perfil clínico**. Aparece na lista da Equipa como «Sem agenda neste gabinete» e **nunca deve aparecer na Agenda**.
- **Divergência de contagem Equipa vs Agenda**: Na Equipa aparecem todos os membros da empresa (médicos, receção, líder). Na Agenda (`TeamPractitioners.Active`) aparecem **apenas** profissionais com perfil ativo associados àquele gabinete (ou com consultas no intervalo). Ter 6 pessoas na equipa e 4 na agenda é o comportamento correto quando 2 não dão consultas nesse gabinete.
- **Âmbito por Gabinete**: Um médico com agenda no «Porto — Boavista» não tem agenda em «Lisboa — Chiado» até que lhe seja atribuído o gabinete no ecrã de Equipa.
- **Nome vs Nome de Acesso (Username)**: O ecrã Equipa exibe `Nome Humano` em destaque (`<strong>`) e `username` em subtítulo (`<span>`). Se a conta foi criada pelo Admin sem nome humano, o username é usado como fallback inicial. Se um utilizador for criado com username genérico (ex.: `trabalhador`) ou o nome for editado para um identificador, os campos parecem trocados se não for lida a etiqueta.
- **Perfis órfãos de legado**: Inserções antigas ou testes que criavam `Practitioners` sem conta nem colaborador deixavam perfis fantasma na BD com consultas. A regra atual é: novas marcações só para perfis com colaborador ativo ligado (`TeamPractitioners.Active`). Perfis órfãos só surgem na agenda para visualização histórica de consultas passadas.


### Sincronização de funcionários — trabalho conjunto de 29/10/2026

- AGY está a tratar da coerência dos funcionários na interface; Claude está a tratar de permissões. Codex apoia com diagnóstico transversal, contratos e testes de regressão. Consultar as reservas atuais em `docs/COORDENACAO-AGENTES.md` antes de editar.
- Identidade de acesso (`AspNetUsers`), colaborador da organização (`StaffMember`), acesso ao gabinete (`EstablishmentAccess`) e perfil marcável (`Practitioner` ligado por `PractitionerStaffLink`) têm funções distintas. Associar sempre pelos identificadores, nunca pelo nome ou username.
- A ausência de perfil de agenda não significa ausência de conta ou de colaborador. Um perfil histórico sem ligação não deve transformar-se automaticamente num funcionário ativo.
- Ao corrigir sincronização, verificar o percurso completo: criar → atribuir gabinete → renomear → suspender/reativar → revogar acesso. Confirmar as leituras em Funcionários, Horários, Configuração, agenda e marcação online, preservando o histórico.
- Não alargar permissões para esconder falhas de sincronização. Não recriar nem corrigir dados da demonstração por SQL; reproduzir e validar em base descartável usando os serviços/API.
- Achados e verificação em `docs/SINCRONIZACAO-FUNCIONARIOS.md`. `SessionView.Name` ainda é o username e é usado no desbloqueio: separar username de nome apresentado antes de mudar esse contrato. Rever com Claude o percurso remover → reativar → atribuir → login, pois suspensão e remoção não têm os mesmos efeitos.
