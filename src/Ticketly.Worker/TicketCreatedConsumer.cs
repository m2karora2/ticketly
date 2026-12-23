using System.Text.Json;
using Confluent.Kafka;

namespace Ticketly.Worker;

public record TicketCreatedMessage(Guid TicketId, string CustomerId, string Title, string Priority, DateTimeOffset CreatedAt);

public class TicketCreatedConsumer(IConfiguration config, ILogger<TicketCreatedConsumer> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Run(stoppingToken);
        return Task.CompletedTask;
    }

    private void Run(CancellationToken ct)
    {
        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = config["Kafka:BootstrapServers"],
            GroupId = config["Kafka:GroupId"],
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<string, string>(consumerConfig).Build();
        consumer.Subscribe(config["Kafka:Topic"]);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var result = consumer.Consume(ct);
                var message = JsonSerializer.Deserialize<TicketCreatedMessage>(result.Message.Value, Json);
                logger.LogInformation("New ticket {TicketId} from {CustomerId}: {Title}",
                    message?.TicketId, message?.CustomerId, message?.Title);
                consumer.Commit(result);
            }
        }
        catch (OperationCanceledException) { }
        finally { consumer.Close(); }
    }
}