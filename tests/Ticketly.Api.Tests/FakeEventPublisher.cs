using Ticketly.Api.Events;

namespace Ticketly.Api.Tests;

public class FakeEventPublisher : IEventPublisher
{
    public List<(string Topic, string Key, object Message)> Published { get; } = [];

    public Task PublishAsync<T>(string topic, string key, T message, CancellationToken ct = default)
    {
        lock (Published) Published.Add((topic, key, message!));
        return Task.CompletedTask;
    }
}