using BoxOffice;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddPragueCounterCaches(o => o.BootstrapServers = "localhost:9092");

// Registering needs no broker: the consumer connects when the host starts.
Console.WriteLine($"Counter registered {services.Count} services");
