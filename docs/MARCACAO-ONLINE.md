# Marcação online — percurso público

`OnlineBooking`: licença da empresa; configuração por gabinete (página, serviços, antecedência, janela), independente das permissões da equipa. `/g/:slug` e `/marcar/:slug` fora da sessão operacional; leitura anónima de serviços/equipa/horários/privacidade. Submissão exige sessão da Área de cliente por link de email: `POST /api/patient-portal/session/{slug}/requests` e alias `/api/public/booking/{slug}/requests` devolvem 401 sem sessão. «Os meus pedidos»: serviço, profissional, data no fuso e estado. [Sessão](PACIENTES-ORGANIZACAO-API.md#sessão-da-área-do-paciente).

Sem sessão: escolher serviço/horário, entrar/criar conta antes de campos de contacto, retomar com sessão confirmada. Contactos só em memória, nunca no rascunho; expiração apaga-os e volta à entrada. `bookingResume`: opaco base64url, ≤320 caracteres, sem dados pessoais/tokens, em `?retomar=` e `#link=...&resume=...` no email. `GET /api/patient-portal/session/{slug}` autenticado: `{ token, contact }`, `no-store`; email verificado e, apenas se houver pedido próprio pendente por verificar, nome/telefone desse pedido.

## Página pública do gabinete

`/g/:slug`: mesmo slug/licença da marcação; publicação segue ativação por omissão, líder pode publicar/ocultar explicitamente. Secções conforme configuração/dados: nome, capa, apresentação, destaques, novidades, serviços por categoria, equipa (foto publicada/iniciais), máquinas, contactos/horário. Telefone/email/direções Google Maps em cartão com ilustração local; rodapé «Privacidade e cookies». Distinguir carga, endereço indisponível, erro e conteúdo em falta.

«Marcar» → `/marcar/:slug` (fixo inferior móvel se disponível); «Área de cliente» → `/marcar/:slug/conta`. Pré-selecionar `?servico=<id>`/`?profissional=<id>` só se constarem das listas públicas; consultar vagas só com serviço escolhido. Formulário/conta ligam à homepage.

API serve `/g/:slug` e `/marcar/:slug` com `index.html` da SPA e injeta `<title>` (nome), description (introdução), Open Graph/Twitter. `og:image`/`twitter:image` e `summary_large_image` quando houver imagem pública; capa prioritária na homepage. Apenas dados públicos, codificados em HTML; cache 30s por origem. Desconhecido/desativado/sem licença: HTTP 404 amigável PT-PT sem dados. Falha de leitura: sempre HTML estático PT-PT «Serviço temporariamente indisponível», sem dados/cache; 503/`Retry-After: 1` em persistência transitória, 500 restantes (nunca ProblemDetails).

Homepage, marcação e conta sem manifesto, registo de service worker ou oferta de instalação. Worker interno preexistente envia navegações públicas diretamente à rede.

### Perfil público e publicação

Separadores «Regras e privacidade», «Serviços e equipa», «Página pública», «Novidades» mantêm contexto na ligação e edições ao alternar. «Guardar alterações»: regras+serviços juntos; «Guardar página pública»: perfil separado.

`GET/PUT /api/online-booking/profile`: Admin, gabinete autorizado, licença, `no-store`; PUT com CSRF e `showServices`, `showTeam`, `showEquipment`, `showContacts`, `version`. Inicial: versão 0, textos nulos, destaques vazios, serviços/equipa/contactos ligados; primeiro PUT versão 0. Obsoleta/criação concorrente: 412; campos obrigatórios ausentes/inválidos: 400.

Texto simples opcional: `tagline` 120, `about` 2000, `addressLine` 200, `postalCode` 20, `city` 100, `phone` 30, `email` 200, `openingHours` 500 caracteres. Telefone com ≥1 algarismo, espaços/`+ ( ) -`; validar email. `highlights`: ≤6 textos de 1–80 caracteres. Gravação/versão próprias.

Máquinas (`/equipamentos`): `published` desligado por omissão; `publicDescription` ≤300. Homepage só mostra máquinas próprias ativas/publicadas com secção ligada (nome, descrição, foto publicada). [Vaga estimada](#próxima-vaga-estimada-por-máquina).

### Qualidade da página pública

Cartão «Qualidade da página pública»: calculado no frontend com dados carregados, sem endpoint novo. Itens Em falta/Recomendado/Erro visíveis, com texto e «Corrigir» (muda separador e foca via scroll); OK e não aplicáveis recolhidos em «Pontos concluídos (n)», com «Editar». Ordem: Em falta → Recomendado → OK → não aplicáveis.

Essenciais: capa, apresentação 20–120 caracteres, morada completa, telefone/email público, horário, privacidade, ≥1 serviço online descrito e máquinas publicadas com foto/descrição (falhas parciais: recomendação). Fotos da equipa/destaques: recomendações. «x de y pontos essenciais»/barra só contam aplicáveis; todos: «Pronta a publicar». Não bloqueia: publicar com falhas pede confirmação/lista e «Publicar mesmo assim». Pré-visualização abre `/g/:slug` em novo separador.

Antes de upload, ler dimensões e avisar abaixo do recomendado: capa 16:9 ≥1600×900; equipamentos 4:3/16:9, largura ≥1200px, luz natural, sem pessoas.

### Entrada do cliente e novidades

`/g/:slug` é entrada do cliente: novidades/informação, marcação e conta; com sessão válida do estabelecimento, ações da Área de cliente e pedidos próprios. Conservar links existentes.

Líder gere Novidades: rascunhos de texto, edição, pré-visualização, publicação/retirada; autorização de gabinete no servidor. Só publicadas do próprio estabelecimento, mais recentes primeiro; excluir rascunhos/retiradas. Perfil/destaques continuam disponíveis.

Suspender pedidos remove «Marcar» e conserva homepage se explicitamente publicada; despublicar remove homepage. [Fitness](#utilização-de-máquinas-na-área-de-cliente-fitness). Pedidos próprios autenticados/validados separadamente; logout/troca de sessão noutro separador limpa resumo/invalida leituras antigas.

Provar visitante/sessão expirada/autenticado a 390/1024/1440px; HTTP: publicação/retirada, exclusão de rascunhos, isolamento e ausência de dados privados anónimos. Distinguir disponibilidade futura de utilização atual.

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

`/lojas`: página da empresa com serviços, equipamentos, equipa, novidades (recentes primeiro) e contactos/localizações de gabinetes ativos/publicados (`PagePublished ?? Enabled`). Cabeçalho fixo com empresa, secções disponíveis, «Área da equipa» e «Marcar» se disponível; rodapé mantém `/entrar`.

Filtro Zona por nomes, inicial «Todas as zonas», sincronizado em `?zona=<slug>` e histórico; desconhecida mostra todas. Chips com quebra de linha no móvel e no desktop. Vista conjunta identifica estabelecimento. Ações → `/marcar/:slug?servico=<id>`/`?profissional=<id>`; contactos conforme publicação (telefone/email/horário/«Ver página»). Sem «Marcar» quando suspensa.

`GET /api/public/home`: anónimo, `public-booking`, `no-store`; `{ companyName, zones }` com `PublicHomePage` por estabelecimento publicado, secções ocultas vazias/contactos nulos. Sem empresa, ativos ou licença: `{ companyName: "", zones: [] }`. Nome da empresa, fallback primeiro gabinete. Uma zona: substituir histórico por `/g/:slug`, sem filtros; várias: `hasOtherStores=true` em cada zona.

`GET /api/public/stores`: mesmo acesso/limite/cache; `{ stores: [...] }` com `slug`, `name`, `addressLine`, `postalCode`, `city`, `phone` (só ShowContacts), `coverImageUrl`, `bookingEnabled`. `/g/:slug`: «Outros locais»/seletor no cabeçalho, lista consultada só ao abrir; na marcação, omitir seletor ao fechar sem alternativas. Escape/clique fora fecham e restauram foco; escolha conserva `/g/` ou `/marcar/`. HTML `/lojas` com metadados estáticos. Raiz anónima → `/lojas` se houver publicada, senão `/entrar`; com sessão → `/hoje`.

## Experiência do cliente

1. Serviço e duração do catálogo público, pesquisáveis por nome sem acentos quando há mais de cinco serviços.
2. Profissional ou toda a equipa e seleção de dia e hora no fuso do gabinete. Pessoas diferentes podem ter vagas à mesma hora. A vaga selecionada tem visto e estado acessível. «Continuar» abre a identificação com o dia, a hora e o profissional escolhidos. Mudar dia ou profissional limpa a seleção e mostra um aviso.
3. Identificação na Área de cliente por link de email. A sessão preenche os contactos disponíveis e, quando são suficientes, abre a revisão com «A marcar como», o nome do cliente e o ícone «Terminar sessão». «Alterar dados» edita os contactos deste pedido. Sem sessão, os campos ficam visíveis e a ligação à Área de cliente preserva o serviço e horário em `retomar`. Se a sessão terminar durante a marcação, os contactos e o consentimento são retirados e a seleção mantém-se. Os contactos ficam apenas em memória. O envio exige nome, telemóvel, consentimento e sessão confirmada e fica associado à conta autenticada.
4. Revisão dos dados atuais de serviço, horário e contacto, com as ações de alteração junto dos dados e o consentimento junto do envio.
5. Comprovativo «Aguarda confirmação» com referência, ligação principal para «Ver os meus pedidos», cópia da referência e exportação como texto sem contactos.

O resumo acompanha o percurso. Na fila existente, a receção aprova e confirma por telefone. Só a aprovação ocupa a vaga. Sem confirmação automática ou promessa de entrega de SMS/email.

Abaixo de 640 px, o catálogo mostra os três primeiros serviços e permite expandir a lista em «Ver todos». A pesquisa mostra todos os resultados. No passo «Horário», «Escolher» seleciona a primeira vaga por ordem cronológica. A barra fixa passa a mostrar a seleção e a ação «Continuar».

A barra de etapas permite voltar às anteriores. Após escolher uma vaga com o teclado, a ação «Ir para Continuar» é a próxima paragem de Tab. Após o envio, o foco passa para o título do comprovativo. «Copiar referência» copia apenas a referência do pedido e dá indicação de cópia manual se a área de transferência estiver indisponível.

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

`GET/PUT /api/online-booking/practitioners/{id}/photo` exigem Admin, gabinete autorizado e licença OnlineBooking; PUT exige CSRF. A leitura devolve `{ practitionerId, pngBase64, published, version }`; a escrita recebe `{ pngBase64, published, remove, version }`. `pngBase64=null` conserva a imagem; `remove=true` elimina-a e exige `published=false`. Versão obsoleta ou criação concorrente: 412. Identificador fora do gabinete: 404. Imagem inválida/publicação sem imagem: 400. Imagem, versão e auditoria técnica são gravadas atomicamente, sem imagem/nome de ficheiro na auditoria. Para máquinas, `GET/PUT /api/online-booking/equipment/{equipmentId}/photo` segue as mesmas regras de autenticação, CSRF, PNG, concorrência e erros, devolvendo `{ equipmentId, pngBase64, published, version }`; a leitura pública revalida visibilidade e serve o PNG de forma atómica.

`PublicPractitioner.imageUrl` é opcional, relativo à própria API. `GET /api/public/booking/{slug}/images/{id}` devolve PNG apenas após revalidar endereço ativo, licença, profissional apto e publicação atual da imagem; caso contrário 404. Resposta `no-store` e `nosniff`; gestão também usa `no-store`. As imagens ficam em `OnlineBookingPhotos` na base da instalação, abrangidas pelo backup da base.

### Próxima vaga estimada por máquina

`GET /api/public/booking/{slug}/equipment-availability` segue as regras de endereço, licença, 404 e limite `public-booking` da pesquisa de vagas. Exige a marcação online ativa e responde `no-store`. Devolve apenas máquinas ativas e publicadas com `{ equipmentId, name, imageUrl, inMaintenance, nextFreeStartsAtUtc, serviceId }`. Nunca inclui nomes de clientes ou profissionais, contagens ou identificadores de marcações. A pesquisa corre em lote via `FirstByServiceAsync` (sem N+1 por máquina), em blocos até 7 dias — dois blocos com sobreposição apenas na semana civil de 169 h de outono — com horários publicados, antecedência, limpeza e ocupação iguais aos da pesquisa pública, proibindo vagas que atravessem a meia-noite local (coerente com a pesquisa diária e a submissão de pedidos). Escolhe a vaga mais cedo e, em caso de empate, o serviço mais curto. Em manutenção, sem serviço publicado ou sem vaga na janela, a hora é `null`.

Na homepage, cada cartão de equipamento mostra «Próxima vaga estimada: 15:25» com «Marcar» para `/marcar/:slug?servico=…`, «Sem vagas hoje» ou «Em manutenção». A secção apresenta uma única nota, «Pedido sujeito a confirmação.», quando a marcação online está disponível. A leitura repete-se a cada 60 s com a página visível e ao regressar ao separador. Uma falha conserva a última estimativa.

### Imagem de capa da homepage

A capa de `/g/:slug` é uma imagem própria do gabinete, guardada em `OnlineBookingCoverPhotos` (`ClinicId` como chave primária, `Png` nullable, `Version` como token de concorrência, FK para `Clinics` com `Restrict` e teto de 160 KiB verificado na base). O PNG aceite é exatamente 16:9 — largura múltipla de 16 entre 16 e 1200 (máximo 1200 × 675), até 160 KiB — e é revalidado no servidor com o mesmo pipeline das fotografias (sem metadados).

`GET/PUT/DELETE /api/online-booking/cover-photo` exigem Admin, gabinete autorizado e licença OnlineBooking; PUT e DELETE exigem CSRF. GET devolve `{ pngBase64, version }` (`pngBase64=null` e `version=0` sem imagem guardada). PUT recebe `{ pngBase64, version }`, substitui a imagem de forma atómica e devolve a mesma vista; PNG inválido, fora do formato 16:9 ou acima do limite: 400; versão obsoleta: 412. DELETE lê a versão do cabeçalho `If-Match` (412 se ausente, inválido ou desatualizado), limpa `Png` mantendo a linha e a versão, e é idempotente quando já não há imagem. Todas as respostas usam `Cache-Control: no-store`.

`GET /api/public/booking/{slug}/cover` é anónimo, com o limite `public-booking`, e devolve `image/png` com `no-store` e `nosniff`. A capa só é servida quando a página está visível pela mesma regra da homepage (`PagePublished ?? Enabled`), revalidada na própria query do endereço: `PagePublished=false` oculta a capa mesmo com a marcação ativa, e uma página explicitamente publicada continua a servir a capa com a marcação pausada. Sem imagem ou página oculta: 404. `PublicHomePage.coverImageUrl` aponta para este endpoint apenas quando existe imagem; `/marcar/:slug` nunca a usa.

Cartões e fotografias de máquinas (Lote 2) seguem as mesmas restrições de publicação e armazenamento interno; ver [critérios de aceitação](ESTADO-PRODUTO.md#épico-plataforma-multi-instância-e-presença-pública) e [Máquinas](SCHEDULING.md#máquinas).

Em **Equipamentos**, «Fotografia» abre o editor partilhado para o Admin com licença de marcação online. O editor consulta a fotografia ao abrir e o cartão atualiza a miniatura após guardar. A visibilidade pública exige publicação da fotografia e da máquina.

Depois de gravar fotografias de máquinas, a FK antiga pode impedir reversão direta da migration. Usar revisão correspondente ao restauro ou corrigir para a frente. A recusa deve preservar esquema, fotografias e histórico; cópia pós-migração deve repor os dados noutra base. [Recuperação VPS](../deploy/vps/README.md).

## Contrato e limites

`GET/PUT /api/online-booking/settings` exigem Admin no gabinete e licença `OnlineBooking`. GET devolve 204 sem configuração. PUT exige CSRF. Recebe `{ enabled, slug, minNoticeHours, maxDaysAhead, serviceIds, intro, version, privacyNotice? }`. Uma versão obsoleta numa configuração existente devolve 412. `minNoticeHours` aceita 0–168, `maxDaysAhead` 1–180, `serviceIds` até 100 serviços e `intro` até 300 caracteres. O slug tem 3–60 caracteres (`a–z`, `0–9` e hífen), começando e terminando com letra ou algarismo.

`GET /api/online-booking/readiness` é autenticado, só Admin e licenciado, com `Cache-Control: no-store`. Lista profissionais aptos e profissionais ativos indisponíveis para publicação, apenas do gabinete autorizado. Um profissional apto está ativo, não está associado a colaborador inativo e tem disponibilidade semanal explicitamente ativada com intervalos. Ausências e ocupação são verificadas na pesquisa, não são uma garantia de vagas no diagnóstico.

A configuração reutiliza o editor de Horários e atualiza o diagnóstico após guardar. Ativação exige pelo menos um profissional apto (API devolve 400 e a UI bloqueia). Página ativa que perca a equipa apta mostra indisponibilidade temporária, sem pesquisa de dias. Sem publicação automática de horários fictícios. [Horários e marcações manuais](SCHEDULING.md).

Percurso público: `GET /api/public/booking/{slug}`, `GET .../slots`, `POST .../requests`, com os DTOs existentes. Sem preços, dados de pacientes, motivos de ocupação, notas internas ou chamadas novas a fornecedores.

Um estabelecimento suspenso (`admin.establishments.Active = false`, pela equipa da organização) responde 404 como um slug desconhecido em toda a leitura pública — página, homepage, capa, privacidade, imagens, vagas, máquinas (também o catálogo da Área de cliente), pedidos novos, aceitação de proposta e gravação de pré-ficha — e nos metadados servidos pelo servidor (`/g/:slug`, `/marcar/:slug`), onde o HTML já renderizado pode permanecer em cache até 30 segundos. O cliente autenticado da Área de cliente mantém apenas os dados próprios: sessão, lista de pedidos, packs, recusa de proposta e leitura/revogação da autorização da pré-ficha. A verificação corre outra vez dentro da transação de escrita, depois do lock, pelo que uma suspensão que comita a meio do pedido impede a gravação; um comprovativo já guardado continua a ser recuperado pela mesma chave. Reativar repõe exatamente a configuração anterior. Um gabinete sem registo de estabelecimento (instalação autónoma) não pode ser suspenso e continua ativo; falha na leitura do estado propaga o erro em vez de abrir.

«Procurar disponibilidade nos próximos 7 dias» é uma ação explícita: consulta sequencialmente até sete dias depois do dia selecionado, respeita o limite configurado, termina na primeira vaga ou erro e nunca se repete automaticamente. Se não houver vagas, avança até ao último dia efetivamente consultado e permite nova ação. Um erro de API é apresentado como erro, não como ausência de vagas. A página não consulta disponibilidade antes de escolher o serviço.

Ao mudar dia/profissional/serviço, a pesquisa anterior é cancelada e respostas antigas não substituem a escolha atual. Destruir o componente cancela as subscrições. A validação definitiva de concorrência continua no servidor.

Duplo clique é bloqueado durante o envio. Se a resposta for incerta, a página oferece repetir manualmente o mesmo pedido, com o mesmo corpo e a mesma chave `Idempotency-Key`, ou consultar «Os meus pedidos». Um 429 na repetição mantém este estado. Um 409 na repetição mostra o conflito e dá acesso aos pedidos e à escolha explícita de outro horário. Um 409 no primeiro envio recarrega os horários e conserva o contacto.

Antes do POST, o separador guarda um marcador técnico por gabinete, sem contactos, identificadores da conta ou chave de idempotência. Com armazenamento disponível, recarregar ou voltar à página no mesmo separador mostra primeiro a recuperação e os pedidos. Um novo pedido exige uma ação explícita. Os contactos ficam em memória. Se a sessão mudar durante o envio, a recuperação ou o comprovativo, a página limpa os dados da sessão anterior e encaminha para a conta usada no envio.

As fronteiras do dia são calculadas no fuso do gabinete e convertidas para UTC antes de chegar às queries PostgreSQL, incluindo dias com horário de verão.

## Aprovação, expiração e repetição

O POST de pedido — `POST /api/patient-portal/session/{slug}/requests` ou o alias `POST /api/public/booking/{slug}/requests` — exige sessão autenticada da Área de cliente (401 para anónimos) e devolve 201 como pedido por verificar. `POST /api/online-booking/requests/{id}/approve` exige CSRF e `If-Match` válido (428 se faltar ou for inválido). A aprovação está reservada a Admin ou Reception do gabinete. Devolve 200 com a consulta e o ETag atualizado. Aceita corpo opcional com `{ existingPatientId? }`. A receção confirma o contacto e revê duplicados. Só a aprovação reserva o horário (409 se ocupado).

Ao escolher uma ficha existente, a aprovação só desativa automaticamente a ficha anterior se esta tiver sido criada online e não tiver dependências próprias na empresa. Uma ficha com marcações, vendas, packs, movimentos de caixa, registos clínicos, pré-fichas, pedidos de assinatura ou ligação XD mantém-se ativa para resolução pela equipa.

O portal grava a origem da ficha em `Patient.CreatedOnline` e continua a registar `Patient.CreatedOnline` na auditoria. A desativação usa a origem gravada na ficha, que se conserva após a purga da auditoria. Para fichas anteriores à migração, a origem só é confirmada quando o evento de criação ainda existe na auditoria da empresa.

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
