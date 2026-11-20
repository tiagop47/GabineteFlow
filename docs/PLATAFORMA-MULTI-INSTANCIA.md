# Plataforma multi-instância numa VPS partilhada

Decisão de 19–20/11/2026. Cada cliente tem uma instalação com uma empresa e vários gabinetes. A aplicação segue o [contrato de instalação única](INSTALACAO-EMPRESA-UNICA.md). A proposta multiempresa com RLS está arquivada nos branches `wt/f1a` e `wt/f1b`.

- `compose.plataforma.yaml` executa um PostgreSQL e um Caddy. O Caddy encaminha pelos hostnames e lê um ficheiro por cliente. Só o Caddy publica portas na Internet. O PostgreSQL usa a rede Docker partilhada.
- `compose.cliente.yaml` é o modelo único. Cada projeto Compose executa uma API com Angular e workers, e aplica migrations em processos de execução única. Cada cliente tem configuração, limites de recursos e chaves próprios.
- Cada base tem um proprietário dedicado para migrations e Admin, um papel de execução para a API e outro de leitura para permissões. Os três logins ficam limitados à base do cliente e não têm privilégios de administração do cluster. A execução e a leitura recebem apenas as permissões necessárias. Os papéis de outros clientes e `PUBLIC` não recebem `CONNECT` na base.
- Cada cliente tem um Admin em loopback, sem rota no Caddy. O processo acompanha a sessão SSH do operador e termina ao fechar o túnel. O navegador usa o certificado TLS da plataforma. A chave privada do certificado fica na VPS.
- As cópias por cliente incluem o dump, a configuração e as chaves. Cada dump é restaurado numa base temporária antes de publicar a cópia cifrada. A chave privada age fica fora da VPS. O restauro exige a identidade da instância e conserva o estado de reconciliação ao pausar entregas.

O [manual da VPS](../deploy/vps/README.md#plataforma-partilhada) descreve instalação, operação, recuperação e migração manual da instalação existente. A aceitação em VPS exige dois clientes sintéticos, teste de isolamento PostgreSQL e das chaves, HTTPS por hostname, túnel Admin e ensaio de reversão. O teste local de `gf-clientes` usa serviços simulados.
