# Documentação do GabineteFlow

## Começar

- [Estado e aceitação de produção](ESTADO-PRODUTO.md): épico multi-instância e presença pública, bloqueios e provas pendentes.
- [Regras para agentes](../AGENTS.md): decisões obrigatórias e forma de trabalhar no repositório.
- [Coordenação](COORDENACAO-AGENTES.md): protocolo, reservas e pedidos abertos.
- [Próximas funcionalidades de retenção](ESTADO-PRODUTO.md#próximas-funcionalidades-de-retenção).
- Aceitação com pessoas e aparelhos reais: [receção em 30 minutos](ACEITACAO-RECECAO.md) e [telemóvel (Android e iPhone)](ACEITACAO-TELEMOVEL.md).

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

## Manter esta documentação

Atualizar a fonte existente e ligar aqui contratos genuinamente novos. Conservar pendências no estado do produto e reservas na coordenação. Antes de apagar ou renomear, transferir regras e pendências válidas, corrigir referências e seguir [AGENTS.md](../AGENTS.md#documentação). O histórico fica no Git.
