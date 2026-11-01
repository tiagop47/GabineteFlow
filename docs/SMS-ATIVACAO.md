# Ativar os SMS — lista para o dia do teste

Passos para ligar os lembretes depois de criar o subutilizador uSendit. Regras: `SMS-REGRAS-PRODUTO.md`. Referência técnica: `COMUNICACOES.md`.

Nunca usar pacientes reais em testes. Nunca passar palavras-passe em conversas, no Git ou em logs: são introduzidas diretamente no painel.

## O que precisa de ter à mão

- Utilizador e palavra-passe do subutilizador uSendit (tipo «Utilizador Básico»).
- Remetente autorizado pela uSendit: até 11 letras ou números, sem espaços.
- Custo em créditos por segmento, para Portugal e para o estrangeiro, confirmado com a uSendit.
- Limite diário de créditos da empresa. Conte com pelo menos 2 SMS por consulta, por causa da confirmação e do lembrete. Atingido o limite, os envios só voltam a sair no dia seguinte (UTC), o que pode atrasar lembretes.
- O seu número de telemóvel de teste.

## 1. Preparar a VPS

Em `deploy/vps/.env`:

```text
Communications__RestrictRecipients=true
Communications__AllowedRecipients__0=+351XXXXXXXXX
```

O número da lista tem de levar o indicativo `+351`. Confirme também que `Communications__RecipientHashKey` já existe (o instalador gera-a) e nunca a substitua.

Depois, recrie a API (um simples `restart` não lê o `.env`) e verifique sem enviar nada:

```bash
docker compose up -d --no-deps --force-recreate app
docker compose run --rm --no-deps app --check-sms
```

## 2. Configurar a conta no painel Admin

Em **Integrações & Gateways → uSendit**, com a empresa selecionada:

1. Preencha utilizador, palavra-passe, remetente, custos e limites diários. Os custos têm de ser números inteiros.
2. Escolha o modo **Sandbox** e deixe o endpoint vazio.
3. Carregue em **testar**: valida as credenciais e o saldo, sem enviar SMS.
4. Guarde.

## 3. Criar os modelos e ligar os envios automáticos

Na app, em **Comunicações → Modelos**, crie estes modelos de SMS. O texto está sem acentos de propósito: com «á» ou «ç», cada SMS só leva 70 caracteres e os segmentos gastam mais créditos.

| Modelo | Texto sugerido |
|---|---|
| Confirmacao | `{{nome_gabinete}}: consulta marcada para {{data_consulta}} as {{hora_consulta}}.` |
| Lembrete | `{{nome_gabinete}}: lembramos a sua consulta amanha, {{data_consulta}} as {{hora_consulta}}.` |
| Reagendamento | `{{nome_gabinete}}: a sua consulta passou para {{data_consulta}} as {{hora_consulta}}.` |
| Cancelamento | `{{nome_gabinete}}: a sua consulta de {{data_consulta}} foi cancelada.` |

Evite `{{nome_paciente}}` se os nomes tiverem acentos, pelo mesmo motivo.

Em **Comunicações → Envios automáticos**, faça isto em cada gabinete:

1. Ligue **SMS**.
2. Escolha o modelo de cada evento.
3. Mantenha **Lembrete (horas antes)** em `24`.
4. Guarde e confirme em **Estado dos envios** que o SMS aparece como **Pronto**.

## 4. Testar em Sandbox

No modo Sandbox nada chega aos telemóveis: serve para provar o agendamento e a resposta do fornecedor.

Crie um paciente de teste com o seu número e faça estes testes:

| Teste | Resultado esperado |
|---|---|
| Marcar para daqui a 3 dias | Confirmação enviada; lembrete «Pendente» para 24 h antes da consulta |
| Marcar para daqui a 5 horas | Só a confirmação, sem lembrete |
| Reagendar a primeira consulta | Aviso de reagendamento; lembrete antigo cancelado e lembrete novo pendente |
| Cancelar a consulta | Aviso de cancelamento; lembrete cancelado |
| Na ficha, desmarcar «Permitir SMS sobre consultas» e marcar outra consulta | Nada planeado |
| Reiniciar a API com um lembrete pendente | O lembrete continua pendente e não é duplicado |

Entre SMS para o mesmo número existe um intervalo mínimo: uma segunda mensagem pode ficar a aguardar e sair depois. Não é uma falha.

## 5. Teste real, só com a sua autorização

1. No painel Admin, mude o modo para **Live** e guarde.
2. Mantenha `Communications__RestrictRecipients=true`: só o seu número recebe.
3. Marque uma consulta para o paciente de teste e confirme que recebeu o SMS no telemóvel.
4. Para testar o lembrete real, marque uma consulta para daqui a pouco mais de 24 horas e confirme no dia seguinte.
5. Registe o identificador uSendit de cada envio. «Aceite» pelo fornecedor não significa «entregue».

## 6. Abrir a todos os pacientes

Só depois do passo 5. Antes de abrir, confirme a base legal (RGPD).

Em `deploy/vps/.env`, defina `Communications__RestrictRecipients=false` e recrie a API. A partir deste momento recebem todos os pacientes com telemóvel, exceto quem recusou, **incluindo as consultas já marcadas**: em até 15 minutos, cada consulta futura ainda sem lembrete recebe o seu, se faltarem mais de 24 horas. Reveja os pacientes que recusaram antes deste passo.

**Atenção à fase de teste:** com a lista de números ligada, os pacientes reais não recebem nada, mas as mensagens que venceram nesse período ficam recusadas e não voltam a sair. Isto inclui os lembretes de consultas nas 24 horas seguintes. Faça os testes numa instalação de teste ou reduza este período ao mínimo, e avise a receção para confirmar essas consultas à mão.

## O que ainda não está feito

- **SMS de aniversário (T5/T6/R17):** implementação local validada, ainda sem prova com o fornecedor. A clínica pode começar sem XD: preencha a data de nascimento opcional na ficha. Com ligação, prevalece `entities.DateOfBirth` do XD e a data fica só de leitura; falta executar o adaptador contra o XD real. Antes de considerar pronto, aplicar as migrations pelo fluxo normal de atualização e executar T9. Em Comunicações → Automáticos aparece «SMS de aniversário», ativa por defeito; continua a exigir canal SMS configurado, licença e créditos. Às 12:00, 29/02 a 28/02 nos anos comuns, sem envios fora do próprio dia.
- **Avisos de saldo e falhas no painel (T7/T8):** por implementar. Até lá, as mensagens sem saldo perdem-se sem aviso no painel, por isso acompanhe o saldo na uSendit.
