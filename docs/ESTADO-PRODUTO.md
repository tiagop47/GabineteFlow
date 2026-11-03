# Estado e aceitação de produção

Atualizado em 03/11/2026. Este é o registo único de pendências; contratos e procedimentos estão no [índice](README.md). O estado do repositório não prova atualização da instância em uso.

## Implementado

- Uma empresa por instalação, vários gabinetes, provisionamento explícito no Admin e equipa gerida pelo líder. Sem limite de utilizadores nem expiração automática da subscrição; suspensão e cancelamento continuam a bloquear.
- Agenda, horários opcionais, permissões por profissional, pacientes partilhados pela empresa, marcação online sujeita a aprovação, POS e caixa com fechos persistentes.
- Lembretes de 24 horas, aniversários com data local ou XD, recusas, outbox persistente, reconciliação e avisos de saldo/falhas.
- XD opcional, primeira ligação com revisão, sincronização de contactos e deteção de conflitos; escrita limitada e desligada por omissão. Limites em [XD-VALIDACAO.md](XD-VALIDACAO.md).
- Instalador, atualizador, backups com novas tentativas após falha, preservação de chaves e retenção de dados técnicos/imagens/releases. Manuais em [VPS](../deploy/vps/README.md) e [local](../deploy/local/README.md).
- Aplicação instalável (PWA), cache de ficheiros estáticos e página sem ligação, sem respostas da API na cache. Janela Windows para abrir o painel Admin por túnel SSH; contratos no [frontend](../frontend/README.md) e no [manual VPS](../deploy/vps/README.md).

## Validação local mais recente

Conjunto PWA/painel/limpeza aprovado por `scripts/Validar.ps1` em 03/11/2026, antes do commit: CSharpier, Prettier, ESLint, lint:ui, build Angular de produção e build Release sem avisos/erros, 862 testes backend e 260 Angular aprovados. Instalador, atualizador (17 cenários), publicador e agente de backup passaram os testes. Dois testes opcionais ignorados: volume prolongado e ligação ao XD real. O hook pre-push exige nova execução sobre o commit final e árvore limpa.

As bases PostgreSQL/MariaDB foram descartáveis e a sua execução foi autorizada pelo utilizador. Esta prova é local; não equivale à aceitação real abaixo. Alterações de código posteriores exigem nova validação integral.

## Falta fechar antes de aceitar a instalação

| Área                     | Prova que falta                                                                                                                                                                                                                                                                                                    |
| ------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Instalação e recuperação | Instalar, repetir instalação, atualizar, reiniciar e restaurar numa VM/VPS, conservando dados, contas, chaves/certificados e permissões runtime/entitlements. Confirmar SSH real, Admin apenas por túnel, domínio e emissão HTTPS real.                                                                            |
| Percurso da clínica      | Testar no browser uma empresa com vários gabinetes, líder, receção e profissional: criar, atribuir, renomear, desativar/reativar, revogar acesso e voltar a entrar; agenda, pacientes, recebimentos e fecho.                                                                                                       |
| SMS                      | Executar a [aceitação controlada](SMS-ATIVACAO.md#aceitação): autenticação/saldo/remetente da conta real, confirmação, lembrete, aniversário, cancelamento/reagendamento e prova de receção no número de teste autorizado. Confirmar código real de saldo esgotado e a base legal antes da abertura aos pacientes. |
| XD, se ativado           | Provar transporte privado VPS → gabinete, conta limitada e percursos com XD aberto/fechado. Primeiro vínculo/importação automática e falha inicial do importador ainda precisam de testes próprios. O arranque sem XD é suportado.                                                                                 |
| Interface                | Revalidar os percursos integrados em browser e telemóvel físico, incluindo relatórios/lista de espera com dados e instalação da PWA pelo endereço HTTPS da VPS.                                                                                                                                                    |

O HTTP 500 intermitente na primeira validação MVC recebeu `MvcValidationWarmup`; a hipótese não foi reproduzida de forma determinística. Se voltar a ocorrer, recolher o erro sanitizado no Admin e corrigir a causa antes de aceitar esse percurso.

Há testes locais de restauro e fornecedor simulado; não substituem backup/restauro com disco real numa VM nem receção de SMS. Não testar sobre pacientes reais. Não criar ou arrancar contentores sem pedido do utilizador; quando um check depender deles, registar a limitação.

## Trabalho de código pendente

- Atualizar o inventário da coleção Postman: `npm run test:api:check` em 03/11/2026 valida JSON, 251 scripts e 220 pedidos com asserções, mas falha por só representar 95/120 operações dos controllers (25 em falta). Esta lacuna já existe sem as alterações PWA/painel/limpeza; a coleção funcional, o verificador e os controllers não foram alterados por esse trabalho.
- Disponibilizar a escolha de `SslMode` por ligação XD no painel antes de exigir essa configuração no percurso remoto; ver [transporte XD](XD-VALIDACAO.md#configuração-e-transporte).
- Migrar as consultas legadas de Communications para LINQ onde EF tem equivalente, preservando reclamações da outbox e reservas de crédito atómicas. Dono e âmbito em [coordenação](COORDENACAO-AGENTES.md).
- A preparação de código/arquivo com um único comando e checksum continua sem aceitação fechada; o procedimento atual parte de uma cópia do projeto conforme o manual da VPS.

## Adiado por decisão de produto

- Escala, monitorização/publicação para várias VPS e alterações para um segundo cliente: apenas quando houver esse cliente.
- Otimização incremental da importação XD e carga com muitos anos de dados: medir no primeiro XD real; a consulta com `EXISTS` não foi identificada como N+1.
- Faturação, stock, descontos e pagamento repartido no POS ficam fora desta versão. A faturação continua no XD ou no sistema fiscal externo utilizado pela clínica.

Não há garantia de propagação da escrita de contactos para vários terminais/nuvem XD; o risco foi aceite para o cenário atual, com escrita desligada por omissão. Rever antes de ativar numa instalação com mais postos.
