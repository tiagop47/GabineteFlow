# Guia de arranque — várias lojas e máquinas

Guia prático para o líder configurar a instalação antes de a equipa começar a trabalhar. Exemplo fictício usado ao longo do texto: cadeia **Solário Sol & Luz**, com 3 lojas (_Baixa_, _Boavista_ e _Matosinhos_) e 7 máquinas por loja.

> [!NOTE]
> Os dados operacionais (máquinas, serviços, horários, página pública e relatórios) são configurados **por loja**. Antes de configurar cada loja, confirme o gabinete ativo no seletor do topo da aplicação.

## 1. Lojas (gabinetes) e funcionárias

1. **Criar cada loja:** abra **Equipa → Gabinetes**. Em **Novo gabinete**, preencha `Nome do gabinete` (ex.: `Solário Sol & Luz — Baixa`, `… — Boavista`, `… — Matosinhos`), escolha o `Fuso horário` (ex.: `Europe/Lisbon (Portugal Continental)`) e clique **Criar gabinete**.
2. **Criar cada funcionária:** abra **Equipa → Funcionários**. Em **Novo funcionário**, preencha `Nome`, `Nome de acesso`, `Email da conta (opcional)`, `Palavra-passe inicial` (15–512 caracteres, com 1 maiúscula e 3 números; a funcionária troca-a no primeiro acesso), `Gabinete inicial` e `Tempo de deslocação entre gabinetes (minutos)`. Clique **Criar funcionário**.
3. **Acessos a várias lojas e papéis:** selecione a funcionária na lista e, em **Acessos aos estabelecimentos**, escolha o `Estabelecimento`, o `Papel` (`Funcionário`, `Receção` ou `Responsável do gabinete`) e clique **Guardar acesso**.
4. **Agenda e horários:** `Receção` e `Responsável do gabinete` não criam perfil de agenda automaticamente. Para receber marcações numa loja (incluindo serviços de máquina que exigem profissional responsável), atribua o papel `Funcionário` nessa loja e defina os intervalos em **Equipa → Horários**.

## 2. Máquinas: criar, fotografia, publicar e limpeza

Repita para cada uma das 7 máquinas em cada loja (selecionando primeiro a loja no topo):

1. Abra **Equipamentos** no menu lateral e clique **Novo equipamento** _(também pode criar/editar em **Configuração → Máquinas**, mas a gestão de fotografias existe apenas em **Equipamentos**)_.
2. Preencha `Nome do equipamento` (ex.: `Cabine UV 1`), `Estado` (`Ativo`), `Limpeza entre sessões (min)` (`0` a `60`, inteiro; por omissão `0` — bloqueia a máquina após o fim da sessão) e, se desejar, `Descrição pública (opcional)` (até 300 caracteres).
3. Marque **Mostrar na página pública** se a máquina dever aparecer aos clientes e clique **Adicionar equipamento**.
4. **Fotografia** _(requer módulo de Marcação online)_: no cartão da máquina, clique **Fotografia** → `Escolher fotografia` (JPEG, PNG ou WebP até 10 MiB; reduzida automaticamente para PNG sem metadados) → ative **Mostrar fotografia na página pública** → **Guardar fotografia**.

> No dia a dia, a equipa acompanha o estado em tempo real (livre, em sessão, limpeza, manutenção) no menu **Máquinas** (`/maquinas-hoje`).

## 3. Serviços «só máquina» vs. com profissional

Com a loja correta selecionada, abra **Configuração → Configuração**, secção **Serviços**, e clique **Novo serviço**:

1. Preencha `Tipo de serviço` (opcional), `Máquina necessária`, `Nome do serviço`, `Descrição (opcional)`, `Duração (minutos)` e `Valor padrão (€)`.
2. Ao escolher uma máquina, aparece a opção **Ocupa só a máquina (o profissional fica livre)**:
   - **Marcada («só máquina»):** ex. _Sessão Solário 10 min — Cabine UV 1_. A marcação mantém um profissional responsável (respeitando o seu horário), mas o profissional fica livre para acompanhar outras máquinas em simultâneo.
   - **Desmarcada (com profissional):** ex. _Tratamento Corporal com Equipamento_. Ocupa a máquina (mais o tempo de limpeza) e bloqueia o profissional durante toda a sessão.
3. Clique **Adicionar serviço**. Repita para cada loja.

## 4. Página pública de cada loja e `/lojas`

Requer licença `OnlineBooking`. Repita para cada loja (selecionada no topo) em **Configuração → Marcação online**:

1. **Regras e privacidade:** defina `Endereço da página` (ex.: `sol-luz-baixa`), `Antecedência mínima (horas)`, `Marcação até (dias)`, `Mensagem da marcação online (opcional)` e o **Aviso de privacidade** (obrigatório antes de divulgar ao público; texto simples até 6000 caracteres). Ative **Página de marcação ativa** (exige pelo menos um profissional com horário publicado) e clique **Guardar alterações**.
2. **Serviços e equipa:** em `Serviços online`, marque os serviços disponíveis ao público, confirme em `Equipa e horários` que existe equipa apta e clique **Guardar alterações**.
3. **Página pública:**
   - Em `Publicação da página pública`, escolha `Automática (predefinição)` ou `Publicada` (mantém a página visível mesmo com marcação em pausa).
   - Em `Secções visíveis na página pública`, ative `Mostrar serviços`, `Mostrar equipa`, `Mostrar equipamentos` e `Mostrar contactos e horários` conforme necessário.
   - Preencha `Identidade`, `Contactos e horário` (`Morada`, `Código postal`, `Localidade`, `Telefone público`, `Email público`, `Horário de funcionamento`) e até 6 `Destaques do gabinete`. Clique **Guardar página pública**.
   - Em **Imagem de capa**, clique `Escolher imagem de capa` (JPEG, PNG ou WebP até 10 MiB, recortada em 16:9) e **Guardar imagem de capa**.
4. **Qualidade da página pública:** no topo de **Marcação online**, o cartão «Qualidade da página pública» mostra «x de y pontos essenciais» com OK / Recomendado / Em falta (ordenados do que falta para o concluído, com «Não se aplica» no fim), ligações «Corrigir» nos pontos por resolver e «Editar» discreto nos OK. Complete a capa (16:9, mínimo 1600×900 px), a frase de apresentação, morada, contacto, horário, aviso de privacidade e as descrições dos serviços e equipamentos antes de publicar; o aviso não bloqueia a ativação, mas a página fica visível com os pontos em falta listados numa confirmação. Use **Pré-visualizar página** para rever `/g/:slug` antes de divulgar.
5. **Página agregadora `/lojas`:** publica automaticamente os cartões de todas as lojas ativas com página publicada (capa, morada, telefone se `Mostrar contactos e horários` estiver ativo, botões **Ver loja** e **Marcar**). Quando há mais de uma loja publicada, cada `/g/:slug` mostra também a ligação «Outras lojas»; com apenas uma, `/lojas` redireciona para essa loja.

## 5. Tablet de assinatura (RGPD e marketing)

A recolha decorre presencialmente no mesmo dispositivo (tablet da receção), em sessão isolada:

1. **PIN de cada funcionária (4–8 algarismos):** obrigatório para sair do modo assinatura (5 tentativas falhadas bloqueiam durante 15 minutos). A API suporta `PUT /api/team/members/{id}/pin`, mas **ainda não existe ecrã na interface web para definir ou alterar o PIN (confirmar)** — confirme com o suporte técnico como atribuir os PINs antes da abertura.
2. **Iniciar recolha:** abra a ficha do cliente em **Pacientes**, confirme a identidade presencialmente e, em **Consentimento RGPD e marketing**, clique **Recolher assinatura RGPD**. Escolha `Testemunha da equipa` e clique **Iniciar no tablet** _(o pedido expira em 30 minutos e o servidor bloqueia o acesso às restantes páginas da equipa enquanto o modo assinatura estiver ativo)_.
3. **Assinatura pelo cliente:** o cliente lê o texto em `Leia o documento`, escolhe `Sim` ou `Não` em `Preferências de comunicação` (nenhuma opção vem pré-selecionada), escreve `Nome completo de quem assina`, desenha em `Assine na área abaixo` (pode usar **Limpar**) e clica **Confirmar assinatura**.
4. **Cópia ao cliente:** logo após assinar, surge `Cópia do documento assinado` com **Imprimir / Guardar PDF** (formato A4). Posteriormente, apenas o líder pode voltar a abrir a cópia na ficha do cliente através de **Ver cópia / PDF**.
5. **Saída com PIN:** o cliente devolve o tablet; a funcionária clica **Sair com PIN de funcionário** (ou **Sair do modo assinatura** no topo), introduz o `PIN de funcionário` e clica **Confirmar saída**. Sair com o pedido ainda pendente cancela-o. _(O texto da versão 1 do modelo RGPD é provisório e deve ser validado juridicamente antes de uso real — confirmar.)_

## 6. Fecho do dia e «Resumo do dia» (só líder)

Aceda a **Vendas e caixa → Relatórios** com a loja pretendida selecionada no topo:

- **Fecho de caixa (receção ou líder):** no separador **Fecho de caixa e conferência com o XD**, selecione `Data do caixa`, introduza a contagem cega (`Dinheiro físico contado (notas + moedas)`, `Total líquido TPA / multibanco`, `Total líquido MB WAY` — escreva `0` se for zero — e `Observações / justificação de diferença (opcional)`) e clique **Conferir e gerar relatório de fecho**. Após confirmar, pode imprimir **Talão térmico (80 mm)** ou **Imprimir relatório de fecho (A4)**; para corrigir, use **Reabrir fecho** com justificação.
- **Resumo do dia (apenas líder / Responsável do gabinete):** o separador **Resumo do dia** fica oculto para a receção. Escolha a `Data` para consultar o resumo da loja ativa, com **Exportar CSV** e **Imprimir resumo do dia (A4)**. Para consultar outra loja, mude de gabinete no seletor do topo.

## 7. Verificação final (checklist de 10 pontos)

- [ ] Todas as lojas criadas em **Equipa → Gabinetes** com o fuso horário correto.
- [ ] Contas de todas as funcionárias criadas em **Equipa → Funcionários**, com acessos atribuídos às lojas certas e palavra-passe inicial entregue por canal privado.
- [ ] Horários publicados em **Equipa → Horários** para os profissionais responsáveis em cada loja.
- [ ] Todas as máquinas registadas em **Equipamentos** em cada loja, com `Limpeza entre sessões (min)` preenchido e, quando aplicável, **Mostrar na página pública** e **Fotografia** publicadas.
- [ ] Serviços criados em **Configuração → Configuração** com a máquina associada e **Ocupa só a máquina (o profissional fica livre)** corretamente marcado ou desmarcado.
- [ ] Em **Configuração → Marcação online**, `Endereço da página`, **Aviso de privacidade**, serviços online e **Imagem de capa** guardados em cada loja.
- [ ] Página `/lojas` testada fora de sessão: todas as lojas publicadas aparecem com capa, contactos e botões **Ver loja** e **Marcar** funcionais.
- [ ] PIN de 4–8 algarismos definido para cada funcionária da receção/líder _(confirmar mecanismo de definição)_ e texto do modelo RGPD validado juridicamente _(confirmar)_.
- [ ] Ensaio completo no tablet com ficha de teste: **Recolher assinatura RGPD** → assinatura → **Imprimir / Guardar PDF** → **Sair com PIN de funcionário**.
- [ ] Ensaio de **Fecho de caixa e conferência com o XD** (receção) e confirmação de que **Resumo do dia** aparece apenas ao líder/responsável do gabinete.
