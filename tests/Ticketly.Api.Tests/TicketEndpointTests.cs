using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Ticketly.Api.Data;
using Ticketly.Api.Domain;
using Ticketly.Api.Events;
using Ticketly.Api.Tickets;
using Microsoft.EntityFrameworkCore;

namespace Ticketly.Api.Tests;

public class TicketEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClientFor("alice", "customer");

    [Fact]
    public async Task Create_ticket_with_valid_data_returns_201()
    {
        var body = new { title = "Can't export invoices", description = "Export button does nothing", priority = "High" };

        var response = await _client.PostAsJsonAsync("/tickets", body);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Create_ticket_with_blank_title_returns_400()
    {
        var body = new { title = "", description = "Export button does nothing", priority = "High" };

        var response = await _client.PostAsJsonAsync("/tickets", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        var errors = json!["errors"]!.AsObject();
        Assert.Contains(errors, e => e.Key.Equals("title", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Create_ticket_with_title_over_200_chars_returns_400()
    {
        var body = new { title = new string('x', 201), description = "Export button does nothing", priority = "High" };

        var response = await _client.PostAsJsonAsync("/tickets", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        var errors = json!["errors"]!.AsObject();
        Assert.Contains(errors, e => e.Key.Equals("title", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Get_ticket_returns_the_created_ticket()
    {
        var body = new { title = "Can't export invoices", description = "Export button does nothing", priority = "High" };
        var created = await _client.PostAsJsonAsync("/tickets", body);
        var location = created.Headers.Location!;

        var response = await _client.GetAsync(location);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        Assert.Equal("Can't export invoices", json!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task Get_ticket_that_does_not_exist_returns_404()
    {
        var response = await _client.GetAsync($"/tickets/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task List_tickets_caps_page_size_at_50()
    {
        var response = await _client.GetAsync("/tickets?pageSize=100000");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        Assert.Equal(50, json!["pageSize"]!.GetValue<int>());
    }

    [Fact]
    public async Task List_tickets_returns_highest_priority_first()
    {
        var lowId = await CreateTicketAsync("Low");
        var urgentId = await CreateTicketAsync("Urgent");

        var response = await _client.GetAsync("/tickets?status=Open&pageSize=50");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        var ids = json!["items"]!.AsArray()
            .Select(i => i!["id"]!.GetValue<string>())
            .ToList();

        var urgentIndex = ids.IndexOf(urgentId);
        var lowIndex = ids.IndexOf(lowId);

        Assert.True(urgentIndex >= 0 && lowIndex >= 0, "both tickets should be on the first page");
        Assert.True(urgentIndex < lowIndex);
    }

    [Fact]
    public async Task Create_ticket_without_login_returns_401()
    {
        var client = factory.CreateClient();   // plain client: no headers, so anonymous

        var response = await client.PostAsJsonAsync("/tickets",
            new { title = "No login", description = "should be rejected" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Customer_cannot_read_another_users_ticket()
    {
        var bob = factory.CreateClientFor("bob", "support");
        var alice = factory.CreateClientFor("alice", "customer");

        var created = await bob.PostAsJsonAsync("/tickets",
            new { title = "Bob's ticket", description = "Created by bob" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = await created.Content.ReadFromJsonAsync<JsonNode>();
        var ticketId = json!["id"]!.GetValue<Guid>();

        // Control: the ticket really exists, bob can read it
        var asBob = await bob.GetAsync($"/tickets/{ticketId}");
        Assert.Equal(HttpStatusCode.OK, asBob.StatusCode);

        // The actual rule: alice is not the owner
        var asAlice = await alice.GetAsync($"/tickets/{ticketId}");
        Assert.Equal(HttpStatusCode.NotFound, asAlice.StatusCode);
    }

    [Fact]
    public async Task Customer_list_only_contains_their_own_tickets()
    {
        var customerId = $"customer-{Guid.NewGuid()}";
        var customer = factory.CreateClientFor(customerId, "customer");
        var staff = factory.CreateClientFor("bob", "support");

        var mine = await customer.PostAsJsonAsync("/tickets",
            new { title = "Mine", description = "Created by the customer" });
        Assert.Equal(HttpStatusCode.Created, mine.StatusCode);

        var notMine = await staff.PostAsJsonAsync("/tickets",
            new { title = "Not mine", description = "Created by staff" });
        Assert.Equal(HttpStatusCode.Created, notMine.StatusCode);

        var list = await customer.GetFromJsonAsync<JsonNode>("/tickets");

        Assert.Equal(1, list!["totalCount"]!.GetValue<int>());
        foreach (var item in list["items"]!.AsArray())
            Assert.Equal(customerId, item!["customerId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Customer_cannot_update_ticket()
    {
        var customer = factory.CreateClientFor("alice", "customer");

        var response = await customer.PostAsJsonAsync("/tickets",
            new { title = "Alice Ticket", description = "Created by the customer Alice" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        var ticketId = json!["id"]!.GetValue<Guid>();

        var patchResponse = await customer.PatchAsJsonAsync($"/tickets/{ticketId}",
            new { status = TicketStatus.InProgress });

        Assert.Equal(HttpStatusCode.Forbidden, patchResponse.StatusCode);
    }

    [Fact]
    public async Task Support_can_assign_and_resolve_ticket()
    {
        var customer = factory.CreateClientFor("alice", "customer");
        var support = factory.CreateClientFor("bob", "support");

        var response = await customer.PostAsJsonAsync("/tickets",
            new { title = "Alice Ticket", description = "Created by the customer Alice" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        var ticketId = json!["id"]!.GetValue<Guid>();

        var patchResponse = await support.PatchAsJsonAsync($"/tickets/{ticketId}",
            new { status = "Resolved", assignToMe = true });
        Assert.Equal(HttpStatusCode.OK, patchResponse.StatusCode);
        var check = await customer.GetAsync($"/tickets/{ticketId}");
        var saved = await check.Content.ReadFromJsonAsync<JsonNode>();
        Assert.NotNull(saved!["resolvedAt"]);
        Assert.Equal("bob", saved["assigneeId"]!.GetValue<string>());
        Assert.Equal("Resolved", saved!["status"]!.GetValue<string>());
        Assert.Equal("bob", saved["assigneeName"]!.GetValue<string>());
    }
    private async Task<string> CreateTicketAsync(string priority)
    {
        var body = new { title = $"{priority} ticket", description = "Test", priority };
        var response = await _client.PostAsJsonAsync("/tickets", body);
        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        return json!["id"]!.GetValue<string>();
    }

    private static async Task<Guid> CreateTicketForAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/tickets",
            new { title = "Test ticket", description = "Created by a test" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        return json!["id"]!.GetValue<Guid>();
    }

    [Fact]
    public async Task Customer_can_comment_on_own_ticket()
    {
        var alice = factory.CreateClientFor("alice", "customer");
        var ticketId = await CreateTicketForAsync(alice);

        var response = await alice.PostAsJsonAsync($"/tickets/{ticketId}/comments",
            new { body = "Any update?" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonNode>();
        Assert.Equal("alice", json!["authorId"]!.GetValue<string>());
        Assert.False(json["isInternal"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Customer_cannot_comment_on_another_users_ticket()
    {
        var bob = factory.CreateClientFor("bob", "support");
        var alice = factory.CreateClientFor("alice", "customer");
        var ticketId = await CreateTicketForAsync(bob);

        var response = await alice.PostAsJsonAsync($"/tickets/{ticketId}/comments",
            new { body = "Not my ticket" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Customer_cannot_post_internal_note()
    {
        var alice = factory.CreateClientFor("alice", "customer");
        var ticketId = await CreateTicketForAsync(alice);

        var response = await alice.PostAsJsonAsync($"/tickets/{ticketId}/comments",
            new { body = "Sneaky", isInternal = true });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Customer_does_not_see_internal_notes_but_support_does()
    {
        var alice = factory.CreateClientFor("alice", "customer");
        var bob = factory.CreateClientFor("bob", "support");
        var ticketId = await CreateTicketForAsync(alice);

        var publicNote = await bob.PostAsJsonAsync($"/tickets/{ticketId}/comments",
            new { body = "We are looking into it", isInternal = false });
        var internalNote = await bob.PostAsJsonAsync($"/tickets/{ticketId}/comments",
            new { body = "Customer seems confused, escalate", isInternal = true });
        Assert.Equal(HttpStatusCode.Created, publicNote.StatusCode);
        Assert.Equal(HttpStatusCode.Created, internalNote.StatusCode);

        var asAlice = await alice.GetFromJsonAsync<JsonNode>($"/tickets/{ticketId}");
        var asBob = await bob.GetFromJsonAsync<JsonNode>($"/tickets/{ticketId}");

        Assert.Single(asAlice!["comments"]!.AsArray());
        Assert.False(asAlice["comments"]![0]!["isInternal"]!.GetValue<bool>());
        Assert.Equal(2, asBob!["comments"]!.AsArray().Count);
    }


    [Fact]
    public async Task Create_ticket_saves_an_outbox_message_with_the_ticket()
    {
        var ticketId = await CreateTicketForAsync(_client);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketlyDbContext>();
        var row = await db.OutboxMessages.SingleAsync(o => o.Key == ticketId.ToString());

        Assert.Equal("ticket-created", row.Topic);
        Assert.Null(row.PublishedAt);
        var evt = JsonSerializer.Deserialize<TicketCreated>(row.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(ticketId, evt.TicketId);
        Assert.Equal("alice", evt.CustomerId);
        Assert.Equal("Test ticket", evt.Title);
    }

    [Fact]
    public async Task Outbox_processor_publishes_pending_messages_exactly_once()
    {
        var ticketId = await CreateTicketForAsync(_client);

        await factory.DrainOutboxAsync();

        var published = Assert.Single(factory.Events.Published, p => p.Key == ticketId.ToString());
        Assert.Equal("ticket-created", published.Topic);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketlyDbContext>();
        var row = await db.OutboxMessages.SingleAsync(o => o.Key == ticketId.ToString());
        Assert.NotNull(row.PublishedAt);

        await factory.DrainOutboxAsync();   // a second run must not send it again
        Assert.Single(factory.Events.Published, p => p.Key == ticketId.ToString());
    }

}