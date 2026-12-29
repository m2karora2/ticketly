using Ticketly.Api.Events;

namespace Ticketly.Api.Tests;

public class FakeEventPublisher : IEventPublisher
{
    public List<(string Topic, string Key, string Payload)> Published { get; } = [];

    public Task PublishAsync(string topic, string key, string payload, CancellationToken ct = default)
    {
        lock (Published) Published.Add((topic, key, payload));
        return Task.CompletedTask;
    }
}