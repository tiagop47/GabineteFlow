# Marcação online — percurso público

O módulo comercial `OnlineBooking` é licenciado à organização. Cada gabinete configura a sua página, serviços, antecedência e janela de marcação; as permissões da equipa continuam independentes da licença. A página do gabinete está em `/g/:slug` e o formulário em `/marcar/:slug`, ambos fora da sessão operacional.

A partir da página pública, «Área de cliente» permite iniciar sessão por link enviado por email. «Fazer um pedido» usa o mesmo formulário e associa a submissão à conta autenticada. Em «Os meus pedidos» o cliente acompanha o serviço, o profissional, a data no fuso do gabinete e o estado atualizado pela receção. O percurso anónimo também está disponível pela página de marcação. Ver o [contrato da sessão](PACIENTES-ORGANIZACAO-API.md#sessão-da-área-do-paciente).

## Página pública do gabinete

`/g/:slug` usa o mesmo endereço, estado de ativação e licença da marcação online. Mostra nome, apresentação, destaques, serviços por categoria, equipa com fotografia publicada ou iniciais, máquinas, contactos e horário. As secções dependem dos dados e da configuração. Os contactos oferecem ligações de telefone, email e pesquisa de morada no OpenStreetMap. O rodapé inclui «Privacidade e cookies». A página distingue carregamento, indisponibilidade do endereço, erro de leitura e conteúdo em falta.

«Marcar consulta» abre `/marcar/:slug` e fica fixa na parte inferior em telemóvel quando a marcação está disponível. «Área de cliente» abre `/marcar/:slug/conta`. O formulário pré-seleciona `?servico=<id>` e/ou `?profissional=<id>` quando os identificadores estão nas listas públicas carregadas. Só consulta vagas depois de haver um serviço selecionado. O formulário e a Área de cliente têm ligação de regresso à página do gabinete.

### Perfil público e publicação

Em **Marcação online → Página pública do gabinete**, o Admin edita o perfil e escolhe as secções visíveis. `GET/PUT /api/online-booking/profile` exigem gabinete autorizado e licença `OnlineBooking` e respondem com `Cache-Control: no-store`. O PUT exige CSRF e os campos `showServices`, `showTeam`, `showEquipment`, `showContacts` e `version`. A leitura inicial devolve versão 0, textos nulos, destaques vazios e as secções de serviços, equipa e contactos ligadas. O primeiro PUT usa versão 0. Versão obsoleta ou criação concorrente devolve 412. Campos obrigatórios em falta ou valores inválidos devolvem 400.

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

1. Serviço: nome e duração reais do catálogo autorizado; pesquisa por nome quando há mais de cinco serviços, ignorando acentos.
2. Horário: preferência de profissional ou toda a equipa, seleção de dia, atalhos para os dias seguintes e horários agrupados em madrugada/manhã/tarde/noite no fuso do gabinete. Profissionais diferentes mantêm opções distintas à mesma hora.
3. Dados: nome, telemóvel, email opcional e consentimento específico para gerir/contactar sobre o pedido. Sem criação de conta de utilizador.
4. Revisão: serviço, profissional, data/horário e contactos antes do envio. É possível voltar e corrigir mantendo os dados. O telefone apresentado e o exemplo de preenchimento acompanham imediatamente alterações ao número e indicativo; rever novamente mostra os valores atuais que serão enviados, não uma cópia da primeira revisão.
5. Comprovativo: referência devolvida pelo servidor, detalhes e estado explícito «Aguarda confirmação». Pode guardar um ficheiro de texto local, sem dados de contacto. Não equivale a consulta confirmada nem a recibo de pagamento.

O resumo acompanha o percurso. A vaga só fica ocupada quando a receção aprova o pedido. A receção trata o pedido na fila existente e confirma por telefone. Não prometer confirmação automática ou entrega de SMS/email.

A barra de etapas indica a etapa atual e permite voltar às anteriores. Na Área de cliente, «Fazer um pedido» está junto ao título da lista, acima dos resultados; cada pedido mostra data, hora e estado por extenso. Ao mudar de página ou repetir a leitura, o foco volta à lista antes do carregamento. «Privacidade e cookies» abre e fecha no próprio ecrã, sem desviar o preenchimento do formulário.

### Aviso de privacidade e cookies

Em **Marcação online → Aviso de privacidade**, o Admin do gabinete guarda o aviso em texto simples, até 6000 caracteres. O aviso aparece em «Privacidade e cookies», antes dos campos de contacto na marcação e na Área de cliente. O próprio gabinete prepara e valida o texto para a instalação, incluindo a identidade e os contactos do responsável, finalidades e bases legais, destinatários e transferências, conservação, direitos e reclamação à CNPD. O formulário avisa se ainda falta guardar o texto. Em instalações existentes sem aviso, as páginas mostram uma indicação para pedir o aviso ao gabinete. Configure-o antes de divulgar a página ou tratar dados reais por estes percursos.

O serviço publica o texto pela página pública e por `GET /api/public/booking/{slug}/privacy`, com `Cache-Control: no-store`. O endpoint devolve apenas `{ privacyNotice }` para um endereço ativo e licenciado. A configuração usa o mesmo controlo de versão da página. Um cliente de API antigo que omite `privacyNotice` conserva o texto atual. Uma string vazia remove-o. A UI mostra o conteúdo como texto, incluindo quebras de linha.

A informação sobre o navegador cobre o cookie de segurança dos formulários, o cookie da Área de cliente e os ficheiros estáticos e página de indisponibilidade que o service worker pode guardar. Antes da abertura ao público, verificar a instalação no navegador, incluindo quaisquer integrações adicionadas pelo operador. Tecnologias não essenciais exigem avaliação e, quando aplicável, consentimento prévio. O aviso apoia a informação ao titular prevista no [artigo 13.º do RGPD](https://eur-lex.europa.eu/eli/reg/2016/679/oj?locale=pt); as bases legais e os contratos são definidos pela clínica e pelos prestadores conforme as responsabilidades de cada um. Ver a [nota da CNPD sobre cookies](https://www.cnpd.pt/media/x2zdus50/nota-informativa-cnpd_cookies_20210625.pdf).

### Cartões de disponibilidade e fotografias

Depois de escolher o serviço, a etapa Horário apresenta cartões da equipa com a primeira vaga do **dia consultado**, nome e fotografia pública, quando configurada. A data e as horas usam o fuso do gabinete; a vaga é calculada para a duração do serviço. Não é uma pesquisa ilimitada de dias futuros: a ação «Procurar disponibilidade nos próximos 7 dias» conserva o limite e o comportamento descritos abaixo. Os cartões e a lista de horas usam a mesma resposta agregada, sem chamadas de disponibilidade por pessoa. «Pedir este horário» conserva a pessoa e o instante ao entrar nos dados do pedido; não cria nem aprova uma consulta.

Os cartões distinguem carregamento, erro e ausência de vagas. Durante carga/erro não apresentam horas antigas nem anunciam ausência de vagas. Uma leitura válida mostra a hora de consulta e «Atualizar horários», que repete apenas a leitura. Sem fotografia, ou se esta falhar, usam iniciais; não carregam imagens externas. A equipa publicável continua dependente dos perfis ativos e dos horários explicitamente disponibilizados: publicar uma fotografia não ativa um profissional ou um horário.

Em Marcação online, «Fotografia pública» abre a gestão da imagem de um profissional apto. A escolha é preparada localmente, com pré-visualização; guardar sem ativar «Mostrar fotografia na página pública» conserva a imagem privada. Pode substituir, retirar a publicação ou remover; remover só persiste ao guardar. Fechar com alterações pede confirmação. Uma falha conserva a edição; 412 impede regravar a versão antiga e permite fechar/reabrir para consultar a atual. Não há repetição automática de gravações.

JPEG/PNG/WebP até 10 MiB e 40 megapíxeis são reduzidos pelo browser para PNG até 640 × 640 e 160 KiB. O servidor verifica assinatura, chunks/CRC, dimensões, codificação RGB/RGBA de 8 bits sem entrelaçamento, tamanho descomprimido e filtros de linhas, e reencoda sem chunks de metadados/animação. Não aceita SVG, URLs arbitrárias ou ficheiros em disco público. O limite HTTP global mantém-se; o corpo JSON com base64 cabe nos 256 KiB existentes. O formato restrito segue a [estrutura PNG](https://www.w3.org/TR/png/).

`GET/PUT /api/online-booking/practitioners/{id}/photo` exigem Admin, gabinete autorizado e licença OnlineBooking; PUT exige CSRF. A leitura devolve `{ practitionerId, pngBase64, published, version }`; a escrita recebe `{ pngBase64, published, remove, version }`. `pngBase64=null` conserva a imagem; `remove=true` elimina-a e exige `published=false`. Versão obsoleta ou criação concorrente: 412. Identificador fora do gabinete: 404. Imagem inválida/publicação sem imagem: 400. Imagem, versão e auditoria técnica são gravadas atomicamente, sem imagem/nome de ficheiro na auditoria.

`PublicPractitioner.imageUrl` é opcional, relativo à própria API. `GET /api/public/booking/{slug}/images/{id}` devolve PNG apenas após revalidar endereço ativo, licença, profissional apto e publicação atual da imagem; caso contrário 404. Resposta `no-store` e `nosniff`; gestão também usa `no-store`. As imagens ficam em `OnlineBookingPhotos` na base da instalação, abrangidas pelo backup da base. A migration `20261115155815_OnlineBookingPhotos` existe e foi aplicada no gate de 15/11 em bases descartáveis. A aplicação à instância em produção faz parte do procedimento de atualização.

Provas locais e limites deste lote estão na coordenação: testes de componentes/serviços/HTTP com dados sintéticos não equivalem a persistência PostgreSQL, restauro, aceitação humana ou publicação em produção.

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
