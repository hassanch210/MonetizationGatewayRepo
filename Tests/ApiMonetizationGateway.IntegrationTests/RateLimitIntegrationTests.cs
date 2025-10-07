using System;
using System.Net;
using System.Threading.Tasks;
using ApiMonetizationGateway.Shared.DTOs;
using ApiMonetizationGateway.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace ApiMonetizationGateway.IntegrationTests;

public class RateLimitIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly string _seededToken;

    private const string JwtKey = "IntegrationTestsSecretKey_AtLeast256Bits_Long_Long_Long";
    private const string JwtIssuer = "ApiMonetizationGateway";
    private const string JwtAudience = "ApiMonetizationGatewayUsers";

    public RateLimitIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;

        Environment.SetEnvironmentVariable("JWT__KEY", JwtKey);
        Environment.SetEnvironmentVariable("JWT__ISSUER", JwtIssuer);
        Environment.SetEnvironmentVariable("JWT__AUDIENCE", JwtAudience);

        // Downstream stub
        _factory.StubServer
            .Given(Request.Create().WithPath("/api/users/*").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("{}"));

        using var scope = _factory.Services.CreateScope();

        // Seed DB with user and token for JWT validation
        var db = scope.ServiceProvider.GetRequiredService<ApiMonetizationGateway.Shared.Data.ApiMonetizationContext>();
        var user = db.Users.FirstOrDefault(u => u.Email == "rl@example.com");
        if (user == null)
        {
            user = new ApiMonetizationGateway.Shared.Models.User { Email = "rl@example.com", FirstName = "Rate", LastName = "Limit", IsActive = true };
            db.Users.Add(user);
            db.SaveChanges();
        }
        _seededToken = JwtHelper.GenerateToken(user.Id, JwtKey, JwtIssuer, JwtAudience, TimeSpan.FromHours(1));
        var existingTokens = db.UserTokens.Where(t => t.UserId == user.Id).ToList();
        if (existingTokens.Any())
        {
            db.UserTokens.RemoveRange(existingTokens);
            db.SaveChanges();
        }
        db.UserTokens.Add(new ApiMonetizationGateway.Shared.Models.UserToken { UserId = user.Id, Token = _seededToken, ExpiresAt = DateTime.UtcNow.AddHours(1), IsActive = true });
        db.SaveChanges();

        // Prepare Redis tier info with very low limits to trigger 429 quickly
        var redis = scope.ServiceProvider.GetRequiredService<IRedisService>();
        var tier = new UserTierInfoDto { UserId = user.Id, TierId = 1, TierName = "Free", RateLimit = 1, MonthlyQuota = 1, ExpiresAt = DateTime.UtcNow.AddDays(1) };
        redis.SetAsync($"user_tier_info:{user.Id}", tier, TimeSpan.FromHours(1)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ExceedingRateLimit_Returns429()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _seededToken);

        // First request should pass (within quota and rate)
        var ok = await client.GetAsync("/api/users/profile");
        ok.StatusCode.Should().Be(HttpStatusCode.OK);

        // Second immediate request should hit per-second rate limit or monthly quota
        var limited = await client.GetAsync("/api/users/profile");
        limited.StatusCode.Should().Be((HttpStatusCode)429);
        limited.Headers.Contains("Retry-After").Should().BeTrue();
    }
}
