namespace Ticketly.Api.Events;

public record TicketCreated(
    Guid TicketId,
    string CustomerId,
    string Title,
    string Priority,
    DateTimeOffset CreatedAt);