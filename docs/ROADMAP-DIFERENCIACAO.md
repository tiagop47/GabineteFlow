# Roadmap de diferenciação e retenção

Plano de 22/11/2026 para retenção de clientes, receita recuperada e fluidez diária. Estado conferido no código em 03/12/2026; a aceitação em instalação segue o [estado do produto](ESTADO-PRODUTO.md).

## Estado

| Item | Estado | Onde |
| --- | --- | --- |
| QR codes da página, da marcação e da Área de cliente (SVG local, PNG, cartaz para impressão) | feito | `features/online-booking/online-booking-qr-codes.*`, `shared/qr/` |
| QR da marcação no rodapé do talão térmico | feito | `shared/thermal-ticket.ts` |
| Lote de robustez UI/UX (Agenda após 401/403/404, pesquisa do POS, 412 em Artigos e reagendamento, ajuste de packs, gaveta com `inert`, retoma da marcação, «Semana seguinte», validade do link, título dinâmico, falha do `.ics`) | feito (`dce34e6`, `1052dbf` e [auditoria de 02/12](ESTADO-PRODUTO.md#auditoria-uiux-de-07112026)) | — |
| Pack Vivo · onda 1 (parte): «Os meus packs» na Área de cliente com «Marcar próxima sessão» e «Packs a expirar» em Hoje | feito | `patient-portal-packs.ts`, `features/today/` |
| Pack Vivo · onda 1: sugestão de pack elegível ao aprovar um pedido online | **por fazer** (hoje a escolha de pack só existe no detalhe da marcação, para liquidação) | `features/agenda/online-requests.ts`, `appointment-detail.ts` |
| Pack Vivo · onda 2: SMS `pack_expiring` e `pack_low_balance` | **por fazer** | — |
| Agenda que se preenche sozinha: cancelamento → lista de espera → contraproposta com notificação | **por fazer** (hoje a receção contacta manualmente; ver [Módulos](MODULOS.md#agenda-inteligente)) | — |
| Pré-ficha visível em Hoje | feito | `features/today/today.html` (`hasPreIntake`) |

## Por fazer

### Pack Vivo · onda 2 (prioridade máxima)

Maior retorno com menor esforço: a base (`SessionPackTemplate`, `PatientSessionPack`, `SessionPackLedgerEntry` imutável, criação na venda POS e `settle-pack`) já existe.

- Automações SMS `pack_expiring` (7 e 1 dia antes) e `pack_low_balance` na outbox persistente.
- Cumprir [SMS-REGRAS-PRODUTO.md](SMS-REGRAS-PRODUTO.md): é comunicação de serviço ou promocional consoante o texto; decidir a base legal antes de implementar. Janela 08:00–21:00, recusas, revalidação antes do envio, sem reenvio após timeout.
- Prova: agendamento persistente, sem duplicados após reinício, cancelamento quando o pack é usado ou renovado, e envio controlado num número de teste.

### Agenda que se preenche sozinha

Ligar o cancelamento de uma marcação à lista de espera (`SmartScheduling`) e propor a vaga ao cliente através da [contraproposta da Área de cliente](MARCACAO-ONLINE.md#contrapropostas-de-horário-lote-4), aceite com um toque. A contraproposta atual pertence a um pedido da Área de cliente, enquanto a lista de espera trabalha com entradas e vagas de marcações canceladas: o contrato tem de definir como representar a oferta e associá-la ao titular. Exige também decidir o canal de notificação (SMS ou email), a ordem de oferta entre candidatos, a expiração da proposta e a concorrência com a receção. Contrato antes de implementar.
