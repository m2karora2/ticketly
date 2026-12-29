using Confluent.Kafka;

namespace Ticketly.Api.Events;

public sealed class KafkaEventPublisher(IProducer<string, string> producer) : IEventPublisher
{
    public async Task PublishAsync(string topic, string key, string payload, CancellationToken ct = default)
    {
        await producer.ProduceAsync(topic, new Message<string, string> { Key = key, Value = payload }, ct);
    }
}