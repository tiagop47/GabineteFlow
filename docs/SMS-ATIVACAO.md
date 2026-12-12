# Ativar e validar os SMS

Seguir as [regras do produto](SMS-REGRAS-PRODUTO.md). Usar apenas uma instalação de testes ou destinatário próprio autorizado; nunca pacientes reais. Introduzir passwords diretamente no painel, sem as partilhar em conversas, Git ou logs.

## Preparação

- Confirmar licença Communications, definições e modelos ativos no gabinete. Provisionar a conta e o remetente segundo o [contrato uSendit](USENDIT-SUBUTILIZADORES.md).
- Destinatário próprio de teste, limites diários explícitos e chave estável `Communications__RecipientHashKey` já gerada pelo instalador. Não trocar essa chave.

Em **Admin → Integrações → uSendit**, confirmar explicitamente o remetente, as tarifas e as quotas da conta antes de guardar (ver [pendência da primeira configuração SMS](ESTADO-PRODUTO.md#outras-pendências)). Numa conta configurada, a troca apenas de username/password conserva os restantes parâmetros. O teste de autenticação e saldo não envia nem prova autorização do remetente ou entrega.

## Restringir o destinatário

Na configuração da API da instalação:

```text
Communications__RestrictRecipients=true
Communications__AllowedRecipients__0=+351XXXXXXXXX
```

O número tem de ser o de teste autorizado. Por omissão a restrição está ligada; lista vazia não permite nenhum envio. Alterar `.env` exige recriar a API pelo procedimento operacional; `restart` não carrega variáveis novas. Não criar/arrancar contentores automaticamente para esta verificação sem pedido do utilizador.

`--check-email` faz um diagnóstico local da configuração de email, com saída 0 se o canal estiver pronto na configuração ou 2 se estiver bloqueado. `--check-sms` e a parte SMS de `--check-communications` leem `USendit__*` da configuração do processo em vez da conta guardada no Admin. Com SMS configurado só no Admin, `--check-sms` devolve 2. A saída 0 de `--check-communications` indica pelo menos um canal pronto nesse diagnóstico. Para validar a autenticação e o saldo da conta guardada, usar o Admin. Consultar as [pendências](ESTADO-PRODUTO.md).

## Modelos e automáticos

Em **Comunicações → Modelos**, criar modelos SMS ativos para confirmação, lembrete, reagendamento e cancelamento. Exemplo de lembrete:

```text
{{nome_gabinete}}: lembramos a sua consulta amanha, {{data_consulta}} as {{hora_consulta}}.
```

Caracteres fora do GSM-7 aumentam a segmentação; confirmar a estimativa antes do envio. Em **Envios automáticos**, ligar SMS, escolher modelos e manter lembrete a 24 horas. Fazer a configuração por gabinete. Aniversários usam a automação própria e uma data válida na ficha ou no XD, conforme as regras.

## Aceitação

Confirmar os casos das [regras de produto](SMS-REGRAS-PRODUTO.md) com dados sintéticos, incluindo criação antes e depois da antecedência do lembrete, alteração do contacto, recusa, reinício, reagendamento, cancelamento, aniversário, saldo e timeout.

1. Confirmar a validação local da versão em teste.
2. Executar o percurso em Sandbox; segundo o contrato recebido, Sandbox não entrega ao telemóvel e não serve de prova de receção.
3. **Só com autorização explícita**, mudar para Live mantendo a lista restrita ao número de teste e provar primeiro um único SMS curto de 1 segmento: consultar o saldo antes e depois, confirmar débito exclusivo no subutilizador e receção/remetente no telemóvel, sem ativar automáticos nem transferir créditos.
4. Com o débito exclusivo confirmado, provar confirmação, lembrete real de uma consulta marcada com mais de 24 h e aniversário, mantendo a restrição ao número de teste.
5. Guardar os identificadores uSendit e a confirmação de receção, sem contactos/segredos nos relatórios. «Aceite» não significa «entregue».

## Abrir aos pacientes

Só após a aceitação e confirmação da base legal. Rever recusas antes de alterar `Communications__RestrictRecipients=false` e aplicar a configuração à API.

Ativar o canal também recupera lembretes elegíveis de consultas já marcadas, em ciclos de cerca de 15 minutos. Mensagens recusadas durante testes por estarem fora da lista não são reenviadas automaticamente; rever as consultas próximas e combinar o contacto manual com a receção. Não testar a abertura numa instalação com pacientes reais.

Provas ainda em falta: [ESTADO-PRODUTO.md](ESTADO-PRODUTO.md).

### Retoma de SMS após restauro

O restauro mantém todos os envios automáticos em pausa, mesmo quando a cópia é anterior à criação dos SMS enviados. A quarentena só cobre as linhas que sobreviveram na cópia; não prova ausência de envios no período perdido.

Antes de retomar, o operador identifica o ponto da cópia e o instante do restauro, conserva a base anterior protegida e reconcilia **todo esse período** com os registos do fornecedor e a base preservada, por empresa/paciente/evento anual e pelas referências de envio. Deve impedir o reenvio dos eventos já submetidos, incluindo os ausentes na cópia; resultados incertos continuam bloqueados. Sem prova suficiente, manter a pausa.

O mesmo restauro perde recusas, alterações de contacto e apagamentos registados depois da cópia. Rever esses atos na base preservada e nos registos disponíveis e reaplicá-los pelos percursos suportados antes de reabrir; não existe uma nova fonte automática de consentimento. Sem conseguir resolver este risco, manter a pausa.

Só depois dessa revisão executar `gf-clientes retomar clinica --confirmar-envios --periodo-reconciliado`. A opção adicional confirma explicitamente a reconciliação do período e a revisão de recusas/apagamentos; `--confirmar-envios` sozinho recusa levantar a pausa. A retoma normal sem confirmação reabre a aplicação mantendo os envios em pausa. A quarentena existente permanece e nunca autoriza reenvio automático.

O bloqueio `GF_SMS_RESTORE_BLOCK_THROUGH` fica persistido na configuração e não é removido na retoma nem nas atualizações. Impede novos aniversários cuja janela começa às 12:00 e novos lembretes SMS cuja hora de envio seja anterior ou igual ao instante do restauro. O motivo fica no resultado da automação ou no evento técnico do planeador. Como os arquivos atuais não fornecem um ponto de cópia validado, o intervalo protegido começa conservadoramente no passado, abrangendo todo o período perdido; janelas posteriores continuam elegíveis. O valor tem de ser um instante completo com fuso explícito (`2031-02-28T07:00:00Z` ou `…+01:00`). Um valor inválido ou incompleto bloqueia o planeamento destas duas automações.

Não existe nesta versão importador de exceções reconciliadas. Não apagar nem reduzir o bloqueio para recuperar envios: os eventos abrangidos ficam para contacto manual. A confirmação só levanta a pausa geral, após reaplicar recusas e anonimizações pelos percursos suportados e verificar a conta original. Sem evidência suficiente, manter a pausa.
