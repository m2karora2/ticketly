using Microsoft.EntityFrameworkCore;
using Ticketly.Api.Data;
using Ticketly.Api.Events;

namespace Ticketly.Api.Outbox;

public class OutboxProcessor(TicketlyDbContext db, IEventPublisher publisher)
{
    public const int BatchSize = 50;

    public async Task<int> ProcessBatchAsync(CancellationToken ct = default)
    {
        var pending = await db.OutboxMessages
            .Where(o => o.PublishedAt == null)
            .OrderBy(o => o.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        foreach (var message in pending)
        {
            await publisher.PublishAsync(message.Topic, message.Key, message.Payload, ct);
            message.PublishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);   // mark each row right after it was sent
        }

        return pending.Count;
    }
}