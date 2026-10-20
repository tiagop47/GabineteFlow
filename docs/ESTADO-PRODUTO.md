# Estado do produto — GabineteFlow

Atualizado em 2026-10-19. Este documento distingue código implementado, verificação e disponibilidade na instalação em uso. O histórico de trabalho e as reservas de ficheiros estão em `COORDENACAO-AGENTES.md`.

**Entrega equipa/receção e contacto:** equipa liga o perfil real do gabinete ao editor existente de horários; o próprio líder pode ativar a sua agenda por ação explícita. Funcionários podem registar a chegada de um cliente de um colega, sem ganhar acesso à gestão clínica ou financeira dessa consulta. Detalhe da marcação tem «Abrir WhatsApp», manual, condicionado a telemóvel internacional válido; se faltar, apresenta botão desativado e orientação. Build backend/frontend, 20 testes de equipa/receção, 142 Angular e 3 E2E aprovados; lint:ui mantém 134. Frontend publicado e API local atualizada (PID 19680), sem inicialização/migrations/retenção ou envios reais.

**Runtime local atualizado:** a API antiga na porta 7240 foi substituída pelos binários recompilados após confirmar que ainda servia a versão das 02:31. Health/csrf 200 na nova instância. Arranque sem migrations, inicialização ou retenção; separador existente precisa de recarregar. Isto não aplica as migrations pendentes de comunicações nem confirma visualmente a sessão do utilizador.

**Correção posterior do arranque:** foi necessário preservar também `Tenancy=true` do launchSettings, omitido no primeiro restart. Agora verificado por HTTP autenticado (sessão com gabinete/organização corretos e recurso ativo da equipa), não só por health. Nenhuma alteração de desenho ou de atribuições de funcionários efetuada nesta correção.

**Auditoria mais recente:** `AUDITORIA-COESAO.md`. Backend completo 424 aprovados (+1 skip de volume), Angular 132, E2E 3. Removidos total de créditos fictício, quotas financeiras presumidas, textos WhatsApp embutidos e indicativo presumido; catálogo online da organização alinhado com a equipa. Lint UI aprovado com 134 ocorrências antigas ainda identificadas. Nenhuma ativação de envios ou atualização da BD em uso.

| Área | Estado no código | Verificação / próxima entrega |
|---|---|---|
| Comunicações | Consolidado em `GabineteFlow.Communications`: SMS, email, templates, preferências, carteira e outbox no esquema `communications` da mesma BD. Conta uSendit central, carteira interna por organização. | Claude concluiu safeguards/quotas/circuit breaker e tratamento dos quatro achados anteriores. Suite completa acima aprovada. Quotas e preços têm de ser explícitos; envios continuam desligados. |
| Envios reais | Off por omissão; ativação por configuração completa, canal a canal. Compose ligado e preflight sem envio. Email com webhook assinado; SMS com reconciliação de aceitação. | Sem envio real nesta revisão. Configurar credenciais, DNS/remetente, saldo, licenças e permissões e testar. DR Forwarder SMS exige contrato da Sendit. Ver `COMUNICACOES.md`. |
| Equipa e agenda da organização | Recursos selecionáveis ligados a funcionários ativos do gabinete. Reatribuição reutiliza o perfil; nome gerido em Funcionários; API de criação de profissionais avulsos recusada no modo organização. Perfis antigos com consultas permanecem visíveis como histórico. | Build backend/frontend, 20 testes PostgreSQL de equipa/catálogo, 8 Angular de equipa e ESLint aprovados. Recompilar/reiniciar a API em uso para aplicar o backend. |
| Atribuição aos gabinetes | Conta pertence à organização; o perfil da agenda pertence ao gabinete e está ligado à conta por `PractitionerStaffLink`. O líder pode também ter perfil de consulta. | Funcionários sem atribuição não ganham automaticamente acesso a todos os gabinetes. UI distingue «Com agenda»/«Sem agenda neste gabinete». |
| Marcação online | Percurso serviço → horário → dados → revisão; publicação exige disponibilidade explícita. Catálogo da organização só inclui perfis ligados à equipa ativa do gabinete. | Regra partilhada com agenda verificada em PostgreSQL; E2E público aprovado. Não foram configurados horários reais nesta revisão. |
| Migrações / instalação | Migrations anteriores preservadas; nenhuma aplicada à BD de utilização por esta revisão. | Verificar migrations pendentes e permissões runtime no processo de atualização. «Implementado» não significa «instalado na BD em uso». |

## Prioridades de qualidade

1. Claude termina e verifica safeguards de comunicações sem remover o bloqueio global. Fechar classificação de erros de ligação, reconciliação inconclusiva, cooldown/identidade e preços confirmados.
2. A coleção Postman não deve popular a BD de utilização com profissionais fictícios. Ana/Bernardo são nomes presentes no gerador; a criação avulsa passa a ser recusada no modo organização. Atualizar esse percurso para contas reais da equipa em ambiente descartável, por quem está a editar a coleção.
3. Atualizar a instalação de forma coordenada: migrations pendentes, permissões, binários e frontend compatíveis; não reiniciar processos de outro agente durante testes.
4. Reexecutar E2E da instalação alvo após integrar os trabalhos concorrentes. Os testes desta correção de equipa incluem HTTP/PostgreSQL real em BD descartável, mas não um novo percurso de browser multi-tenant.

## Evidência desta correção de equipa

Logs locais: `.local/team-sync-build.log`, `.local/team-sync-tests.log`, `.local/team-sync-frontend-build.log`, `.local/team-sync-angular.log`, `.local/team-sync-eslint.log`. Testes cobrem renomeação sincronizada, proibição de nome divergente, reatribuição sem duplicação, exclusão de perfis órfãos/inativos, isolamento por gabinete e conservação de consultas antigas.
