> **Substituído (2026-10-19) por [COMUNICACOES.md](COMUNICACOES.md).** Esta proposta partia de um cliente REST da uSendit e de um projeto `Communications.Billing` próprio. A API real (especificação v2.3.2 e WSDL) é SOAP/HTTPS POST, não tem subutilizadores nem transferências de créditos, e a carteira ficou em `admin.sms_wallets`/`admin.sms_ledger` dentro do módulo `GabineteFlow.Communications`. Mantido apenas como histórico.

# Especificação de Arquitetura: Módulo Dedicado de Telecomunicações & Carteira de SMS

> **Status:** Aprovado para Implementação  
> **Target:** `backend/src/GabineteFlow.Communications.Billing/`  
> **Documentação de Referência:** Módulos e Finanças SaaS GabineteFlow  

---

## 1. Justificação e Princípio Nuclear

### Porquê um `.csproj` Isolado?
Comunicações por SMS envolvem **custos financeiros reais e imediatos por cada requisição**. Se o código de faturação, contagem e rate-limiting de SMS estiver misturado com o domínio clínico ou com o envio geral de emails:
1. **Risco de Fuga Financeira (*Money Leak*):** Um bug num loop de reagendamentos ou um retry descontrolado num worker de background pode disparar milhares de chamadas à API da USendIt e esvaziar a conta da plataforma em minutos.
2. **Concorrência Atómica:** A verificação e o desconto do saldo da clínica têm de ser blindados a nível de base de dados (`SELECT ... FOR UPDATE` ou transação imutável de ledger) para evitar que duas rececionistas em gabinetes diferentes esgotem o saldo em simultâneo.
3. **Independência de Provedores:** O módulo isola completamente a integração com a **USendIt**, **Twilio** ou mocks de teste, sem poluir os serviços clínicos do core.

> [!IMPORTANT]
> **Regra de Ouro:** Nenhuma chamada HTTP para o agregador externo (USendIt) pode ser executada sem que o saldo virtual da organização tenha sido verificado, bloqueado e debitado com sucesso no PostgreSQL.

---

## 2. Estrutura Proposta da Solução

```text
backend/src/
  ├── GabineteFlow.Communications.Billing/               <-- NOVO PROJETO .CSPROJ DEDICADO
  │     ├── Abstractions/
  │     │     ├── ISmsWalletService.cs                  (Gestão de créditos e cotas)
  │     │     ├── ISmsTextMetricsCalculator.cs          (Cálculo exato de GSM-7 vs Unicode)
  │     │     └── ITelephonyProviderClient.cs           (Contrato agnóstico de telecomunicações)
  │     ├── Calculators/
  │     │     └── Gsm7MetricsCalculator.cs              (Algoritmo estrito de 160 vs 70 chars)
  │     ├── Domain/
  │     │     ├── SmsWallet.cs                          (Entidade de carteira por organização)
  │     │     └── SmsTransaction.cs                     (Ledger imutável de débito e recarga)
  │     ├── Providers/USendIt/
  │     │     ├── USendItClient.cs                      (Driver REST para a API da USendIt)
  │     │     ├── USendItConfiguration.cs               (Credenciais Master, SenderName)
  │     │     └── USendItDeliveryWebhookParser.cs       (Parser dos recibos DLR)
  │     ├── Services/
  │     │     ├── SmsWalletService.cs                   (Operações atómicas de saldo)
  │     │     └── PlatformSmsCircuitBreaker.cs          (Pára tudo se o saldo mestre cair)
  │     └── GabineteFlow.Communications.Billing.csproj
```

---

## 3. Motor de Cálculo de Carateres: GSM-7 vs. Unicode (UCS-2)

O protocolo SMS das operadoras de telecomunicações divide as mensagens com base na tabela de carateres padrão GSM 03.38. O calculador implementa as regras:

### Tabela de Segmentação de Custos

| Codificação | Carateres Utilizados | Limite 1 SMS | Limite a partir do 2º SMS (Concatenação) |
|---|---|:---:|:---:|
| **GSM-7 Padrão** | A-Z, a-z, 0-9, pontuação comum, espaço. | **160** carateres | **153** carateres por segmento (7 bytes gastos no cabeçalho UDH) |
| **Unicode (UCS-2)** | Contém **1 ou mais emojis**, caracteres cirílicos ou acentos fora da tabela GSM (ex: determinados símbolos de estética). | **70** carateres | **67** carateres por segmento |

### Modelo de Dados da Métrica (`SmsTextMetrics`)

```csharp
public sealed record SmsTextMetrics(
    int TotalCharacters,
    int CreditUnitsCharged,        // Quantos SMS serão debitados (ex: 1, 2, 3)
    bool IsUnicode,               // Se detetou emojis ou carateres especiais
    int CharactersRemainingInPart,// Carateres que faltam para saltar para o próximo SMS
    int CurrentPartLimit,         // Limite do patamar atual (ex: 160 ou 306)
    IReadOnlyList<char> NonGsmCharactersDetected // Lista de carateres que causaram o encarecimento
);
```

---

## 4. Arquitetura da Carteira Virtual (Sms Wallet Ledger)

O saldo não é um simples número solto que se decrementa sem rasto; funciona como um **extrato bancário (Ledger)** auditável para a clínica e para o administrador da plataforma.

### Schema no PostgreSQL (`admin` ou `billing`)

```sql
-- Carteira de Créditos por Organização
CREATE TABLE admin.sms_wallets (
    "OrganizationId" UUID PRIMARY KEY REFERENCES admin.organizations("Id") ON DELETE CASCADE,
    "MonthlyIncludedCredits" INT NOT NULL DEFAULT 500,
    "ExtraPurchasedCredits" INT NOT NULL DEFAULT 0,
    "CurrentBalance" INT NOT NULL DEFAULT 500,
    "AutoRechargeActive" BOOLEAN NOT NULL DEFAULT FALSE,
    "LowBalanceThreshold" INT NOT NULL DEFAULT 50,
    "LastResetAt" TIMESTAMPTZ NOT NULL,
    "Version" INT NOT NULL DEFAULT 0
);

-- Extrato Imutável de Movimentos de SMS
CREATE TABLE admin.sms_transactions (
    "Id" UUID PRIMARY KEY,
    "OrganizationId" UUID NOT NULL REFERENCES admin.organizations("Id") ON DELETE CASCADE,
    "EstablishmentId" UUID NULL,
    "Amount" INT NOT NULL,                  -- Negativo para envios (-1, -2), Positivo para recargas (+500)
    "BalanceAfter" INT NOT NULL,
    "Type" VARCHAR(32) NOT NULL,             -- 'MonthlyAllocation', 'Dispatch', 'ManualRecharge', 'DeliveryRefund'
    "OutboxMessageId" UUID NULL,             -- Relação direta com a mensagem enviada
    "Description" VARCHAR(256) NOT NULL,
    "CreatedAt" TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_sms_tx_org ON admin.sms_transactions ("OrganizationId", "CreatedAt" DESC);
```

### Mecanismo de Débito com Bloqueio de Concorrência

```csharp
public async Task<SmsDebitResult> TryDebitAsync(Guid organizationId, Guid? establishmentId, int creditsNeeded, Guid outboxMessageId, CancellationToken ct)
{
    await using var tx = await db.Database.BeginTransactionAsync(ct);

    // Bloqueia a linha da carteira da organização para prevenir condições de corrida
    var wallet = await db.SmsWallets
        .FromSqlInterpolated($"SELECT * FROM admin.sms_wallets WHERE \"OrganizationId\" = {organizationId} FOR UPDATE")
        .SingleOrDefaultAsync(ct);

    if (wallet is null || wallet.CurrentBalance < creditsNeeded)
    {
        await tx.RollbackAsync(ct);
        return SmsDebitResult.InsufficientBalance(wallet?.CurrentBalance ?? 0);
    }

    wallet.CurrentBalance -= creditsNeeded;
    wallet.Version++;

    var entry = new SmsTransaction(
        Guid.NewGuid(),
        organizationId,
        establishmentId,
        -creditsNeeded,
        wallet.CurrentBalance,
        "Dispatch",
        outboxMessageId,
        $"Envio de notificação ({creditsNeeded} créditos)",
        clock.GetUtcNow()
    );

    db.SmsTransactions.Add(entry);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);

    return SmsDebitResult.Success(wallet.CurrentBalance);
}
```

---

## 5. Interface com a USendIt (Master Gateway & DLR Webhooks)

1. **Conta Mestre Única:** O GabineteFlow contrata a USendIt como integrador mestre. A USendIt recebe os envios autenticados com o `ApiKey` da plataforma e o nome de remetente aprovado (ex: `GabineteFlow` ou remetente dinâmico da clínica se contratado).
2. **Circuit Breaker Global da Plataforma:**
   * A cada hora (ou quando o saldo de créditos da plataforma estiver baixo), o `PlatformSmsCircuitBreaker` consulta a API da USendIt (`GET /api/v1/account/balance`).
   * Se o saldo do GabineteFlow descer abaixo de **20,00€**, a plataforma suspende envios automáticos e envia um alerta de emergência imediato ao administrador técnico da plataforma para recarregar o saldo do agregador.
3. **Webhooks DLR (Delivery Reports):**
   * Endpoint de retorno: `POST /api/webhooks/usendit/dlr`.
   * Atualiza a tabela `communications.messages`:
     * `Delivered` $\rightarrow$ Paciente recebeu no dispositivo.
     * `Undelivered` / `InvalidNumber` $\rightarrow$ Se o número for inválido ou rejeitado pela rede móvel, o sistema estorna automaticamente os créditos debitados na carteira da clínica com transação `DeliveryRefund`.

---

## 6. Experiência de Utilizador (Frontend Angular)

### 6.1. Contador de Carateres em Tempo Real (No Editor de Modelos de Mensagem)
No componente [`communications.ts`](file:///C:/projects/GabineteFlow/frontend/src/app/features/communications/communications.ts), por baixo do campo de texto da mensagem:

* **Zona Segura:** `125 / 160 carateres • 1 SMS` (Texto Verde / Neutro).
* **Zona de Alerta:** `165 / 306 carateres • 2 SMS (Custo Duplo)` (Texto Âmbar / Laranja).
* **Alerta Crítico de Unicode:** 
  > ⚠️ *Foi detetado um emoji (`😊`) ou caráter especial. O limite máximo foi reduzido para 70 carateres por SMS.*

### 6.2. Widget de Saldo no Dashboard da Clínica
No topo da área de comunicações:
* Barra de progresso: `340 / 500 SMS restantes este mês` (com botão de ação: `[Comprar Pacote Extra]`).
* Histórico com extrato pesquisável: data, paciente, número de carateres e créditos descontados.

---

## 7. Passos de Implementação Recomendados

1. **Fase 1 — Biblioteca de Cálculo & Contratos:** Criar `GabineteFlow.Communications.Billing.csproj` com `Gsm7MetricsCalculator` e testes unitários exaustivos com strings reais, acentos portugueses (`ç`, `ã`, `é`) e emojis.
2. **Fase 2 — Base de Dados:** Adicionar migração EF Core para `admin.sms_wallets` e `admin.sms_transactions`.
3. **Fase 3 — Injeção no Outbox Worker:** O processador em segundo plano do *Transactional Outbox* consulta a carteira antes de invocar o cliente USendIt.
4. **Fase 4 — Componente Angular:** Implementar o contador de carateres inteligente nos formulários de templates.
