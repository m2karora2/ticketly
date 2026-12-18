using System.Text.Json;
using Confluent.Kafka;

namespace Ticketly.Api.Events;

public sealed class KafkaEventPublisher(IProducer<string, string> producer) : IEventPublisher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task PublishAsync<T>(string topic, string key, T message, CancellationToken ct = default)
    {
        var value = JsonSerializer.Serialize(message, Json);
        await producer.ProduceAsync(topic, new Message<string, string> { Key = key, Value = value }, ct);
    }
}