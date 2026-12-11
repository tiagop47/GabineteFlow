# Guia de arranque — várias lojas e máquinas

O líder configura antes da abertura. Máquinas, serviços, horários, página e relatórios são **por loja**: confirmar sempre o gabinete no seletor superior. Exemplo fictício: Solário Sol & Luz, lojas Baixa/Boavista/Matosinhos, sete máquinas por loja.

## 1. Lojas (gabinetes) e funcionárias

1. **Equipa → Gabinetes → Novo gabinete**: nome e fuso (ex.: Europe/Lisbon); criar cada loja.
2. **Equipa → Funcionários → Novo funcionário**: nome, nome de acesso, email opcional, password inicial (15–512 caracteres, ≥1 maiúscula e ≥3 números; troca no primeiro acesso), gabinete inicial, deslocação em minutos. Entregar password por canal privado.
3. Na funcionária, **Acessos aos estabelecimentos**: estabelecimento, papel (Funcionário/Receção/Responsável do gabinete), Guardar acesso.
4. Receção/Responsável não criam perfil de agenda. Para receber marcações, incluindo máquina com responsável, atribuir Funcionário na loja e configurar **Equipa → Horários**. [Identidade e acessos](MODELO-FUNCIONARIOS.md).

## 2. Máquinas: criar, fotografia, publicar e limpeza

Por máquina/loja:

1. **Máquinas → Nova máquina** (`/equipamentos`): nome (ex.: Cabine UV 1), estado Ativa, limpeza inteira 0–60 minutos (omissão 0), descrição pública opcional ≤300 caracteres; adicionar. O separador **Configuração → Máquinas** apresenta apenas a lista só de leitura com ligação para **Máquinas**.
2. Para publicar: **Mostrar na página pública**. Foto exige OnlineBooking: **Fotografia → Escolher fotografia → Mostrar fotografia na página pública → Guardar fotografia**. JPEG/PNG/WebP ≤10MiB, reduzido a PNG sem metadados; [limites/publicação](MARCACAO-ONLINE.md#cartões-de-disponibilidade-e-fotografias).
3. No dia a dia, **Máquinas** (`/maquinas-hoje`) acompanha livre/em sessão/limpeza/manutenção. [Ocupação e quadro](SCHEDULING.md#máquinas).

## 3. Serviços «só máquina» vs. com profissional

Na loja certa: **Configuração → Configuração → Serviços → Novo serviço**. Preencher tipo opcional, máquina necessária, nome, descrição opcional, duração e valor padrão; adicionar e repetir nas lojas.

Com máquina, **Ocupa só a máquina (o profissional fica livre)** permite ao responsável acompanhar outras máquinas simultaneamente, respeitando o horário. Desmarcado: ocupa profissional na sessão e máquina até ao fim da limpeza. [Regras](SCHEDULING.md#máquinas).

## 4. Página pública de cada loja e `/lojas`

Exige OnlineBooking. Em **Configuração → Marcação online**, por loja:

1. **Regras e privacidade**: slug, antecedência, janela, mensagem opcional, aviso de privacidade simples ≤6000 caracteres. Aviso de privacidade obrigatório e validado antes de divulgar ao público. Ativar página exige ≥1 profissional com horário publicado; Guardar alterações.
2. **Serviços e equipa**: selecionar serviços online, confirmar equipa apta e guardar.
3. **Página pública**: Automática ou Publicada (conserva homepage com pedidos em pausa); escolher serviços/equipa/equipamentos/contactos visíveis. Preencher identidade, morada, código postal, localidade, telefone/email público, horário e ≤6 destaques; Guardar página pública. Capa JPEG/PNG/WebP ≤10MiB, recorte 16:9, guardar separadamente.
4. Rever **Qualidade da página pública** e corrigir essenciais, depois **Pré-visualizar página**. A confirmação de falhas permite publicar mesmo assim. [Critérios e dimensões recomendadas](MARCACAO-ONLINE.md#qualidade-da-página-pública).
5. Testar `/lojas` fora de sessão: só lojas ativas/publicadas, contactos conforme configuração e ações funcionais. Com uma publicada redireciona à loja; várias oferecem outras lojas. [Contrato da agregadora](MARCACAO-ONLINE.md#escolha-de-loja-lojas).

## 5. Tablet de assinatura (RGPD e marketing)

Recolha presencial no tablet da receção, sessão isolada. Antes de abrir: validar juridicamente o modelo RGPD provisório e confirmar com suporte a atribuição de PIN (API `PUT /api/team/members/{id}/pin`; ecrã web ainda por confirmar). PIN 4–8 algarismos; cinco erros bloqueiam 15 minutos.

1. **Pacientes → ficha → Consentimento RGPD e marketing → Recolher assinatura RGPD**: confirmar identidade presencial, escolher Testemunha da equipa, Iniciar no tablet. Pedido expira em 30 minutos; servidor bloqueia restantes páginas da equipa.
2. Cliente lê documento, escolhe Sim/Não em cada preferência (sem pré-seleção), escreve nome completo de quem assina, desenha (Limpar disponível) e confirma.
3. **Cópia do documento assinado → Imprimir / Guardar PDF** A4; depois só líder pode reabrir **Ver cópia / PDF** na ficha.
4. Devolver tablet à equipa: **Sair com PIN de funcionário** (ou **Sair do modo assinatura**) → PIN → Confirmar saída. Sair com pedido pendente cancela-o. [Contrato e questões legais](ASSINATURAS.md).

## 6. Fecho do dia e «Resumo do dia» (só líder)

**Vendas e caixa → Relatórios**, loja certa:

- Receção/líder: **Fecho de caixa e conferência com o XD** → data de caixa, contagem cega (numerário físico, líquido TPA/multibanco, líquido MB WAY; escrever 0 explicitamente), observações/justificação opcional → Conferir e gerar relatório de fecho. Imprimir talão 80mm ou A4; reabrir com justificação para corrigir. [Regras de caixa](ARTIGOS-E-VENDAS.md#movimentos-e-abertura-de-caixa).
- Só líder/Responsável: **Resumo do dia**, oculto à receção; escolher data, exportar CSV/imprimir A4. Trocar gabinete para outra loja.

## 7. Verificação final (checklist de 10 pontos)

- [ ] Lojas criadas e fusos certos.
- [ ] Contas/acessos corretos, password por canal privado.
- [ ] Horários publicados para responsáveis de cada loja.
- [ ] Máquinas, limpeza e publicação/fotos revistas em cada loja.
- [ ] Serviços associados à máquina com ocupação correta.
- [ ] Slug, aviso, serviços e capa guardados por loja.
- [ ] `/lojas` testada anónima, capas/contactos/Ver loja/Marcar.
- [ ] PINs atribuídos (confirmar mecanismo) e modelo validado juridicamente.
- [ ] Ensaio com ficha sintética: recolher → assinar → copiar/PDF → sair com PIN.
- [ ] Ensaio de fecho como receção; Resumo do dia só líder/responsável.
