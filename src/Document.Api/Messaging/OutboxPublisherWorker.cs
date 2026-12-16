using Document.Api.Data;
using Microsoft.EntityFrameworkCore;
using Serilog.Context;

namespace Document.Api.Messaging;

public sealed class OutboxPublisherWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqPublisher publisher,
    ILogger<OutboxPublisherWorker> logger) : BackgroundService
{
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxPublisherWorker started.");

        var retryDelay = InitialRetryDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            var publishFailed = false;
            try
            {
                publishFailed = await ProcessPendingMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                publishFailed = true;
                logger.LogError(ex, "Unexpected error in OutboxPublisherWorker loop.");
            }

            try
            {
                await Task.Delay(publishFailed ? retryDelay : InitialRetryDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            retryDelay = publishFailed
                ? TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, MaximumRetryDelay.TotalSeconds))
                : InitialRetryDelay;
        }
    }

    private async Task<bool> ProcessPendingMessagesAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DocumentDbContext>();

        var pending = await db.OutboxMessages
            .Where(m => m.ProcessedAtUtc == null)
            .OrderBy(m => m.OccurredAtUtc)
            .Take(20)
            .ToListAsync(ct);

        if (pending.Count == 0)
            return false;

        var publishFailed = false;
        foreach (var message in pending)
        {
            using (LogContext.PushProperty("CorrelationId", message.CorrelationId))
            {
                try
                {
                    publisher.Publish(
                        message.RoutingKey,
                        message.Payload,
                        message.EventId,
                        message.CorrelationId);

                    message.ProcessedAtUtc = DateTime.UtcNow;
                    message.LastError = null;

                    logger.LogInformation(
                        "Published Outbox Event {EventId} ({EventType}) to RabbitMQ",
                        message.EventId, message.EventType);
                }
                catch (Exception ex)
                {
                    publishFailed = true;
                    message.RetryCount++;
                    message.LastError = ex.Message.Length > 950 ? ex.Message[..950] : ex.Message;

                    logger.LogWarning(
                        ex,
                        "Failed to publish Outbox Event {EventId} (Retry #{RetryCount}). Will retry automatically when RabbitMQ recovers.",
                        message.EventId, message.RetryCount);
                    break;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return publishFailed;
    }
}
