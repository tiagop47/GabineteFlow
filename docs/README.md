# Documentação do GabineteFlow

## Começar

- [Estado e aceitação de produção](ESTADO-PRODUTO.md): épico multi-instância e presença pública, bloqueios e provas pendentes.
- [Regras para agentes](../AGENTS.md): decisões obrigatórias e forma de trabalhar no repositório.
- [Coordenação](COORDENACAO-AGENTES.md): protocolo, reservas e pedidos abertos.

## Instalação e operação

| Documento                                                 | Conteúdo                                               |
| --------------------------------------------------------- | ------------------------------------------------------ |
| [Manual da VPS](../deploy/vps/README.md)                  | Instalar, atualizar, HTTPS, backups e restauro         |
| [Stack local](../deploy/local/README.md)                  | Ambiente local com a configuração de produção          |
| [Plataforma multi-instância](PLATAFORMA-MULTI-INSTANCIA.md) | Vários clientes por VPS: base e papel por cliente, Caddy por host, gestão de instâncias |
| [Uma empresa por instalação](INSTALACAO-EMPRESA-UNICA.md) | Instalações atuais até F6: empresa, gabinetes, âmbito dos dados e provisionamento |
| [Contas do Admin](AUTENTICACAO-ADMIN.md)                  | Conta da plataforma, provisionamento e reposição       |
| [Recuperação de conta](RECUPERACAO-CONTA.md)              | Mudança e reposição de passwords operacionais          |
| [Ativar e validar SMS](SMS-ATIVACAO.md)                   | Configuração e prova de entrega controlada             |
| [Integração XD](XD-VALIDACAO.md)                          | Leitura, contactos, transporte e limites conhecidos    |

## Regras e contratos do produto

| Área                              | Fonte                                            |
| --------------------------------- | ------------------------------------------------ |
| Identidade dos funcionários       | [Modelo de funcionários](MODELO-FUNCIONARIOS.md) |
| Equipa, permissões e gabinetes    | [API de equipa e agenda](EQUIPA-E-AGENDA-API.md) |
| Horários e marcações              | [Scheduling](SCHEDULING.md)                      |
| Homepage, marcação e imagens      | [Marcação online](MARCACAO-ONLINE.md)            |
| Fichas e histórico                | [Pacientes](PACIENTES-ORGANIZACAO-API.md)        |
| Recebimentos de consultas         | [Pagamentos](PAGAMENTOS-CONSULTAS.md)            |
| POS, catálogo e fecho de caixa    | [Artigos e vendas](ARTIGOS-E-VENDAS.md)          |
| Impressão                         | [Talões](IMPRESSAO-TALOES.md)                    |
| Licenças e Agenda Inteligente     | [Módulos](MODULOS.md)                            |
| Automações SMS                    | [Regras de produto](SMS-REGRAS-PRODUTO.md)       |
| SMS/email e salvaguardas técnicas | [Comunicações](COMUNICACOES.md)                  |
| Conta e protocolo uSendit         | [Contrato recebido](USENDIT-SUBUTILIZADORES.md)  |

## Desenvolvimento

- [Arquitetura e conservação de dados](ARQUITETURA.md).
- [Tipos, JSON e consultas da API](API-TIPOS-E-CONSULTAS.md).
- [Testes e requisitos](TESTES.md).
- [Guia de UI e componentes](UI-GUIDELINES.md).
- [Frontend](../frontend/README.md).
- [Coleção Postman](../postman/README.md).

## Manter esta documentação

1. Atualizar a fonte existente da área quando mudar uma regra, contrato ou procedimento. Acrescentar documentos apenas para assuntos que ainda não tenham uma fonte própria e ligá-los neste índice.
2. Guardar pendências de aceitação em `ESTADO-PRODUTO.md` e reservas em `COORDENACAO-AGENTES.md`. Não repetir o mesmo estado em planos e relatórios diferentes.
3. Distinguir código implementado, teste local, teste com fornecedor simulado e prova na instalação real. Uma suite aprovada não prova publicação nem entrega de SMS.
4. Remover reservas concluídas quando já estiverem registadas no Git; conservar os limites ainda relevantes na fonte respetiva.
5. O histórico de revisões, diagnósticos corrigidos e planos substituídos fica no Git. Para consultar um ficheiro apagado: `git log --all -- <caminho>` e `git show <revisão>:<caminho>`.
6. Antes de apagar ou renomear um documento, transferir decisões e pendências válidas e corrigir os links e referências, incluindo os de `AGENTS.md`.
