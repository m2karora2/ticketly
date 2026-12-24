using System;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Npgsql;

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
        using var db = new NpgsqlConnection(config.GetConnectionString("Default"));
        db.Open();
        using (var init = new NpgsqlCommand(
            "CREATE TABLE IF NOT EXISTS processed_events (event_id uuid PRIMARY KEY, processed_at timestamptz NOT NULL DEFAULT now())", db))
        {
            init.ExecuteNonQuery();
        }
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
                if (message is null)
                {
                    SendToDlq(dlqProducer, result, "empty message");
                    consumer.Commit(result);
                    continue;
                }

                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        using var tx = db.BeginTransaction();
                        if (!TryClaim(db, tx, message.TicketId))
                        {
                            logger.LogInformation("Ticket {TicketId} already processed, skipping", message.TicketId);
                            break;
                        }
                        logger.LogInformation("New ticket {TicketId} from {CustomerId}: {Title}", message.TicketId, message.CustomerId, message.Title);
                        tx.Commit();
                        break;
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Attempt {Attempt} failed for ticket {TicketId}", attempt, message.TicketId);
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

    private static bool TryClaim(NpgsqlConnection db, NpgsqlTransaction tx, Guid eventId)
    {
        using var cmd = new NpgsqlCommand(
            "INSERT INTO processed_events (event_id) VALUES (@id) ON CONFLICT DO NOTHING", db, tx);
        cmd.Parameters.AddWithValue("id", eventId);
        return cmd.ExecuteNonQuery() == 1;
    }
}