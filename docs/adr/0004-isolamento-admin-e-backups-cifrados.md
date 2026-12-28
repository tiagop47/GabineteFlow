# ADR-0004: Isolamento do painel Admin em loopback/SSH e backups cifrados verificados

- **Estado:** Aceite
- **Contexto:** O painel de administração da plataforma (`GabineteFlow.Admin.Api`) permite aprovisionar organizações, gerir módulos/subscrições, repor passwords de líderes e acionar backups. Expor este painel diretamente na internet pública aumenta drasticamente a superfície de ataque.

## Alternativas consideradas

1. **Expor `/admin` atrás do mesmo domínio HTTPS da aplicação clínica:** conveniente, mas sujeito a credential stuffing, exposição de vulnerabilidades web e erro de configuração de WAF/proxy.
2. **Isolamento de rede em loopback + túnel SSH + CA dedicada (escolhida):** o Admin nunca é publicado na interface pública do Caddy da clínica.

## Decisão

- `GabineteFlow.Admin.Api` escuta apenas em loopback/rede interna e é acedido exclusivamente via túnel SSH autenticado por chave (com scripts dedicados em `scripts/Painel-Admin-VPS*.ps1` e certificados emitidos por CA dedicada em multi-instância).
- Todas as páginas administrativas usam CSS local (sem CDNs externos) e `Content-Security-Policy` estrita com `nonce` por pedido (`script-src-attr 'none'`).
- Os backups de base de dados são cifrados em repouso, com agente de retenção e testes automatizados de falha segura, disco cheio, `SIGTERM` e verificação de restauro (`deploy/vps/tests/backup-agent-test.sh`).

## Consequências

- **Positivas:** superfície de ataque administrativa praticamente nula na internet pública; recuperação de desastres continuamente testada em CI.
- **Trade-offs:** requer acesso SSH para operações de plataforma (mitigado pelos scripts de túnel em 1 comando).
