# Sincronização de funcionários — revisão conjunta

## Divisão do trabalho

AGY trata a coerência da interface; Claude trata permissões; Codex verifica os percursos e corrige os pontos reservados na coordenação. Não alterar dados da demonstração para disfarçar divergências. As conclusões abaixo distinguem código revisto de comportamento testado.

## Fontes de identidade

| Conceito | Fonte | Utilização |
|---|---|---|
| Conta / nome de acesso | AspNetUsers / UserName | Login e autenticação |
| Nome da pessoa | StaffMember.Name | Equipa da organização |
| Acesso ao gabinete | EstablishmentAccess | Papel e acesso ao estabelecimento |
| Perfil de consulta | Practitioner / PractitionerStaffLink | Agenda, marcações e horários |

`SessionView.Name` atualmente é o **username**, não `StaffMember.Name`. O novo ScreenLock usa esse campo para autenticar. Se a sessão passar a mostrar o nome da pessoa, acrescentar primeiro um campo explícito de username e adaptar os consumidores; mudar só Name quebra o desbloqueio. Não associar entidades pelo nome.

## Achados e correções

1. **Respostas antigas de perfis no frontend:** `Team.loadProfiles` aceitava qualquer resposta, mesmo depois de mudar de gabinete. Um pedido lento de A podia substituir os perfis já carregados de B; um erro de A podia apagar B. Codex aplica controlo de sequência, limpa a lista e a seleção anterior ao mudar de gabinete. Testes de regressão cobrem sucesso/erro tardio e retirada da seleção.
2. **Catálogo e POST de marcação divergentes:** a lista em multiempresa usa `TeamPractitioners.Active`, mas o POST aceitava um perfil órfão ativo pelo ID antigo. Codex verifica/corrige o caminho de escrita com teste PostgreSQL, preservando a leitura do histórico e o modo de gabinete único.
3. **Remover e voltar a ativar:** revisão estática identificou que DELETE desativa perfil e pode bloquear Identity, mas PUT ativo pode reativar apenas StaffMember. Reatribuição procura perfil ativo e pode falhar. Rever com Claude/AGY antes de alterar: não confundir suspensão reversível com remoção. Falta validar o percurso DELETE → PUT ativo → atribuir → login numa base descartável. **Não marcado como corrigido.**
4. **Renomear já propaga:** UpdateAsync de StaffMember atualiza os Practitioner ligados na organização; a API recusa um nome divergente alterado diretamente no perfil. Não substituir esta regra por sincronização por texto ou duplicação de contas.

## Verificação

Codex: 14/14 testes Angular de equipa/perfis; 3/3 HTTP/PostgreSQL multiempresa e 1/1 de gabinete único; todos sem skips. Build frontend/backend, CSharpier, Prettier, ESLint dos ficheiros e lint:ui aprovados. Interface publicada localmente; backend validado em artefactos isolados, sem reiniciar a instância partilhada. Não alterada a base da demonstração. A falha de elegibilidade no POST foi corrigida sob os bloqueios de agenda, preservando replay idempotente e histórico.

Resultados concretos são registados no ficheiro de coordenação ao concluir cada reserva. A revisão não é uma certificação de toda a aplicação: ainda é necessário fechar a remoção/reativação e executar o percurso integrado depois de juntar as alterações de AGY e Claude.
