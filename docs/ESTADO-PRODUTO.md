# Estado do produto

Atualizado em 31/10/2026. Este ficheiro é um índice; resultados de verificação ficam na coordenação e nos planos, sem duplicar diários ou PIDs antigos.

| Área | Estado e fonte atual |
|---|---|
| Instalação | Uma empresa por VPS/domínio, vários gabinetes; suporte multiempresa removido. `INSTALACAO-EMPRESA-UNICA.md`. |
| Instalador/Admin/backups | Implementados e testados localmente; instalação completa, atualização e reboot numa VM limpa pendentes (I7). `INSTALADOR-EXECUCAO-CLAUDE-CODEX.md`. |
| Equipa e agenda | Conta, colaborador, acesso e perfil clínico distintos; nomes ligados por IDs, histórico preservado. `MODELO-FUNCIONARIOS.md`, `SINCRONIZACAO-FUNCIONARIOS.md`. Confirmar remoção/reativação/atribuição/login. |
| SMS | Regras e subutilizador uSendit por instalação definidos; entrega real e automações ainda incompletas. `SMS-REGRAS-PRODUTO.md`, `SMS-EXECUCAO-CLAUDE-CODEX.md`. Nunca confundir implementação com aceitação/entrega do fornecedor. |
| XD | Opcional e só de leitura; configuração cifrada. TLS Preferred por compatibilidade local; proteção obrigatória do percurso remoto e configuração no painel pendentes em I10. `XD-VALIDACAO.md`. |
| Interface móvel | Layout e testes de viewport implementados; falta telemóvel físico e casos com relatórios/lista de espera preenchidos. `UI-GUIDELINES.md`, `frontend/e2e/responsive.spec.ts`. |

Pendências transversais: confirmar remoção dos limites MaxActiveUsers conforme AGENTS.md, validar TLS XD real e concluir a aceitação da instalação. Reservas e verificações mais recentes: `COORDENACAO-AGENTES.md`. Nada neste índice prova atualização da instância em uso.
