using System;
using System.Text;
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
        using var dlqProducer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = config["Kafka:BootstrapServers"] }).Build();
        consumer.Subscribe(config["Kafka:Topic"]);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var result = consumer.Consume(ct);
                TicketCreatedMessage? message;
                try
                {
                    message = JsonSerializer.Deserialize<TicketCreatedMessage>(result.Message.Value, Json);
                }
                catch (JsonException)
                {
                    SendToDlq(dlqProducer, result, "invalid json");
                    consumer.Commit(result);
                    continue;
                }
                //bool handled = false;
                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        logger.LogInformation("New ticket {TicketId} from {CustomerId}: {Title}", message?.TicketId, message?.CustomerId, message?.Title);
                        break;
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Attempt {Attempt} failed for ticket {TicketId}", attempt, message?.TicketId);
                        if (attempt < 3)
                        {
                            Thread.Sleep(1000 * attempt);
                        }
                        else
                        {
                            SendToDlq(dlqProducer, result, "processing failed");
                            break;
                        }
                    }
                }
                consumer.Commit(result);
            }
        }
        catch (OperationCanceledException) { }
        finally { consumer.Close(); }
    }

    private void SendToDlq(IProducer<string, string> producer, ConsumeResult<string, string> result, string reason)
    {
        var headers = new Headers { { "error", Encoding.UTF8.GetBytes(reason) } };
        producer.ProduceAsync(config["Kafka:DlqTopic"], new Message<string, string>
        {
            Key = result.Message.Key,
            Value = result.Message.Value,
            Headers = headers
        }).GetAwaiter().GetResult();
    }
}