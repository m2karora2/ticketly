using Ticketly.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<TicketCreatedConsumer>();

var host = builder.Build();
host.Run();
