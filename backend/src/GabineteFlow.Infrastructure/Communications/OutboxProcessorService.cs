using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Communications;

public sealed class OutboxProcessorService(
    IServiceScopeFactory scopeFactory,
    ISmsClient smsClient,
    IEmailClient emailClient,
    IConfiguration configuration,
    ILogger<OutboxProcessorService> logger
) : BackgroundService
{
    private readonly TimeSpan pollInterval = TimeSpan.FromSeconds(
        int.TryParse(configuration["Communications:PollIntervalSeconds"], out var sec) && sec > 0 ? sec : 5
    );

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("[OutboxProcessor] Serviço de processamento assíncrono de comunicações iniciado (intervalo: {Interval}s).",
            pollInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processedCount = await ProcessBatchAsync(stoppingToken);

                // Se processámos mensagens, verificamos imediatamente o próximo lote
                if (processedCount > 0)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[OutboxProcessor] Erro durante o ciclo de processamento do Outbox.");
            }

            try
            {
                await Task.Delay(pollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        logger.LogInformation("[OutboxProcessor] Serviço de processamento assíncrono de comunicações terminado.");
    }

    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        if (!CommunicationDeliveryPolicy.SendingEnabled) return 0;
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Usamos uma estratégia de execução do Npgsql se configurada
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var now = DateTimeOffset.UtcNow;

            // Concorrência ultra-robusta com PostgreSQL: FOR UPDATE SKIP LOCKED
            // Garante que múltiplas instâncias ou réplicas da API nunca processam a mesma mensagem em simultâneo
            var messages = await db.OutboxMessages
                .FromSqlInterpolated($"""
                    SELECT * FROM outbox_messages
                    WHERE "Status" = {(int)OutboxMessageStatus.Pending}
                      AND "NextAttemptAt" <= {now}
                    ORDER BY "CreatedAt" ASC
                    LIMIT 10
                    FOR UPDATE SKIP LOCKED
                """)
                .ToListAsync(ct);

            if (messages.Count == 0)
            {
                await tx.CommitAsync(ct);
                return 0;
            }

            logger.LogInformation("[OutboxProcessor] A processar lote de {Count} mensagens...", messages.Count);

            foreach (var message in messages)
            {
                message.MarkProcessing();

                try
                {
                    if (message.Channel == "sms")
                    {
                        var result = await smsClient.SendSmsAsync(
                            message.Recipient,
                            message.Content,
                            null,
                            ct
                        );

                        if (result.Success)
                        {
                            message.MarkDelivered(result.MessageId, DateTimeOffset.UtcNow);
                        }
                        else
                        {
                            message.MarkFailed(result.Error ?? "Falha desconhecida no envio de SMS", DateTimeOffset.UtcNow);
                        }
                    }
                    else if (message.Channel == "email")
                    {
                        var result = await emailClient.SendEmailAsync(
                            message.Recipient,
                            message.RecipientName,
                            message.Subject ?? "Comunicação GabineteFlow",
                            message.Content,
                            null,
                            null,
                            ct
                        );

                        if (result.Success)
                        {
                            message.MarkDelivered(result.MessageId, DateTimeOffset.UtcNow);
                        }
                        else
                        {
                            message.MarkFailed(result.Error ?? "Falha desconhecida no envio de Email", DateTimeOffset.UtcNow);
                        }
                    }
                    else
                    {
                        message.MarkFailed($"Canal de comunicação não suportado: {message.Channel}", DateTimeOffset.UtcNow);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[OutboxProcessor] Exceção inesperada ao despachar mensagem {Id} para {Recipient}",
                        message.Id, LogMask.Contact(message.Recipient));
                    message.MarkFailed($"Exceção: {ex.Message}", DateTimeOffset.UtcNow);
                }
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return messages.Count;
        });
    }
}
