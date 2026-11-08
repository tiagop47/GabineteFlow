# Marcação online — percurso público

O módulo comercial `OnlineBooking` é licenciado à organização. Cada gabinete configura a sua página, serviços, antecedência e janela de marcação; as permissões da equipa continuam independentes da licença. O endereço público é `/marcar/:slug`, fora da sessão operacional.

## Experiência do cliente

1. Serviço: nome e duração reais do catálogo autorizado; pesquisa por nome quando há mais de cinco serviços, ignorando acentos.
2. Horário: preferência de profissional ou toda a equipa, seleção de dia, atalhos para os dias seguintes e horários agrupados em madrugada/manhã/tarde/noite no fuso do gabinete. Profissionais diferentes mantêm opções distintas à mesma hora.
3. Dados: nome, telemóvel, email opcional e consentimento específico para gerir/contactar sobre o pedido. Sem criação de conta de utilizador.
4. Revisão: serviço, profissional, data/horário e contactos antes do envio. É possível voltar e corrigir mantendo os dados. O telefone apresentado e o exemplo de preenchimento acompanham imediatamente alterações ao número e indicativo; rever novamente mostra os valores atuais que serão enviados, não uma cópia da primeira revisão.
5. Comprovativo: referência devolvida pelo servidor, detalhes e estado explícito «Aguarda confirmação». Pode guardar um ficheiro de texto local, sem dados de contacto. Não equivale a consulta confirmada nem a recibo de pagamento.

O resumo acompanha o percurso. A vaga só fica ocupada depois de o pedido ser aceite pela API; consultar ou escolher um horário não o reserva. A receção trata o pedido na fila existente e confirma por telefone. Não prometer confirmação automática ou entrega de SMS/email.

## Contrato e limites

`GET /api/online-booking/readiness` é autenticado, só Admin e licenciado, com `Cache-Control: no-store`. Lista profissionais aptos e profissionais ativos indisponíveis para publicação, apenas do gabinete autorizado. Um profissional apto está ativo, não está associado a colaborador inativo e tem disponibilidade semanal explicitamente ativada com intervalos. Ausências e ocupação são verificadas na pesquisa, não são uma garantia de vagas no diagnóstico.

O ecrã de configuração permite editar os horários de cada funcionário diretamente, reutilizando o editor de Horários. Ao guardar, o diagnóstico atualiza-se. Ativar a página sem pelo menos um profissional apto é recusado na API (400) e na interface. Páginas antigas já ativas cuja equipa deixou de estar disponível mostram indisponibilidade temporária, sem apresentar uma pesquisa de dias que não pode devolver resultados. Não se publicam automaticamente horários de 24 horas nem intervalos inventados. As marcações manuais em horas extra continuam permitidas pelas regras existentes.

Mantidos os endpoints públicos existentes (`GET /api/public/booking/{slug}`, `GET .../slots`, `POST .../requests`) e respetivos DTOs. Não são publicados preços, contactos de pacientes ou notas internas. Não existem chamadas novas a fornecedores.

«Procurar disponibilidade nos próximos 7 dias» é uma ação explícita: consulta sequencialmente até sete dias depois do dia selecionado, respeita o limite configurado, termina na primeira vaga ou erro e nunca se repete automaticamente. Se não houver vagas, avança até ao último dia efetivamente consultado e permite nova ação. Um erro de API é apresentado como erro, não como ausência de vagas. A página não consulta disponibilidade antes de escolher o serviço.

Ao mudar dia/profissional/serviço, a pesquisa anterior é cancelada e respostas antigas não substituem a escolha atual. Destruir o componente cancela as subscrições. A validação definitiva de concorrência continua no servidor.

Duplo clique é bloqueado durante o envio. Uma repetição manual do mesmo corpo conserva a chave `Idempotency-Key`; alterações ao corpo geram outra chave. Não há repetição automática de escritas. Em 409, recarregam-se os horários e conserva-se o contacto para escolher novamente; o erro fica visível. A chave do cliente não substitui a autoridade transacional do servidor nem garante recuperação automática após recarregar/fechar o browser. Não se guardam contactos em localStorage.

As fronteiras do dia são calculadas no fuso do gabinete e convertidas para UTC antes de chegar às queries PostgreSQL, incluindo dias com horário de verão.

## Validação

Specs Angular para percurso/revisão, simultaneidade de profissionais, cancelamento de pesquisas antigas, limite e interrupção da procura, falha de ligação, duplo clique, conflito e validação dos contactos. E2E com API/PostgreSQL descartáveis cria um pedido anónimo real, verifica a fila da receção e o comprovativo, mede overflow móvel e acessibilidade. Teste PostgreSQL cobre explicitamente um dia de horário de verão.

## Aprovação, expiração e repetição

O POST público devolve 201 como pedido por verificar. Só a aprovação da receção reserva o horário; se estiver ocupado, devolve 409. A receção confirma o contacto e revê possíveis duplicados, escolhendo ficha existente ou nova, sem associação automática por nome/telefone.

Pedidos expiram ao fim de 24 horas ou no início pedido, se anterior; aprovação expirada devolve 409. A expiração cancela e audita sem enviar comunicações para contactos não verificados. Há no máximo dois pedidos ativos por telefone e 200 por gabinete, além dos limites por IP; verificação e criação são serializadas por gabinete. O limite considera equivalentes os formatos portugueses nacional e `+351`, incluindo os formatos antigos guardados com `351`/`00351`; números estrangeiros não são associados apenas por partilharem os últimos nove dígitos. A API rejeita dígitos Unicode e indicativos iniciados por zero. A representação dos pedidos válidos já existentes e o seu hash de idempotência mantêm-se estáveis.

Mesmo corpo/Idempotency-Key (até 64 caracteres) recupera o comprovativo, inclusive após aprovação; mesma chave com dados diferentes devolve 409. Conservação de comprovativos segue `Retention:IdempotencyDays` (30 por omissão). Página desativada ou sem licença responde 404. Não guardar contactos no localStorage.
