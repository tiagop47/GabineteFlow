# Ativar e validar os SMS

Seguir as [regras do produto](SMS-REGRAS-PRODUTO.md). Usar apenas uma instalação de testes ou destinatário próprio autorizado; nunca pacientes reais. Introduzir passwords diretamente no painel, sem as partilhar em conversas, Git ou logs.

## Preparação

- Subutilizador uSendit do tipo Utilizador Básico, com username/password próprios e saldo atribuído no portal.
- Remetente autorizado e custo por segmento para Portugal/estrangeiro confirmados para essa conta. Ver [contrato recebido](USENDIT-SUBUTILIZADORES.md).
- Licenças Communications e Sms, definições e modelos ativos no gabinete.
- Destinatário próprio de teste, limites diários explícitos e chave estável `Communications__RecipientHashKey` já gerada pelo instalador. Não trocar essa chave.

Na primeira configuração, **Admin → Integrações → uSendit** exige credenciais, remetente, preços, limites e modo. Escolher Sandbox, testar autenticação/saldo e guardar. Numa conta já configurada, substituir só username/password conserva o resto. O teste de credenciais não envia e não prova autorização do remetente nem entrega.

## Restringir o destinatário

Na configuração da API da instalação:

```text
Communications__RestrictRecipients=true
Communications__AllowedRecipients__0=+351XXXXXXXXX
```

O número tem de ser o de teste autorizado. Por omissão a restrição está ligada; lista vazia não permite nenhum envio. Alterar `.env` exige recriar a API pelo procedimento operacional; `restart` não carrega variáveis novas. Não criar/arrancar contentores automaticamente para esta verificação sem pedido do utilizador.

Os comandos `--check-communications`, `--check-sms` e `--check-email` verificam configuração sem enviar. Código 0 indica canal configurado; 2 indica canal pedido incompleto. Não provam autenticação, saldo, modelos, licenças ou receção. Execução na VPS conforme o [manual](../deploy/vps/README.md).

## Modelos e automáticos

Em **Comunicações → Modelos**, criar modelos SMS ativos para confirmação, lembrete, reagendamento e cancelamento. Exemplo de lembrete:

```text
{{nome_gabinete}}: lembramos a sua consulta amanha, {{data_consulta}} as {{hora_consulta}}.
```

Caracteres fora do GSM-7 aumentam a segmentação; confirmar a estimativa antes do envio. Em **Envios automáticos**, ligar SMS, escolher modelos e manter lembrete a 24 horas. Fazer a configuração por gabinete. Aniversários usam a automação própria e uma data válida na ficha ou no XD, conforme as regras.

Os avisos de saldo baixo/esgotado/desatualizado e de mensagens atrasadas/falhadas estão implementados. A prova com a conta uSendit real e o código real de saldo esgotado continua pendente.

## Aceitação

| Ensaio                         | Resultado a comprovar                                                               |
| ------------------------------ | ----------------------------------------------------------------------------------- |
| Consulta daqui a mais de 24 h  | Confirmação e um lembrete persistente para 24 h antes                               |
| Consulta daqui a menos de 24 h | Só confirmação                                                                      |
| Reagendar/cancelar             | Mensagem antiga retirada; nenhum lembrete com a hora anterior ou após cancelamento  |
| Recusa registada               | Nenhum envio ao paciente                                                            |
| Corrigir contacto              | Segue para o contacto atual elegível, sem enviar para o antigo                      |
| Reiniciar a API                | Agendamento conservado, sem duplicação                                              |
| Aniversário                    | 12:00 locais, data válida, uma vez por ano/empresa/paciente; 29/02 conforme a regra |
| Saldo/timeout                  | Sem fallback principal nem reenvio cego; estado e aviso corretos                    |

1. Confirmar a validação local da versão em teste.
2. Executar o percurso em Sandbox; segundo o contrato recebido, Sandbox não entrega ao telemóvel e não serve de prova de receção.
3. **Só com autorização explícita**, mudar para Live mantendo a lista restrita ao número de teste. Provar confirmação, lembrete real de uma consulta marcada com mais de 24 h e aniversário.
4. Guardar os identificadores uSendit e a confirmação de receção, sem contactos/segredos nos relatórios. «Aceite» não significa «entregue».

## Abrir aos pacientes

Só após a aceitação e confirmação da base legal. Rever recusas antes de alterar `Communications__RestrictRecipients=false` e aplicar a configuração à API.

Ativar o canal também recupera lembretes elegíveis de consultas já marcadas, em ciclos de cerca de 15 minutos. Mensagens recusadas durante testes por estarem fora da lista não são reenviadas automaticamente; rever as consultas próximas e combinar o contacto manual com a receção. Não testar a abertura numa instalação com pacientes reais.

Provas ainda em falta: [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).
