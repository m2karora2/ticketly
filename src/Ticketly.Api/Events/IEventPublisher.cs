namespace Ticketly.Api.Events;

public interface IEventPublisher
{
    Task PublishAsync(string topic, string key, string payload, CancellationToken ct = default);
}