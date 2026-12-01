# Marcação online — percurso público

`OnlineBooking` é licenciado à empresa. Cada gabinete configura página, serviços, antecedência e janela. As permissões da equipa são independentes da licença. `/g/:slug` e `/marcar/:slug` funcionam fora da sessão operacional.

A Área de cliente autentica por link de email. Os percursos públicos de leitura — `/g/:slug` e `/marcar/:slug` com serviços, equipa, horários e o texto de privacidade — continuam acessíveis a visitantes anónimos, mas o envio do pedido exige sessão autenticada: `POST /api/patient-portal/session/{slug}/requests` e o alias `POST /api/public/booking/{slug}/requests` devolvem 401 a anónimos. «Os meus pedidos» mostra serviço, profissional, data no fuso do gabinete e estado. [Contrato da sessão](PACIENTES-ORGANIZACAO-API.md#sessão-da-área-do-paciente).

Quem começa a marcação sem sessão escolhe o serviço e o horário e, antes de qualquer campo de contacto, entra ou cria conta na Área de cliente para retomar o pedido. O formulário só aparece com sessão confirmada, porque os contactos não são guardados no rascunho. Se a sessão terminar, os contactos são apagados e o passo volta a pedir a entrada. Na retoma, o formulário transporta um `bookingResume` opaco — base64url, até 320 caracteres, sem dados pessoais nem tokens — preservado em `?retomar=` na marcação e em `#link=...&resume=...` no link do email. Com sessão, `GET /api/patient-portal/session/{slug}` devolve `{ token, contact }` com `Cache-Control: no-store`. O contacto inclui o email verificado e, só enquanto houver pedido pendente por verificar do próprio titular, o nome e telefone desse pedido.

## Página pública do gabinete

`/g/:slug` usa o mesmo endereço e licença da marcação online. Por omissão, segue a ativação da marcação. O líder pode escolher publicar ou ocultar a página explicitamente. Mostra nome, imagem de capa (quando existe), apresentação, destaques, novidades, serviços por categoria, equipa com fotografia publicada ou iniciais, máquinas, contactos e horário. As secções dependem dos dados e da configuração. Os contactos oferecem ligações de telefone, email e direções para a morada no Google Maps, através de um cartão com ilustração local. O rodapé inclui «Privacidade e cookies». A página distingue carregamento, indisponibilidade do endereço, erro de leitura e conteúdo em falta.

«Marcar» abre `/marcar/:slug` e fica fixa na parte inferior em telemóvel quando a marcação está disponível. «Área de cliente» abre `/marcar/:slug/conta`. O formulário pré-seleciona `?servico=<id>` e/ou `?profissional=<id>` quando os identificadores estão nas listas públicas carregadas. Só consulta vagas depois de haver um serviço selecionado. O formulário e a Área de cliente têm ligação de regresso à página do gabinete.

Os endereços `/g/:slug` e `/marcar/:slug` são servidos pela API com o `index.html` da SPA; os crawlers não executam JavaScript, por isso a API injeta no HTML, no servidor, `<title>` com o nome público do gabinete, `meta description` com a introdução pública e as etiquetas Open Graph/Twitter (`og:image` e `twitter:image` com `summary_large_image` quando existe imagem pública — na homepage a imagem de capa tem prioridade sobre as fotografias da equipa). Todos os valores são codificados em HTML e o HTML resultante fica em cache por 30 segundos, por origem. Só entram dados do contrato público; um endereço desconhecido, desativado ou sem licença devolve HTTP 404 com uma página amigável em PT-PT e sem dados do gabinete. O HTML da página pública, da marcação e da Área de cliente é servido sem o manifesto de instalação. As páginas públicas não registam o service worker nem oferecem instalar a aplicação. Se o navegador já tiver o worker da aplicação interna, as navegações públicas seguem diretamente para a rede. Quando a leitura dos dados falha (por exemplo, base de dados indisponível), a rota responde sempre HTML: uma página estática «Serviço temporariamente indisponível» em PT-PT, sem dados do gabinete e sem cache — HTTP 503 com `Retry-After: 1` quando a falha é transitória de persistência, HTTP 500 nos restantes casos — em vez de `application/problem+json`, para que o visitante receba uma página e não um erro técnico.

### Perfil público e publicação

Em **Marcação online**, os separadores «Regras e privacidade», «Serviços e equipa», «Página pública» e «Novidades» mantêm o contexto na ligação do ecrã. As alterações em edição ficam disponíveis enquanto se alterna entre separadores. «Guardar alterações» grava em conjunto as regras e os serviços selecionados. «Guardar página pública» grava o perfil separadamente.

Em **Marcação online → Página pública do gabinete**, o Admin edita o perfil e escolhe as secções visíveis. `GET/PUT /api/online-booking/profile` exigem política `Admin`, gabinete autorizado e licença `OnlineBooking` e respondem com `Cache-Control: no-store`. O PUT exige CSRF e os campos `showServices`, `showTeam`, `showEquipment`, `showContacts` e `version`. A leitura inicial devolve versão 0, textos nulos, destaques vazios e as secções de serviços, equipa e contactos ligadas. O primeiro PUT usa versão 0. Versão obsoleta ou criação concorrente devolve 412. Campos obrigatórios em falta ou valores inválidos devolvem 400.

Os campos opcionais em texto simples são `tagline` (120 caracteres), `about` (2000), `addressLine` (200), `postalCode` (20), `city` (100), `phone` (30), `email` (200) e `openingHours` (500). O telefone exige pelo menos um algarismo e aceita espaços e os sinais `+ ( ) -`. O email é validado. `highlights` aceita até seis destaques de 1 a 80 caracteres. O perfil tem gravação e versão próprias.

Em **Configuração → Máquinas**, «Mostrar na página pública» controla `published` (desligado por omissão) e `publicDescription` aceita até 300 caracteres. A homepage só inclui máquinas ativas e publicadas do próprio gabinete quando a secção está ligada. Os cartões apresentam nome, descrição e fotografia publicada. Ver a [próxima vaga estimada por máquina](#próxima-vaga-estimada-por-máquina).

### Qualidade da página pública

No topo de **Marcação online** surge o cartão «Qualidade da página pública», calculado no frontend com os dados já carregados pela página (sem endpoints novos). Cada ponto mostra o estado OK, Recomendado ou Em falta, um texto curto e uma ligação «Corrigir» que muda de separador e faz scroll até ao campo; nos pontos OK a ligação aparece como «Editar» discreto. Os itens estão ordenados por estado: Em falta, Recomendado, OK e, no fim, os que não se aplicam. Os pontos essenciais são imagem de capa, frase de apresentação (20–120 caracteres), morada completa, telefone ou email público, horário de funcionamento, aviso de privacidade, pelo menos um serviço online com descrição e, quando há máquinas publicadas, estes com fotografia e descrição pública (falhas parciais ficam como recomendação); fotografia da equipa e destaques contam como recomendações. O marcador «x de y pontos essenciais» e a barra de progresso refletem só os itens aplicáveis; com tudo essencial concluído surge «Pronta a publicar». A verificação não bloqueia a publicação: ao ativar a página com pontos essenciais em falta, uma confirmação lista-os e permite «Publicar mesmo assim». O botão «Pré-visualizar página» abre `/g/:slug` num separador novo.

Os uploads avisam no cliente quando a imagem fica abaixo do recomendado, lendo as dimensões antes de enviar: a capa pede 16:9 com mínimo de 1600×900 px; as fotografias de equipamentos pedem 4:3 ou 16:9, mínimo de 1200 px de largura, luz natural e sem pessoas.

### Entrada do cliente e novidades

`/g/:slug` é a entrada habitual no ambiente de cliente do estabelecimento. Na mesma experiência, um visitante vê as novidades publicadas, informação do espaço e as ações de marcação e entrada na conta. Com uma sessão válida para o estabelecimento, a entrada apresenta também as ações da Área de cliente e os pedidos do próprio cliente. As ligações existentes de marcação e conta continuam válidas.

O líder do gabinete gere **Novidades** no editor da página inicial. A primeira versão permite criar e editar rascunhos de texto, pré-visualizar, publicar e retirar publicações. A página mostra as novidades publicadas do próprio estabelecimento, ordenadas da mais recente para a mais antiga. A gestão exige autorização no servidor para o gabinete. Rascunhos e publicações retiradas ficam fora das respostas públicas. O editor do perfil e os destaques existentes continuam disponíveis.

Suspender novos pedidos retira a ação de marcação e mantém a página de um estabelecimento que escolheu continuar publicado. Despublicar a própria página retira-a. Os indicadores de utilização de máquinas seguem o [contrato Fitness](#utilização-de-máquinas-na-área-de-cliente-fitness). A leitura dos pedidos autentica e valida a sessão no servidor separadamente da página pública. Terminar sessão ou substituí-la noutro separador limpa o resumo e invalida as leituras anteriores.

Provar no navegador os percursos de visitante, sessão expirada e cliente autenticado, a 390/1024/1440 px. Nos testes HTTP, provar publicação e retirada, exclusão de rascunhos, isolamento de gabinetes e ausência de dados privados nas respostas anónimas. Distinguir disponibilidade futura para marcação de utilização atual de máquinas.

### Resposta pública

`GET /api/public/booking/{slug}/home` é anónimo, usa o limite `public-booking` e responde com `Cache-Control: no-store`. Um endereço inválido, desconhecido, despublicado ou sem licença devolve 404. A resposta inclui `clinicName`, `slug`, `timeZone`, `tagline`, `about`, `intro` (da configuração de marcação), `highlights`, `bookingAvailable` e `bookingPaused`, mais as seguintes secções.

| Campo       | Conteúdo publicado                                                                                   |
| ----------- | ---------------------------------------------------------------------------------------------------- |
| `news`      | Novidades publicadas, da mais recente para a mais antiga, com `id`, `title`, `body` e `publishedAt`. |
| `services`  | Serviços ativos da seleção pública, com `id`, `name`, `durationMinutes`, `description` e `category`. |
| `team`      | Profissionais aptos para marcação, com `id`, `name` e `imageUrl` opcional.                           |
| `equipment` | Máquinas ativas e publicadas, com `id`, `name` e `description`.                                      |
| `contacts`  | `addressLine`, `postalCode`, `city`, `phone`, `email` e `openingHours` do perfil do gabinete.        |

O servidor devolve listas vazias para secções ocultas e `contacts: null` se os contactos estiverem ocultos ou vazios. `bookingAvailable` exige marcação ativa, pelo menos um serviço público ativo e um profissional apto, mesmo com as respetivas secções ocultas. `bookingPaused` indica que a página continua publicada com a marcação desativada. A resposta exclui preços, pacientes, consultas, notas, contactos de funcionários e dados da sessão do portal. Os endpoints anónimos em `/api/public` estão isentos da exigência de alterar a palavra-passe da sessão operacional (`PasswordChangeRequired`) e mantêm as suas regras de acesso e limites.

### Escolha de loja (/lojas)

Numa instalação com vários gabinetes, `/lojas` apresenta a página unificada da empresa: serviços, equipamentos, equipa, novidades (mais recentes primeiro) e localizações/contactos dos estabelecimentos ativos com página publicada (`PagePublished ?? Enabled`). O cabeçalho fixo mostra o nome da empresa, ligações para as secções disponíveis, «Área da equipa» e «Marcar» quando existe marcação disponível. O rodapé mantém «Área da equipa» para `/entrar`.

O filtro «Zona» usa os nomes dos estabelecimentos, começa em «Todas as zonas» e sincroniza a seleção em `?zona=<slug>`, incluindo voltar/avançar no navegador. Uma zona desconhecida mostra todas. Os chips deslizam horizontalmente em telemóvel e quebram linha no desktop. Na vista conjunta, os conteúdos identificam o estabelecimento; os botões abrem `/marcar/:slug` com `?servico=<id>` ou `?profissional=<id>`, conforme o cartão. Os contactos respeitam a publicação de cada zona e oferecem telefone, email, horário e «Ver página» para `/g/:slug`. A marcação suspensa não oferece «Marcar».

`GET /api/public/home` é anónimo, usa o limite `public-booking` e `Cache-Control: no-store`. Devolve `{ companyName, zones }`, com uma projeção `PublicHomePage` por estabelecimento publicado; secções ocultas continuam vazias e contactos ocultos continuam nulos. Sem empresa resolvida, estabelecimentos ativos ou licença `OnlineBooking`, devolve `{ companyName: "", zones: [] }`. O nome vem da empresa instalada, com fallback para o primeiro gabinete. Com uma só zona publicada, `/lojas` substitui a entrada do histórico por `/g/:slug`, sem mostrar filtros. Com várias, `hasOtherStores` é verdadeiro em cada zona.

`GET /api/public/stores` conserva o contrato `{ stores: [...] }` com `slug`, `name`, `addressLine`, `postalCode`, `city`, `phone` (só com `ShowContacts`), `coverImageUrl` e `bookingEnabled`, o acesso anónimo, o limite e `no-store`. Cada `/g/:slug` mantém «Outros locais» e o seletor de estabelecimento no cabeçalho, que só consulta esta lista ao abrir. Na marcação, o seletor deixa de aparecer ao fechar se não houver alternativas. Escape e clique fora fecham a lista e devolvem o foco; escolher preserva `/g/:slug` ou `/marcar/:slug`. O HTML de `/lojas` mantém as etiquetas de pré-visualização estáticas. A raiz `/` sem sessão redireciona para `/lojas` quando existe pelo menos uma loja publicada (e para `/entrar` caso contrário); com sessão mantém o fluxo da equipa para `/hoje`.

## Experiência do cliente

1. Serviço e duração do catálogo público, pesquisáveis por nome sem acentos quando há mais de cinco serviços.
2. Profissional ou toda a equipa e seleção de dia e hora no fuso do gabinete. Pessoas diferentes podem ter vagas à mesma hora.
3. Identificação na Área de cliente por link de email. A sessão preenche os contactos disponíveis e, quando são suficientes, abre a revisão com «A marcar como», o nome do cliente e o ícone «Terminar sessão». «Alterar dados» edita os contactos deste pedido. Sem sessão, os campos ficam visíveis e a ligação à Área de cliente preserva o serviço e horário em `retomar`. Se a sessão terminar durante a marcação, os contactos e o consentimento são retirados e a seleção mantém-se. Os contactos ficam apenas em memória. O envio exige nome, telemóvel, consentimento e sessão confirmada e fica associado à conta autenticada.
4. Revisão dos dados atuais de serviço, horário e contacto, com possibilidade de voltar e corrigir.
5. Comprovativo «Aguarda confirmação» com referência, exportável como texto sem contactos.

O resumo acompanha o percurso. Na fila existente, a receção aprova e confirma por telefone. Só a aprovação ocupa a vaga. Sem confirmação automática ou promessa de entrega de SMS/email.

Abaixo de 640 px, o catálogo mostra os três primeiros serviços e permite expandir a lista em «Ver todos». A pesquisa mostra todos os resultados. No passo «Horário», a barra «Próxima vaga» usa o primeiro horário da pesquisa atual por ordem cronológica. «Marcar» seleciona esse horário e abre o passo de identificação.

A barra de etapas permite voltar às anteriores. Após o envio, o foco passa para o título do comprovativo. «Copiar referência» copia apenas a referência do pedido e dá indicação de cópia manual se a área de transferência estiver indisponível.

Na Área de cliente, o estado de cada pedido aparece na linha do serviço, antes das ações. «Atualizar pedidos» consulta a página atual. Se a atualização falhar, a lista identifica a última leitura da mesma página e permite repetir. Ao mudar de página ou perder a sessão, os dados anteriores são retirados. O foco regressa ao título da lista antes da leitura. Uma falha temporária ao verificar a sessão permite repetir essa verificação. Se a sessão estiver inválida ou tiver terminado, a Área de cliente apresenta o pedido de um novo link. «Privacidade e cookies» abre no próprio ecrã.

### Aviso de privacidade e cookies

Em **Marcação online → Aviso de privacidade**, o Admin do gabinete guarda o aviso em texto simples, até 6000 caracteres. O aviso aparece em «Privacidade e cookies», antes dos campos de contacto: na marcação com sessão e, sem sessão, antes do email na Área de cliente. O próprio gabinete prepara e valida o texto para a instalação, incluindo a identidade e os contactos do responsável, finalidades e bases legais, destinatários e transferências, conservação, direitos e reclamação à CNPD. O formulário avisa se ainda falta guardar o texto. Em instalações existentes sem aviso, as páginas mostram uma indicação para pedir o aviso através dos contactos da página inicial. Configure-o antes de divulgar a página ou tratar dados reais por estes percursos.

O serviço publica o texto pela página pública e por `GET /api/public/booking/{slug}/privacy`, com `Cache-Control: no-store`. O endpoint devolve apenas `{ privacyNotice }` para um endereço ativo e licenciado. A configuração usa o mesmo controlo de versão da página. Um cliente de API antigo que omite `privacyNotice` conserva o texto atual. Uma string vazia remove-o. A UI mostra o conteúdo como texto, incluindo quebras de linha.

A informação sobre o navegador cobre o cookie de segurança dos formulários, o cookie da Área de cliente e os ficheiros estáticos e página de indisponibilidade que o service worker pode guardar. Antes da abertura ao público, verificar a instalação no navegador, incluindo quaisquer integrações adicionadas pelo operador. Tecnologias não essenciais exigem avaliação e, quando aplicável, consentimento prévio. O aviso apoia a informação ao titular prevista no [artigo 13.º do RGPD](https://eur-lex.europa.eu/eli/reg/2016/679/oj?locale=pt); as bases legais e os contratos são definidos pela clínica e pelos prestadores conforme as responsabilidades de cada um. Ver a [nota da CNPD sobre cookies](https://www.cnpd.pt/media/x2zdus50/nota-informativa-cnpd_cookies_20210625.pdf).

### Utilização de máquinas na Área de cliente (Fitness)

O endpoint `GET /api/public/patient-portal/{slug}/equipment` exige uma sessão válida da Área de cliente, email confirmado e acesso ao gabinete com licença de marcação online ativa. A resposta usa `Cache-Control: no-store`.

Em «Equipamentos do gabinete», a Área de cliente mostra fotografias, estado, utilização agregada e serviços com duração. «Marcar com esta máquina» abre a marcação com o serviço escolhido, quando existe, e fica indisponível durante a manutenção. Uma lista vazia ou indisponível por falta de acesso é omitida. Uma falha temporária permite repetir a consulta. «Terminar sessão» fica no cabeçalho e retira os equipamentos e a seleção de serviço da Área de cliente.

A API lista máquinas ativas e publicadas do gabinete, com estado de manutenção, fotografia quando publicada e serviços associados disponíveis na marcação online. Calcula a percentagem agregada entre o início do sexto dia anterior e o momento do pedido, no fuso horário do gabinete. Os níveis são baixo (menos de 35%), moderado (35% a 70%) e alto (mais de 70%). Em manutenção ou sem horário disponível, a percentagem é nula e o nível é indisponível. A resposta indica quando os dados foram gerados e omite contagens, dados de pacientes e marcações individuais. A página pública só recebe informação de catálogo.

Antes de iniciar a recolha, o aviso de privacidade da instalação deve descrever a finalidade de análise interna dos padrões de utilização do sistema. Se houver tratamento de dados pessoais, identificar as categorias recolhidas, a base legal aplicável, a conservação, os destinatários com acesso e os direitos dos titulares. Limitar a recolha ao necessário e privilegiar métricas agregadas. A confirmação do email serve para verificar o acesso à conta. A base legal da análise interna é definida separadamente pelo responsável pelo tratamento.

Texto-base para adaptar ao aviso da instalação quando este tratamento estiver ativo:

> Utilizamos dados de utilização do sistema para analisar internamente como são usadas as suas funcionalidades, identificar padrões de utilização e orientar melhorias. Privilegiamos indicadores agregados e limitamos a recolha aos dados necessários para esta finalidade.

### Cartões de disponibilidade e fotografias

Após escolher o serviço, os cartões mostram a primeira vaga do dia consultado, com profissional e fotografia ou iniciais. Usam a mesma leitura agregada da lista de horas, no fuso do gabinete e para toda a duração do serviço. «Pedir este horário» conserva profissional e instante para o formulário.

Os cartões distinguem carga, erro e ausência de vagas. A leitura válida indica a hora da consulta e «Atualizar horários» repete só a leitura. Informação antiga fica identificada. Publicar uma fotografia não ativa profissional ou horário.

Em Marcação online, «Fotografia pública» gere a imagem de um profissional apto. Preparação e pré-visualização locais. Publicação exige ativar «Mostrar fotografia na página pública». Substituição, retirada e remoção persistem ao guardar. Fechar com alterações pede confirmação. Falhas conservam a edição, sem repetição automática. Em 412, fechar/reabrir para obter a versão atual.

JPEG/PNG/WebP até 10 MiB e 40 megapíxeis são reduzidos pelo browser para PNG até 640 × 640 e 160 KiB. O servidor verifica assinatura, chunks/CRC, dimensões, codificação RGB/RGBA de 8 bits sem entrelaçamento, tamanho descomprimido e filtros de linhas, e reencoda sem chunks de metadados/animação. Não aceita SVG, URLs arbitrárias ou ficheiros em disco público. O limite HTTP global mantém-se; o corpo JSON com base64 cabe nos 256 KiB existentes. O formato restrito segue a [estrutura PNG](https://www.w3.org/TR/png/).

`GET/PUT /api/online-booking/practitioners/{id}/photo` exigem Admin, gabinete autorizado e licença OnlineBooking; PUT exige CSRF. A leitura devolve `{ practitionerId, pngBase64, published, version }`; a escrita recebe `{ pngBase64, published, remove, version }`. `pngBase64=null` conserva a imagem; `remove=true` elimina-a e exige `published=false`. Versão obsoleta ou criação concorrente: 412. Identificador fora do gabinete: 404. Imagem inválida/publicação sem imagem: 400. Imagem, versão e auditoria técnica são gravadas atomicamente, sem imagem/nome de ficheiro na auditoria.

`PublicPractitioner.imageUrl` é opcional, relativo à própria API. `GET /api/public/booking/{slug}/images/{id}` devolve PNG apenas após revalidar endereço ativo, licença, profissional apto e publicação atual da imagem; caso contrário 404. Resposta `no-store` e `nosniff`; gestão também usa `no-store`. As imagens ficam em `OnlineBookingPhotos` na base da instalação, abrangidas pelo backup da base.

### Próxima vaga estimada por máquina

`GET /api/public/booking/{slug}/equipment-availability` segue as regras de endereço, licença, 404 e limite `public-booking` da pesquisa de vagas. Exige a marcação online ativa e responde `no-store`. Devolve apenas máquinas ativas e publicadas com `{ equipmentId, name, imageUrl, inMaintenance, nextFreeStartsAtUtc, serviceId }`. Nunca inclui nomes de clientes ou profissionais, contagens ou identificadores de marcações. Para cada serviço publicado da máquina, a resposta procura hoje, no fuso do gabinete, a primeira vaga com horários publicados, antecedência, limpeza e ocupação iguais aos da pesquisa pública. Escolhe a vaga mais cedo e, em caso de empate, o serviço mais curto. Em manutenção, sem serviço publicado ou sem vaga hoje, a hora é `null`.

Na homepage, cada cartão de equipamento mostra «Próxima vaga estimada: 15:25» com «Marcar» para `/marcar/:slug?servico=…`, «Sem vagas hoje» ou «Em manutenção». A secção apresenta uma única nota, «Pedido sujeito a confirmação.», quando a marcação online está disponível. A leitura repete-se a cada 60 s com a página visível e ao regressar ao separador. Uma falha conserva a última estimativa.

### Imagem de capa da homepage

A capa de `/g/:slug` é uma imagem própria do gabinete, guardada em `OnlineBookingCoverPhotos` (`ClinicId` como chave primária, `Png` nullable, `Version` como token de concorrência, FK para `Clinics` com `Restrict` e teto de 160 KiB verificado na base). O PNG aceite é exatamente 16:9 — largura múltipla de 16 entre 16 e 1200 (máximo 1200 × 675), até 160 KiB — e é revalidado no servidor com o mesmo pipeline das fotografias (sem metadados).

`GET/PUT/DELETE /api/online-booking/cover-photo` exigem Admin, gabinete autorizado e licença OnlineBooking; PUT e DELETE exigem CSRF. GET devolve `{ pngBase64, version }` (`pngBase64=null` e `version=0` sem imagem guardada). PUT recebe `{ pngBase64, version }`, substitui a imagem de forma atómica e devolve a mesma vista; PNG inválido, fora do formato 16:9 ou acima do limite: 400; versão obsoleta: 412. DELETE lê a versão do cabeçalho `If-Match` (412 se ausente, inválido ou desatualizado), limpa `Png` mantendo a linha e a versão, e é idempotente quando já não há imagem. Todas as respostas usam `Cache-Control: no-store`.

`GET /api/public/booking/{slug}/cover` é anónimo, com o limite `public-booking`, e devolve `image/png` com `no-store` e `nosniff`. A capa só é servida quando a página está visível pela mesma regra da homepage (`PagePublished ?? Enabled`), revalidada na própria query do endereço: `PagePublished=false` oculta a capa mesmo com a marcação ativa, e uma página explicitamente publicada continua a servir a capa com a marcação pausada. Sem imagem ou página oculta: 404. `PublicHomePage.coverImageUrl` aponta para este endpoint apenas quando existe imagem; `/marcar/:slug` nunca a usa.

Cartões e fotografias de máquinas (Lote 2) seguem as mesmas restrições de publicação e armazenamento interno; ver [critérios de aceitação](ESTADO-PRODUTO.md#épico-plataforma-multi-instância-e-presença-pública) e [Máquinas](SCHEDULING.md#máquinas).

Em **Equipamentos**, «Fotografia» abre o editor partilhado para o Admin com licença de marcação online. O editor consulta a fotografia ao abrir e o cartão atualiza a miniatura após guardar. A visibilidade pública exige publicação da fotografia e da máquina.

O ensaio com PostgreSQL 18.6 e fotos sintéticas confirmou que a reversão direta da migration de fotografias de máquinas pode ser recusada pela chave estrangeira antiga. O ensaio confirmou também que a recusa preserva o esquema, as fotografias e o histórico de migrations, e que uma cópia pós-migração repõe esses dados noutra base. Depois de gravar fotografias de máquinas, usar a revisão correspondente ao restauro ou corrigir para a frente. Seguir o [procedimento de recuperação da VPS](../deploy/vps/README.md).

## Contrato e limites

`GET/PUT /api/online-booking/settings` exigem Admin no gabinete e licença `OnlineBooking`. GET devolve 204 sem configuração. PUT exige CSRF. Recebe `{ enabled, slug, minNoticeHours, maxDaysAhead, serviceIds, intro, version, privacyNotice? }`. Uma versão obsoleta numa configuração existente devolve 412. `minNoticeHours` aceita 0–168, `maxDaysAhead` 1–180, `serviceIds` até 100 serviços e `intro` até 300 caracteres. O slug tem 3–60 caracteres (`a–z`, `0–9` e hífen), começando e terminando com letra ou algarismo.

`GET /api/online-booking/readiness` é autenticado, só Admin e licenciado, com `Cache-Control: no-store`. Lista profissionais aptos e profissionais ativos indisponíveis para publicação, apenas do gabinete autorizado. Um profissional apto está ativo, não está associado a colaborador inativo e tem disponibilidade semanal explicitamente ativada com intervalos. Ausências e ocupação são verificadas na pesquisa, não são uma garantia de vagas no diagnóstico.

A configuração reutiliza o editor de Horários e atualiza o diagnóstico após guardar. Ativação exige pelo menos um profissional apto (API devolve 400 e a UI bloqueia). Página ativa que perca a equipa apta mostra indisponibilidade temporária, sem pesquisa de dias. Sem publicação automática de horários fictícios. [Horários e marcações manuais](SCHEDULING.md).

Percurso público: `GET /api/public/booking/{slug}`, `GET .../slots`, `POST .../requests`, com os DTOs existentes. Sem preços, dados de pacientes, motivos de ocupação, notas internas ou chamadas novas a fornecedores.

Um estabelecimento suspenso (`admin.establishments.Active = false`, pela equipa da organização) responde 404 como um slug desconhecido em toda a leitura pública — página, homepage, capa, privacidade, imagens, vagas, máquinas (também o catálogo da Área de cliente), pedidos novos, aceitação de proposta e gravação de pré-ficha — e nos metadados servidos pelo servidor (`/g/:slug`, `/marcar/:slug`), onde o HTML já renderizado pode permanecer em cache até 30 segundos. O cliente autenticado da Área de cliente mantém apenas os dados próprios: sessão, lista de pedidos, packs, recusa de proposta e leitura/revogação da autorização da pré-ficha. A verificação corre outra vez dentro da transação de escrita, depois do lock, pelo que uma suspensão que comita a meio do pedido impede a gravação; um comprovativo já guardado continua a ser recuperado pela mesma chave. Reativar repõe exatamente a configuração anterior. Um gabinete sem registo de estabelecimento (instalação autónoma) não pode ser suspenso e continua ativo; falha na leitura do estado propaga o erro em vez de abrir.

«Procurar disponibilidade nos próximos 7 dias» é uma ação explícita: consulta sequencialmente até sete dias depois do dia selecionado, respeita o limite configurado, termina na primeira vaga ou erro e nunca se repete automaticamente. Se não houver vagas, avança até ao último dia efetivamente consultado e permite nova ação. Um erro de API é apresentado como erro, não como ausência de vagas. A página não consulta disponibilidade antes de escolher o serviço.

Ao mudar dia/profissional/serviço, a pesquisa anterior é cancelada e respostas antigas não substituem a escolha atual. Destruir o componente cancela as subscrições. A validação definitiva de concorrência continua no servidor.

Duplo clique é bloqueado durante o envio. Uma repetição manual do mesmo corpo conserva a chave `Idempotency-Key`; alterações ao corpo geram outra chave. Não há repetição automática de escritas. Em 409, recarregam-se os horários e conserva-se o contacto para escolher novamente; o erro fica visível. A chave do cliente não substitui a autoridade transacional do servidor nem garante recuperação automática após recarregar/fechar o browser. Não se guardam contactos em localStorage.

As fronteiras do dia são calculadas no fuso do gabinete e convertidas para UTC antes de chegar às queries PostgreSQL, incluindo dias com horário de verão.

## Aprovação, expiração e repetição

O POST de pedido — `POST /api/patient-portal/session/{slug}/requests` ou o alias `POST /api/public/booking/{slug}/requests` — exige sessão autenticada da Área de cliente (401 para anónimos) e devolve 201 como pedido por verificar. `POST /api/online-booking/requests/{id}/approve` exige CSRF e `If-Match` válido (428 se faltar ou for inválido). A aprovação está reservada a Admin ou Reception do gabinete. Devolve 200 com a consulta e o ETag atualizado. Aceita corpo opcional com `{ existingPatientId? }`. A receção confirma o contacto e revê duplicados. Só a aprovação reserva o horário (409 se ocupado).

Pedidos expiram ao fim de 24 horas ou no início pedido, se anterior; aprovação expirada devolve 409. A expiração cancela e audita sem enviar comunicações para contactos não verificados. Há no máximo dois pedidos ativos por telefone e 200 por gabinete, além dos limites por IP; verificação e criação são serializadas por gabinete. O limite considera equivalentes os formatos portugueses nacional e `+351`, incluindo os formatos antigos guardados com `351`/`00351`; números estrangeiros não são associados apenas por partilharem os últimos nove dígitos. A API rejeita dígitos Unicode e indicativos iniciados por zero. A representação dos pedidos válidos já existentes e o seu hash de idempotência mantêm-se estáveis.

Mesmo corpo/Idempotency-Key (até 64 caracteres) recupera o comprovativo, inclusive após aprovação; mesma chave com dados diferentes devolve 409. Conservação de comprovativos segue `Retention:IdempotencyDays` (30 por omissão). Página desativada ou sem licença responde 404.

## Contrapropostas de horário (Lote 4)

A receção pode propor outro horário num pedido associado a uma conta da Área de cliente. Só o titular autenticado desse pedido pode aceitar ou recusar a proposta. Pedidos sem conta associada seguem o percurso de aprovação ou recusa pela receção.

### Estados e reserva

A proposta pertence ao `Appointment` e tem `ProposalStatus` (`None`, `Proposed`, `Accepted`, `Declined`, `Expired`), `ProposalVersion`, intervalo proposto e instante da proposta. `None` é o valor inicial para pedidos existentes. O horário original mantém-se até à aceitação.

| Ação                              | Resultado                                                                                                                                                                        |
| --------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Propor ou substituir              | `Proposed` com nova versão. Validar disponibilidade ao propor. O pedido continua com `PendingApproval = true`. A vaga continua disponível até à aceitação.                       |
| Titular aceita                    | `Accepted`. Aplicar o intervalo proposto, manter `Scheduled`, limpar `PendingApproval` e incrementar a versão da marcação. A aceitação nunca concede `ClinicalAccessAuthorized`. |
| Titular recusa ou receção encerra | `Declined`, marcação `Cancelled`, sem aprovação pendente. A autoria distingue os dois casos para auditoria e repetição.                                                          |
| Prazo termina                     | `Expired`, marcação `Cancelled`, sem aprovação pendente. As leituras mostram a expiração mesmo antes da limpeza persistida.                                                      |

O prazo da proposta é distinto do início pedido. Fila interna, expiração e lista do portal usam o prazo vigente e o intervalo proposto quando há proposta ativa. O reagendamento comum fica reservado a marcações efetivas, fora deste fluxo. Proposta, substituição, recusa, encerramento e expiração prescindem de SMS e email. Uma aceitação confirmada pode acionar apenas as comunicações de marcação já previstas nas definições existentes.

### API e atomicidade

Os percursos usam `Cache-Control: no-store`, licença `OnlineBooking` ativa e CSRF nas mutações. As ações do portal exigem página ativa, sessão válida com papel `Patient` no gabinete do slug e `PortalRequestOwnerId` da própria conta. Mutações do portal têm limite de frequência.

| Operação                                                                              | Autorização e resultado                                                                                                                                                                                                                        |
| ------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `GET /api/online-booking/requests`                                                    | Líder ou receção com acesso ao gabinete. Acrescenta estado, versão, horário, prazo e `canProposeInPortal`. A identidade da conta fica apenas no servidor.                                                                                      |
| `GET /api/online-booking/requests/{id}/proposal-slots?date=AAAA-MM-DD`                | Líder ou receção com acesso ao gabinete. Devolve vagas publicadas para o dia, usando o serviço e o profissional do pedido.                                                                                                                     |
| `POST /api/online-booking/requests/{id}/propose`                                      | Líder ou receção do gabinete. Recebe início ISO 8601 com offset e `If-Match`. 200 com pedido e ETag. 428 sem precondição válida, 412 para versão obsoleta, 409 para pedido sem conta associada, encerrado ou horário indisponível.             |
| `GET /api/patient-portal/session/{slug}/requests`                                     | Titular. A lista paginada representa `Proposed` e `Expired`, com horário e prazo aplicáveis e versão da proposta.                                                                                                                              |
| `POST /api/patient-portal/session/{slug}/requests/{id}/proposal/accept` ou `/decline` | Titular. Recebe `proposalVersion`. 200 com o estado confirmado. A mesma ação já concluída pelo titular na mesma versão devolve o resultado original. 409 para versão substituída, expirada, encerrada, transição incompatível ou vaga perdida. |

Erros comuns: 400 para pedido inválido, 401 para sessão inválida, 403 para capacidade insuficiente, 404 para pedido inexistente, de outro titular, anonimizado ou fora do gabinete. A página pública indisponível devolve 404. O limite de frequência devolve 429. A proteção do percurso interno existente mantém o 404 quando a política oculta a fila a um papel sem acesso.

A aceitação é uma transação. Volta a validar titularidade, estado, prazo e versão, licença, página ativa e ficha ativa, bem como serviço, duração, profissional, colaborador e máquina aplicáveis. Confirma horário publicado, ausências, deslocações e sobreposições com os bloqueios de profissional → máquina → colaborador → paciente e as exclusões PostgreSQL. Se a vaga tiver sido ocupada ou se o intervalo apresentado deixar de ser válido, devolve 409 sem gravar a aceitação. Uma corrida com expiração, recusa, encerramento ou substituição é resolvida pelo estado confirmado e pela versão, sem gravação parcial nem erro 500. [Regras de Scheduling](SCHEDULING.md).

### RGPD e interface

- O portal devolve apenas dados necessários do pedido. A anonimização retira a titularidade em todos os gabinetes da empresa e impede novas ações desse titular. A auditoria de propor, substituir, aceitar, recusar, encerrar e expirar usa IDs técnicos, ator e instante. A proposta não tem campo de mensagem livre nesta versão.
- Na fila da receção, «Propor outro horário» e «Alterar proposta» apresentam horário, prazo e indicação de que a vaga só fica reservada quando o cliente aceitar. Na Área de cliente, em `/marcar/:slug/conta`, mostrar «Novo horário proposto», o pedido original, horário proposto e prazo. Permitir «Aceitar horário» e «Recusar». Usar o horário proposto para agrupar propostas ativas em «Próximas». Em 409, atualizar o estado e apresentar um caminho para pesquisar outra vaga.

### Regressões obrigatórias

- Isolamento de contas, pedidos de outras contas e de gabinetes, sessão e licença revogadas, ficha anonimizada e a recusa 401 a submissões anónimas. Verificar ausência de autorização clínica após aceitação.
- Validar vaga livre ao propor e vaga ainda livre ao aceitar. Testar alterações de prazo, horário, duração, profissional e máquina, repetição da mesma versão e ações sobre versão substituída.
- Em PostgreSQL, com duas ligações, fazer concorrer aceitação com outra marcação, dupla aceitação, expiração, recusa, encerramento e substituição. Provar reserva única, rejeição consistente em conflito e auditoria atómica. Verificar que propor, recusar, encerrar e expirar não criam mensagens na outbox e que a marcação confirmada conserva as comunicações existentes.
- Na UI, verificar a fila e a Área de cliente quando o horário original já passou, com uma proposta válida, em conflito 409 e após expiração. Cobrir navegação por teclado e ativação repetida.

### Âmbito da primeira versão

- Uma alternativa de cada vez para o serviço e profissional do pedido. Cada proposta ou substituição dá até 24 horas para responder, com limite no início do novo horário.
- A aceitação conserva a ficha do pedido. A associação a outra ficha e o acesso clínico seguem os percursos autorizados da receção.
- Em caso de conflito, a pesquisa volta a selecionar o serviço e profissional se ainda estiverem disponíveis no catálogo público.
