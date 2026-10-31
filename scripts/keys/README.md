# Chaves SSH do painel Admin

Guardar as chaves privadas em `scripts/keys/`. O script `Painel-Admin-VPS.ps1` procura primeiro uma chave do host (`clinica.exemplo.pt.key`, `.pem` ou sem extensão) e depois uma genérica (`vps.key`, `vps.pem`, `id_ed25519` ou `id_rsa`).

Também é possível indicar o ficheiro explicitamente:

```powershell
.\scripts\Painel-Admin-VPS.ps1 cliente.pt -ChaveSsh "caminho\para\chave.pem"
```

Só este README é versionado; as chaves desta pasta são ignoradas pelo Git. Ao trocar de máquina, transferir as chaves necessárias por um meio seguro, separadamente do repositório, ou configurar o ssh-agent. Nunca adicionar chaves privadas a commits.
