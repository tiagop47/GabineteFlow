# Plataforma multi-instância numa VPS partilhada

Decisão do utilizador (19–20/11/2026). Substitui a proposta de plataforma partilhada multi-empresa (RLS, fases F1–F6), que fica arquivada nos branches `wt/f1a` e `wt/f1b` (só se reaproveitam a correção das escritas de pacientes e a normalização de hostnames).

## Modelo
- **Uma instalação por cliente** (empresa), com o código e as regras de [instalação única](INSTALACAO-EMPRESA-UNICA.md): uma empresa, vários gabinetes, `InstallationCompany` ativo. Sem RLS, filtros globais ou seleção entre empresas.
- **Várias instalações na mesma VPS.** Serviços únicos da plataforma em `compose.plataforma.yaml`: PostgreSQL (uma base **e um papel próprios por cliente**; cada API só acede à sua base), Caddy (encaminha por hostname em 80/443; um ficheiro de site por cliente; domínio próprio = um site), backup (por base), rede Docker partilhada. Painel Admin: único ou por cliente — por decidir.
- **Pilha por cliente** a partir de um **modelo único** `compose.cliente.yaml`: `app` (API + Angular + workers) e `migrate`; um projeto Compose por cliente com o seu `.env` (domínio, credenciais da base, chaves, limites de memória).

## Operação (por fazer)
Ponto de entrada único de gestão (`gf-clientes listar|novo|suspender|remover|atualizar|backup|restaurar|logs|estado`):
- `novo`: base + papel, segredos, `.env`, site Caddy, arranque, recarga do proxy, verificação de saúde.
- `atualizar`: por cliente, backup → migrations → novo `app` → saúde; para à primeira falha, com reversão.
- `suspender` desliga sem apagar dados; `remover` exige confirmação e backup final verificado.
- Backup e restauro por base, sem afetar os restantes clientes.
Acesso do Windows por túnel SSH (`scripts/Painel-Admin-VPS*.ps1`) com seleção de cliente, só em loopback, chave SSH, sem credenciais SMS de produção locais.

## Invariantes
Nenhuma instância acede à base de outra (papéis por base, sem superutilizador na app); limites de recursos por contentor; não eliminar o último backup recuperável antes de verificar o novo; nunca `docker compose down -v`; scripts `.sh` em LF.

## Migração da VPS atual
Operação própria e autorizada: backup verificado, transferir a base para o PostgreSQL partilhado, arrancar a pilha do cliente, validar, manter reversão.
