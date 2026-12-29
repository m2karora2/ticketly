using System.Text.Json;

namespace Ticketly.Api.Outbox;

public class OutboxMessage
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Topic { get; set; }
    public required string Key { get; set; }
    public required string Payload { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }   // null = not sent yet

    public static OutboxMessage Create<T>(string topic, string key, T message) => new()
    {
        Topic = topic,
        Key = key,
        Payload = JsonSerializer.Serialize(message, Json)
    };
}