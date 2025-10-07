using System;
using System.Threading.Tasks;
using ApiMonetizationGateway.Shared.Services;

namespace ApiMonetizationGateway.IntegrationTests.Fakes;

public class FakeMessageQueueService : IMessageQueueService
{
    public Task PublishAsync<T>(string queueName, T message) where T : class => Task.CompletedTask;
    public Task<T?> ConsumeAsync<T>(string queueName) where T : class => Task.FromResult<T?>(default);
    public void Subscribe<T>(string queueName, Func<T, Task> handler) where T : class { }
    public Task DeclareQueueAsync(string queueName, bool durable = true) => Task.CompletedTask;
}
