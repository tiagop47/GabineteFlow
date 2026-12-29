# Documentação do GabineteFlow

## Começar

Escolha a tarefa e abra apenas a secção indicada. Para localizar um assunto no terminal, use `rg -n -i 'termo' docs/README.md` e depois `rg -n '^##|termo' docs/<ficheiro>.md`.

| Tarefa | Entrada |
| --- | --- |
| Validar uma instalação | [Provas em falta](ESTADO-PRODUTO.md#falta-fechar-antes-de-aceitar-a-instalação) · [Segurança](ESTADO-PRODUTO.md#segurança-e-privacidade) |
| Avaliar escala | [Multi-instância](ESTADO-PRODUTO.md#épico-plataforma-multi-instância-e-presença-pública) · [Critérios para uma VPS](ESCALABILIDADE-UBUNTU.md#o-que-medir-para-aceitar-uma-vps) |
| Avaliar a interface | [Pendências UI](ESTADO-PRODUTO.md#auditoria-uiux-de-07112026) · [Receção](ACEITACAO-RECECAO.md) · [Telemóvel](ACEITACAO-TELEMOVEL.md) |
| Planear trabalho | [Pendências](ESTADO-PRODUTO.md#outras-pendências) · [Retenção](ESTADO-PRODUTO.md#próximas-funcionalidades-de-retenção) |

## Instalação e operação

| Documento | Conteúdo |
| --- | --- |
| [Manual da VPS](../deploy/vps/README.md) | Instalar, atualizar, HTTPS, backups e restauro |
| [Stack local](../deploy/local/README.md) | Ambiente local com a configuração de produção |
| [Plataforma multi-instância](PLATAFORMA-MULTI-INSTANCIA.md) | Vários clientes por VPS: base e papel por cliente, Caddy por host, gestão de instâncias |
| [Uma empresa por instalação](INSTALACAO-EMPRESA-UNICA.md) | Empresa, gabinetes, âmbito dos dados e provisionamento |
| [Guia de arranque (lojas e máquinas)](GUIA-ARRANQUE-LOJAS.md) | Configuração inicial pelo líder: lojas, equipa, máquinas, páginas públicas, tablet e fecho |
| [Contas do Admin](AUTENTICACAO-ADMIN.md) | Conta da plataforma, provisionamento e reposição |
| [Recuperação de conta](RECUPERACAO-CONTA.md) | Mudança e reposição de passwords operacionais |
| [Ativar e validar SMS](SMS-ATIVACAO.md) | Configuração e prova de entrega controlada |
| [Integração XD](XD-VALIDACAO.md) | Leitura, contactos, transporte e limites conhecidos |

## Regras e contratos do produto

| Área | Fonte |
| --- | --- |
| Identidade dos funcionários | [Modelo de funcionários](MODELO-FUNCIONARIOS.md) |
| Equipa, permissões e gabinetes | [API de equipa e agenda](EQUIPA-E-AGENDA-API.md) |
| Horários e marcações | [Scheduling](SCHEDULING.md) |
| Homepage, marcação e imagens | [Marcação online](MARCACAO-ONLINE.md) |
| Contrapropostas da receção e da Área de cliente | [Marcação online · Lote 4](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4) |
| Fichas e histórico | [Pacientes](PACIENTES-ORGANIZACAO-API.md) |
| Seguimento, ativos e consentimento promocional | [CRM](CRM.md) |
| Consentimentos e assinatura no tablet | [Assinaturas](ASSINATURAS.md) |
| Recebimentos de consultas | [Pagamentos](PAGAMENTOS-CONSULTAS.md) |
| POS, catálogo e fecho de caixa | [Artigos e vendas](ARTIGOS-E-VENDAS.md) |
| Impressão | [Talões](IMPRESSAO-TALOES.md) |
| Faturação certificada (Moloni) | [Faturação](FATURACAO-MOLONI.md) |
| Licenças e Agenda Inteligente | [Módulos](MODULOS.md) |
| Automações SMS | [Regras de produto](SMS-REGRAS-PRODUTO.md) |
| SMS/email e salvaguardas técnicas | [Comunicações](COMUNICACOES.md) |
| Conta e protocolo uSendit | [Contrato recebido](USENDIT-SUBUTILIZADORES.md) |
| Métricas de produto e semáforo de adoção | [Métricas de produto](METRICAS-PRODUTO.md) |

## Desenvolvimento

- [Arquitetura e conservação de dados](ARQUITETURA.md).
- [Tipos, JSON e consultas da API](API-TIPOS-E-CONSULTAS.md).
- [Testes e requisitos](TESTES.md).
- [Guia de UI e componentes](UI-GUIDELINES.md).
- [Frontend](../frontend/README.md).

## Histórico de medições

- [Migração para Ubuntu e referência perf78](RETOMA-BACKEND-UBUNTU.md) · [Agenda antes e depois](ESCALABILIDADE-UBUNTU.md#agenda-diária-após-o-agrupamento) · [Leituras concorrentes](ESCALABILIDADE-UBUNTU.md#ensaio-local-de-leituras-concorrentes).

## Delegação no Ubuntu

O coordenador consulta `porch --list-agents`. Usar perfis baratos/gratuitos (`devin-swe-2-flash-max`, ou OpenCode gratuito quando houver quota) em **3–5 workers `porch` em paralelo** para pesquisa read-only, revisões ou implementação `CODE-ONLY` em `git worktree`s disjuntos (sem correr builds/testes dentro dos workers), seguido de **validação centralizada** no coordenador. Manter máx. 2 builds/testes pesados em simultâneo (`.NET`, `ng build`, Vitest, Docker, Playwright em `4C/8T`, `9.1 GiB RAM`, com `--artifacts-path .local/<tarefa>`). Usar perfis de fronteira (`agy-gemini-4-neon`, `codex`) para decisões de desenho e revisões independentes de diff entre modelos. Seguir os perfis e limites do `AGENTS.md` global. Enviar caminhos e um contrato claro por agente. Pedir evidências curtas com ficheiro e linha.

## Manter esta documentação

Atualizar a fonte existente e ligar aqui contratos genuinamente novos. Conservar pendências no estado do produto. Antes de apagar ou renomear, transferir regras e pendências válidas e corrigir referências. O histórico fica no Git.
