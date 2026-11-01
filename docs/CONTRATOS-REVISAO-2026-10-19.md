# Alterações de contrato e operação — revisão de 19/10/2026

## JSON e tipos — atualização de 01/11/2026

O contrato comum passa a recusar campos desconhecidos e enums numéricos com 400; números podem chegar como número ou string numérica. As respostas conservam os tipos JSON próprios e os DTOs são fortemente tipados. Regras e exemplos em [API-TIPOS-E-CONSULTAS.md](API-TIPOS-E-CONSULTAS.md).

## Registos clínicos

As respostas de criação e leitura incluem `version`, inicialmente `1`. O PUT de um registo exige no corpo a versão que foi lida. Versão ausente, inválida ou ultrapassada devolve **412**; o conteúdo atual é preservado. Após guardar, o cliente deve conservar a nova versão. O editor envia-a automaticamente e preserva o texto local quando há conflito.

Limites comuns à interface e servidor: título 150, notas 4000, diagnóstico 250 e prescrição 1000 caracteres. A coleção Postman inclui atualização e recusa de uma versão antiga.

## Pedidos públicos de marcação

O POST `/api/public/booking/{slug}/requests` continua a devolver **201**, mas representa um pedido por verificar. **Só a aprovação da receção reserva o horário.** Até lá, o pedido aparece na fila da receção, separado das consultas agendadas. A receção deve confirmar o contacto antes de aprovar. Se o horário tiver sido ocupado entretanto, a aprovação devolve **409** e é necessário combinar outro horário.

Pedidos expiram ao fim de 24 horas, ou no início do horário pedido se este ocorrer primeiro. A aprovação de um pedido expirado devolve **409**. A limpeza periódica cancela-os e regista `Appointment.OnlineExpired` na auditoria. Não envia comunicações para contactos não verificados.

O mesmo corpo e `Idempotency-Key` recuperam o mesmo comprovativo, mesmo depois da aprovação e de o horário deixar de estar disponível. A chave admite até 64 caracteres; a reutilização com dados diferentes devolve **409**. Os comprovativos são conservados segundo `Retention:IdempotencyDays` (30 dias por omissão); a configuração deve corresponder ao período de repetição prometido aos clientes. Uma página entretanto desativada ou sem licença continua a responder 404.

Há no máximo dois pedidos ativos por telefone e 200 por gabinete, além dos limites por IP existentes. A verificação destes limites e a criação são serializadas por gabinete entre instâncias. Um contacto público nunca associa automaticamente uma ficha existente por nome e telefone: é criada uma ficha separada, identificada pelo pedido não verificado. As consultas de disponibilidade carregam os dados da equipa em seis leituras da base de dados, independentemente do número de profissionais.

## Healthcheck e publicação

O healthcheck Docker usa `/health/internal-ready` por HTTP em loopback, antes da autenticação e do redirecionamento HTTPS. Responde 200 se consegue ligar à base de dados e 503 se não consegue; outros endereços/métodos recebem 404. O proxy também bloqueia este caminho. `/health/ready` mantém a autorização administrativa.

`/health/live` inclui `revision`, proveniente de `Deployment:Revision`. O Compose recebe-a de `DEPLOY_REVISION`.

A pipeline GitHub Actions foi retirada em 31/10/2026; push não publica na VPS. Numa publicação manual por SSH, manter host/utilizador/chave e known_hosts validados por um canal confiável. Usar verificação estrita da chave do servidor; não aceitar automaticamente uma chave recebida da rede.

O utilizador SSH precisa de escrever em `/opt/gabineteflow/.releases` e de autorização para executar o publicador com `sudo -n`. Este privilégio permite publicar código na VPS; atribua-o apenas à conta de publicação.

Cada publicação transfere um arquivo da revisão Git exata para `.releases/<sha>`. O script `deploy/vps/publicar.sh` extrai uma pasta nova e liga a configuração, certificados e backups persistentes da instalação existente. Usa `atualizar.sh`: compila e faz backup com o serviço ligado; mantém PostgreSQL e proxy em execução e só pausa a aplicação para migrations pendentes. Antes de migrar, cria outra cópia após terminar as últimas gravações; atualiza permissões e valida o arranque. Sem migrations, uma falha de arranque tenta repor apenas a imagem anterior, sem restaurar dados. O instalador fica reservado à instalação inicial. Só anuncia sucesso após confirmar a revisão HTTP. `.releases/current` identifica a última publicação verificada. Se uma revisão falhar após a extração, inspecione os logs e use uma nova revisão para voltar a publicar; não reutilize silenciosamente a pasta parcial.

As migrations não são revertidas automaticamente em caso de falha. Conserve o backup e a revisão correspondente. O downgrade desta migration exige resolver previamente os pedidos pendentes, pois a versão anterior reservava imediatamente os horários.

O atualizador aceita `--sem-migracoes` para recusar alterações de esquema antes de interromper o serviço. A verificação CLI `--check-migrations` é de leitura: devolve 0 para esquema atual, 2 para migrations operacionais pendentes e 3 quando existem migrations desconhecidas nesta versão. Reconhece o histórico partilhado com o painel administrativo. Os serviços PostgreSQL e proxy não são parados nem recriados; alterações a essa infraestrutura precisam de um procedimento separado. Consulte [Atualizar e operar](../deploy/vps/README.md#atualizar-e-operar).

## Painel administrativo

O CSS Tailwind é servido localmente em `/css/admin.css`. `npm run build:admin` na pasta `frontend` volta a gerá-lo a partir das páginas Razor; `npm run build` inclui este passo. O CSS gerado acompanha o código para que a publicação isolada do projeto .NET não dependa de Node nem de CDN.

Scripts inline renderizados pelo servidor têm um nonce novo por resposta. A CSP recusa scripts externos e event handlers inline. Os controlos com confirmação e os filtros usam listeners locais.

## Instalação das correções

Aplicar a migration `ReviewSecurityAndBooking` antes de arrancar a nova versão e voltar a executar `deploy/vps/permissoes-runtime.sh` para conceder à conta de runtime acesso à nova tabela de comprovativos. O instalador e o publicador fazem estes passos. Os testes usam bases de dados isoladas; esta revisão não aplica migrations nem publica alterações na VPS real.

## Verificação das correções

- Suite completa .NET: **455 testes passaram** (70 de domínio, 118 administrativos e 267 de aplicação); **um teste de volume ignorado**, pois exige `GABINETEFLOW_VOLUME=1`.
- Interface: **156 testes passaram**, incluindo acesso à segunda página do histórico e validação dos limites clínicos.
- Os testes de regressão cobrem versão clínica antiga, repetição pública após aprovação, repetições simultâneas com criação única, conflito na aprovação, expiração com auditoria, isolamento de dados, seis consultas para uma ou várias agendas, probe sem sessão e CSS/CSP do painel por HTTP.
- Compilação da interface em produção, ESLint, regras de interface, Prettier e CSharpier passaram. Foram normalizados também ficheiros que já falhavam os checks de formatação obrigatórios do pipeline; essas alterações adicionais são de formatação.
- Sintaxe Bash, configuração Compose e JSON da coleção Postman validados. O publicador foi testado num contentor descartável sem rede, com instalador e HTTP simulados: sucesso da revisão correta, recusa de uma revisão HTTP diferente e recusa de reutilização da pasta de publicação. O pipeline inclui este teste.
- A coleção Postman foi atualizada, mas não foi executada contra a instalação real. Não foi efetuada uma publicação real na VPS, um teste visual no navegador ou o teste opcional de grande volume.
- Atualizador dedicado: 12 cenários com Docker/HTTP simulados num contentor descartável, incluindo ordem dos backups, falhas de compilação, esquema, backup, migração, arranque e verificação HTTP, retomada da versão anterior e recusa de atualizações concorrentes. O verificador de migrations foi também testado com PostgreSQL real em bases isoladas; passaram os 8 testes selecionados de verificação, arranque, modelo e compatibilidade das migrations partilhadas. Estes testes não constituem uma atualização real da VPS.
