# Coordenação dos agentes

## Protocolo

1. Antes de começar e de editar ficheiros partilhados, ler o diff e as reservas relevantes: `rg -n "^### .*(em curso|por assumir)" docs/COORDENACAO-AGENTES.md`.
2. Reservar no topo com `### AAAA-MM-DD — <Agente> — <tema> (em curso)`: dono, âmbito, ficheiros/métodos, dependências, prova e exclusões. Pedidos usam `<Origem> → <Destino>` e `(por assumir)`; o destinatário responde `<Destino> → <Origem>` e reserva antes de editar.
3. Sobreposição exige passagem explícita. Delimitar métodos, sem reformatação por arrasto. Migration e snapshot têm um dono de cada vez. Reler antes de escrever e preservar mudanças concorrentes.
4. Não presumir libertação por idade. Confirmar trabalho ativo antes de retirar reservas; levar pendências duradouras ao [estado do produto](ESTADO-PRODUTO.md). Janela de validação, commit ou push exige árvore estável.
5. Se alterações alheias impedirem compilação, usar uma `git worktree` isolada. Antes de reescrever dados de dev, confirmar que ninguém os usa.
6. Fechar com `(concluído)`, ficheiros, comandos/resultados, limites, reservas libertadas e responsável/revisão da validação conjunta. Distinguir revisão, teste local, fornecedor simulado e prova real. Mudanças depois da validação exigem nova passagem antes da entrega.
7. Commit, push, publicação, mensagens e operações sobre dados exigem autorização aplicável. Contentores só com pedido explícito.
8. Entradas até cerca de oito linhas. Logs em `.local/`, detalhes no Git. Retirar entradas fechadas após registar provas e pendências na fonte respetiva.

## Reservas e pedidos

### 2026-12-09 — Codex — Recuperação de envio, foco e pesquisa de vagas (concluído)

Âmbito libertado: recuperação, teclado e pesquisas Angular. Opus 5.5 colaborou na solução; novas sessões Codex e Opus fizeram revisão cruzada. Codex revalidou os ajustes finais sobre `4cd2e89` e alterações locais: 76 testes Angular, nove cenários Edge com API simulada e build Angular de produção. Gate integral e aceitação em telemóvel físico pendentes.

### 2026-12-09 — Codex — Percurso móvel da marcação pública (concluído)

Âmbito libertado: seleção de horário, revisão, comprovativo Angular e quatro referências móveis. Opus 5.5 reviu o percurso; Codex validou sobre `4cd2e89` com as alterações locais: 70 testes Angular, 15 cenários Edge com API simulada e build Angular de produção. Gate completo e aceitação em telemóvel físico pendentes.

### 2026-12-09 — Codex — Recuperação da marcação pública e foco da gaveta (concluído)

Âmbito libertado: marcação pública, shell Angular e regressões. Codex validou sobre `4cd2e89` com as alterações locais: 93 testes Angular dirigidos e 29 cenários Edge com API simulada, incluindo 390/1440 px na recuperação. Gate completo e aceitação em telemóvel físico pendentes.
