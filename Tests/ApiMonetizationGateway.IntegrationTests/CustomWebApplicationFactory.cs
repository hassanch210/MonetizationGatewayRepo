using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using ApiMonetizationGateway.Shared.Data;
using ApiMonetizationGateway.Shared.Models;
using ApiMonetizationGateway.Shared.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WireMock.Server;

using ApiMonetizationGateway.IntegrationTests.Fakes;

namespace ApiMonetizationGateway.IntegrationTests;

public class CustomWebApplicationFactory : WebApplicationFactory<Program>, IDisposable
{
    private readonly WireMockServer _stubServer;

    public int DownstreamPort => _stubServer.Ports.First();

    public CustomWebApplicationFactory()
    {
        _stubServer = WireMockServer.Start();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
builder.ConfigureAppConfiguration((ctx, cfg) =>
        {
            // Replace existing configuration sources to avoid duplicate Ocelot routes
            cfg.Sources.Clear();
            cfg.AddEnvironmentVariables();

            // Inject an Ocelot configuration that points to our stub server port
            var ocelot = new
            {
                Routes = new[]
                {
                    new
                    {
                        DownstreamPathTemplate = "/api/users/{everything}",
                        DownstreamScheme = "http",
                        DownstreamHostAndPorts = new[] { new { Host = "localhost", Port = DownstreamPort } },
                        UpstreamPathTemplate = "/api/users/{everything}",
                        UpstreamHttpMethod = new[] { "GET", "POST" },
                        AuthenticationOptions = new { AuthenticationProviderKey = "Bearer", AllowedScopes = Array.Empty<string>() }
                    }
                },
                GlobalConfiguration = new { BaseUrl = "http://localhost:5000" }
            };
            var json = JsonSerializer.Serialize(ocelot);
            cfg.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        });

        builder.ConfigureTestServices(services =>
        {
            // Replace DbContext with InMemory provider
            var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<ApiMonetizationContext>));
            if (descriptor != null)
            {
                services.Remove(descriptor);
            }
            services.AddDbContext<ApiMonetizationContext>(opt => opt.UseInMemoryDatabase("GatewayIntegrationTests"));

            // Replace Redis and RabbitMQ with fakes
            var toRemove = services.Where(d => d.ServiceType == typeof(IRedisService) || d.ServiceType.Name.Contains("IConnectionMultiplexer") || d.ServiceType == typeof(IMessageQueueService)).ToList();
            foreach (var rem in toRemove) services.Remove(rem);
            services.AddSingleton<IRedisService, FakeRedisService>();
            services.AddSingleton<IMessageQueueService, FakeMessageQueueService>();

            // Seed database with test user and token after provider is built
            var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApiMonetizationContext>();
            db.Database.EnsureCreated();
        });
    }

    public WireMockServer StubServer => _stubServer;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _stubServer.Stop();
            _stubServer.Dispose();
        }
    }
}
