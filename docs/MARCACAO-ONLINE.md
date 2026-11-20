# Marcação online — percurso público

`OnlineBooking` é licenciado à empresa. Cada gabinete configura página, serviços, antecedência e janela. As permissões da equipa são independentes da licença. `/g/:slug` e `/marcar/:slug` funcionam fora da sessão operacional.

A Área de cliente autentica por link de email. O mesmo formulário aceita pedidos anónimos ou associados à conta autenticada. «Os meus pedidos» mostra serviço, profissional, data no fuso do gabinete e estado. [Contrato da sessão](PACIENTES-ORGANIZACAO-API.md#sessão-da-área-do-paciente).

## Página pública do gabinete

`/g/:slug` usa o mesmo endereço, estado de ativação e licença da marcação online. Mostra nome, apresentação, destaques, serviços por categoria, equipa com fotografia publicada ou iniciais, máquinas, contactos e horário. As secções dependem dos dados e da configuração. Os contactos oferecem ligações de telefone, email e pesquisa de morada no OpenStreetMap. O rodapé inclui «Privacidade e cookies». A página distingue carregamento, indisponibilidade do endereço, erro de leitura e conteúdo em falta.

«Marcar consulta» abre `/marcar/:slug` e fica fixa na parte inferior em telemóvel quando a marcação está disponível. «Área de cliente» abre `/marcar/:slug/conta`. O formulário pré-seleciona `?servico=<id>` e/ou `?profissional=<id>` quando os identificadores estão nas listas públicas carregadas. Só consulta vagas depois de haver um serviço selecionado. O formulário e a Área de cliente têm ligação de regresso à página do gabinete.

### Perfil público e publicação

Em **Marcação online → Página pública do gabinete**, o Admin edita o perfil e escolhe as secções visíveis. `GET/PUT /api/online-booking/profile` exigem política `Admin`, gabinete autorizado e licença `OnlineBooking` e respondem com `Cache-Control: no-store`. O PUT exige CSRF e os campos `showServices`, `showTeam`, `showEquipment`, `showContacts` e `version`. A leitura inicial devolve versão 0, textos nulos, destaques vazios e as secções de serviços, equipa e contactos ligadas. O primeiro PUT usa versão 0. Versão obsoleta ou criação concorrente devolve 412. Campos obrigatórios em falta ou valores inválidos devolvem 400.

Os campos opcionais em texto simples são `tagline` (120 caracteres), `about` (2000), `addressLine` (200), `postalCode` (20), `city` (100), `phone` (30), `email` (200) e `openingHours` (500). O telefone exige pelo menos um algarismo e aceita espaços e os sinais `+ ( ) -`. O email é validado. `highlights` aceita até seis destaques de 1 a 80 caracteres. O perfil tem gravação e versão próprias.

Em **Configuração → Máquinas**, «Mostrar na página pública» controla `published` (desligado por omissão) e `publicDescription` aceita até 300 caracteres. A homepage só inclui máquinas ativas e publicadas do próprio gabinete quando a secção está ligada. Os cartões apresentam nome e descrição, sem fotografia ou pesquisa de vagas por máquina.

### Resposta pública

`GET /api/public/booking/{slug}/home` é anónimo, usa o limite `public-booking` e responde com `Cache-Control: no-store`. Um endereço inválido, desconhecido, desativado ou sem licença devolve 404. A resposta inclui `clinicName`, `slug`, `timeZone`, `tagline`, `about`, `intro` (da configuração de marcação), `highlights` e `bookingAvailable`, mais as seguintes secções.

| Campo | Conteúdo publicado |
| --- | --- |
| `services` | Serviços ativos da seleção pública, com `id`, `name`, `durationMinutes`, `description` e `category`. |
| `team` | Profissionais aptos para marcação, com `id`, `name` e `imageUrl` opcional. |
| `equipment` | Máquinas ativas e publicadas, com `id`, `name` e `description`. |
| `contacts` | `addressLine`, `postalCode`, `city`, `phone`, `email` e `openingHours` do perfil do gabinete. |

O servidor devolve listas vazias para secções ocultas e `contacts: null` se os contactos estiverem ocultos ou vazios. `bookingAvailable` indica que existe pelo menos um serviço público ativo e um profissional apto, mesmo com as respetivas secções ocultas. A resposta exclui preços, pacientes, consultas, notas e contactos de funcionários. Os endpoints anónimos em `/api/public` estão isentos da exigência de alterar a palavra-passe da sessão operacional (`PasswordChangeRequired`) e mantêm as suas regras de acesso e limites.

## Experiência do cliente

1. Serviço e duração do catálogo público, pesquisáveis por nome sem acentos quando há mais de cinco serviços.
2. Profissional ou toda a equipa e seleção de dia e hora no fuso do gabinete. Pessoas diferentes podem ter vagas à mesma hora.
3. Nome, telemóvel, email opcional e consentimento para gerir e contactar sobre o pedido. O percurso anónimo não cria conta.
4. Revisão dos dados atuais de serviço, horário e contacto, com possibilidade de voltar e corrigir.
5. Comprovativo «Aguarda confirmação» com referência, exportável como texto sem contactos.

O resumo acompanha o percurso. Na fila existente, a receção aprova e confirma por telefone. Só a aprovação ocupa a vaga. Sem confirmação automática ou promessa de entrega de SMS/email.

A barra de etapas permite voltar às anteriores. Na Área de cliente, o foco regressa à lista antes de paginar ou repetir a leitura. «Privacidade e cookies» abre no próprio ecrã.

### Aviso de privacidade e cookies

Em **Marcação online → Aviso de privacidade**, o Admin do gabinete guarda o aviso em texto simples, até 6000 caracteres. O aviso aparece em «Privacidade e cookies», antes dos campos de contacto na marcação e na Área de cliente. O próprio gabinete prepara e valida o texto para a instalação, incluindo a identidade e os contactos do responsável, finalidades e bases legais, destinatários e transferências, conservação, direitos e reclamação à CNPD. O formulário avisa se ainda falta guardar o texto. Em instalações existentes sem aviso, as páginas mostram uma indicação para pedir o aviso ao gabinete. Configure-o antes de divulgar a página ou tratar dados reais por estes percursos.

O serviço publica o texto pela página pública e por `GET /api/public/booking/{slug}/privacy`, com `Cache-Control: no-store`. O endpoint devolve apenas `{ privacyNotice }` para um endereço ativo e licenciado. A configuração usa o mesmo controlo de versão da página. Um cliente de API antigo que omite `privacyNotice` conserva o texto atual. Uma string vazia remove-o. A UI mostra o conteúdo como texto, incluindo quebras de linha.

A informação sobre o navegador cobre o cookie de segurança dos formulários, o cookie da Área de cliente e os ficheiros estáticos e página de indisponibilidade que o service worker pode guardar. Antes da abertura ao público, verificar a instalação no navegador, incluindo quaisquer integrações adicionadas pelo operador. Tecnologias não essenciais exigem avaliação e, quando aplicável, consentimento prévio. O aviso apoia a informação ao titular prevista no [artigo 13.º do RGPD](https://eur-lex.europa.eu/eli/reg/2016/679/oj?locale=pt); as bases legais e os contratos são definidos pela clínica e pelos prestadores conforme as responsabilidades de cada um. Ver a [nota da CNPD sobre cookies](https://www.cnpd.pt/media/x2zdus50/nota-informativa-cnpd_cookies_20210625.pdf).

### Cartões de disponibilidade e fotografias

Após escolher o serviço, os cartões mostram a primeira vaga do dia consultado, com profissional e fotografia ou iniciais. Usam a mesma leitura agregada da lista de horas, no fuso do gabinete e para toda a duração do serviço. «Pedir este horário» conserva profissional e instante para o formulário.

Os cartões distinguem carga, erro e ausência de vagas. A leitura válida indica a hora da consulta e «Atualizar horários» repete só a leitura. Informação antiga fica identificada. Publicar uma fotografia não ativa profissional ou horário.

Em Marcação online, «Fotografia pública» gere a imagem de um profissional apto. Preparação e pré-visualização locais. Publicação exige ativar «Mostrar fotografia na página pública». Substituição, retirada e remoção persistem ao guardar. Fechar com alterações pede confirmação. Falhas conservam a edição, sem repetição automática. Em 412, fechar/reabrir para obter a versão atual.

JPEG/PNG/WebP até 10 MiB e 40 megapíxeis são reduzidos pelo browser para PNG até 640 × 640 e 160 KiB. O servidor verifica assinatura, chunks/CRC, dimensões, codificação RGB/RGBA de 8 bits sem entrelaçamento, tamanho descomprimido e filtros de linhas, e reencoda sem chunks de metadados/animação. Não aceita SVG, URLs arbitrárias ou ficheiros em disco público. O limite HTTP global mantém-se; o corpo JSON com base64 cabe nos 256 KiB existentes. O formato restrito segue a [estrutura PNG](https://www.w3.org/TR/png/).

`GET/PUT /api/online-booking/practitioners/{id}/photo` exigem Admin, gabinete autorizado e licença OnlineBooking; PUT exige CSRF. A leitura devolve `{ practitionerId, pngBase64, published, version }`; a escrita recebe `{ pngBase64, published, remove, version }`. `pngBase64=null` conserva a imagem; `remove=true` elimina-a e exige `published=false`. Versão obsoleta ou criação concorrente: 412. Identificador fora do gabinete: 404. Imagem inválida/publicação sem imagem: 400. Imagem, versão e auditoria técnica são gravadas atomicamente, sem imagem/nome de ficheiro na auditoria.

`PublicPractitioner.imageUrl` é opcional, relativo à própria API. `GET /api/public/booking/{slug}/images/{id}` devolve PNG apenas após revalidar endereço ativo, licença, profissional apto e publicação atual da imagem; caso contrário 404. Resposta `no-store` e `nosniff`; gestão também usa `no-store`. As imagens ficam em `OnlineBookingPhotos` na base da instalação, abrangidas pelo backup da base.

Cartões e fotografias de máquinas (Lote 2) seguem as mesmas restrições de publicação e armazenamento interno; ver [critérios de aceitação](ESTADO-PRODUTO.md#épico-plataforma-multi-instância-e-presença-pública) e [Máquinas](SCHEDULING.md#máquinas).

## Contrato e limites

`GET/PUT /api/online-booking/settings` exigem Admin no gabinete e licença `OnlineBooking`. GET devolve 204 sem configuração. PUT exige CSRF. Recebe `{ enabled, slug, minNoticeHours, maxDaysAhead, serviceIds, intro, version, privacyNotice? }`. Uma versão obsoleta numa configuração existente devolve 412. `minNoticeHours` aceita 0–168, `maxDaysAhead` 1–180, `serviceIds` até 100 serviços e `intro` até 300 caracteres. O slug tem 3–60 caracteres (`a–z`, `0–9` e hífen), começando e terminando com letra ou algarismo.

`GET /api/online-booking/readiness` é autenticado, só Admin e licenciado, com `Cache-Control: no-store`. Lista profissionais aptos e profissionais ativos indisponíveis para publicação, apenas do gabinete autorizado. Um profissional apto está ativo, não está associado a colaborador inativo e tem disponibilidade semanal explicitamente ativada com intervalos. Ausências e ocupação são verificadas na pesquisa, não são uma garantia de vagas no diagnóstico.

A configuração reutiliza o editor de Horários e atualiza o diagnóstico após guardar. Ativação exige pelo menos um profissional apto (API devolve 400 e a UI bloqueia). Página ativa que perca a equipa apta mostra indisponibilidade temporária, sem pesquisa de dias. Sem publicação automática de horários fictícios. [Horários e marcações manuais](SCHEDULING.md).

Percurso público: `GET /api/public/booking/{slug}`, `GET .../slots`, `POST .../requests`, com os DTOs existentes. Sem preços, dados de pacientes, motivos de ocupação, notas internas ou chamadas novas a fornecedores.

«Procurar disponibilidade nos próximos 7 dias» é uma ação explícita: consulta sequencialmente até sete dias depois do dia selecionado, respeita o limite configurado, termina na primeira vaga ou erro e nunca se repete automaticamente. Se não houver vagas, avança até ao último dia efetivamente consultado e permite nova ação. Um erro de API é apresentado como erro, não como ausência de vagas. A página não consulta disponibilidade antes de escolher o serviço.

Ao mudar dia/profissional/serviço, a pesquisa anterior é cancelada e respostas antigas não substituem a escolha atual. Destruir o componente cancela as subscrições. A validação definitiva de concorrência continua no servidor.

Duplo clique é bloqueado durante o envio. Uma repetição manual do mesmo corpo conserva a chave `Idempotency-Key`; alterações ao corpo geram outra chave. Não há repetição automática de escritas. Em 409, recarregam-se os horários e conserva-se o contacto para escolher novamente; o erro fica visível. A chave do cliente não substitui a autoridade transacional do servidor nem garante recuperação automática após recarregar/fechar o browser. Não se guardam contactos em localStorage.

As fronteiras do dia são calculadas no fuso do gabinete e convertidas para UTC antes de chegar às queries PostgreSQL, incluindo dias com horário de verão.

## Aprovação, expiração e repetição

O POST público devolve 201 como pedido por verificar. `POST /api/online-booking/requests/{id}/approve` exige CSRF e `If-Match` válido (428 se faltar ou for inválido). A aprovação está reservada a Admin ou Reception do gabinete. Devolve 200 com a consulta e o ETag atualizado. Aceita corpo opcional com `{ existingPatientId? }`. A receção confirma o contacto e revê duplicados. Só a aprovação reserva o horário (409 se ocupado).

Pedidos expiram ao fim de 24 horas ou no início pedido, se anterior; aprovação expirada devolve 409. A expiração cancela e audita sem enviar comunicações para contactos não verificados. Há no máximo dois pedidos ativos por telefone e 200 por gabinete, além dos limites por IP; verificação e criação são serializadas por gabinete. O limite considera equivalentes os formatos portugueses nacional e `+351`, incluindo os formatos antigos guardados com `351`/`00351`; números estrangeiros não são associados apenas por partilharem os últimos nove dígitos. A API rejeita dígitos Unicode e indicativos iniciados por zero. A representação dos pedidos válidos já existentes e o seu hash de idempotência mantêm-se estáveis.

Mesmo corpo/Idempotency-Key (até 64 caracteres) recupera o comprovativo, inclusive após aprovação; mesma chave com dados diferentes devolve 409. Conservação de comprovativos segue `Retention:IdempotencyDays` (30 por omissão). Página desativada ou sem licença responde 404.
