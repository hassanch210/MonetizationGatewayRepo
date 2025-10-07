using System;
using System.Net;
using System.Threading.Tasks;
using ApiMonetizationGateway.Shared.Data;
using ApiMonetizationGateway.Shared.DTOs;
using ApiMonetizationGateway.Shared.Models;
using ApiMonetizationGateway.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace ApiMonetizationGateway.IntegrationTests;

public class AuthAndProxyIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly string _seededToken;
    private readonly int _userId;

    private const string JwtKey = "IntegrationTestsSecretKey_AtLeast256Bits_Long_Long_Long";
    private const string JwtIssuer = "ApiMonetizationGateway";
    private const string JwtAudience = "ApiMonetizationGatewayUsers";

    public AuthAndProxyIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;

        // Set environment variables so Gateway uses these values
        Environment.SetEnvironmentVariable("JWT__KEY", JwtKey);
        Environment.SetEnvironmentVariable("JWT__ISSUER", JwtIssuer);
        Environment.SetEnvironmentVariable("JWT__AUDIENCE", JwtAudience);

        // Stub downstream /api/users to return OK JSON
        _factory.StubServer
            .Given(Request.Create().WithPath("/api/users/*").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"ok\":true}"));

        // Seed DB and Redis for token validation and tier info
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiMonetizationContext>();

        var user = db.Users.FirstOrDefault(u => u.Email == "test@example.com");
        if (user == null)
        {
            user = new User { Email = "test@example.com", FirstName = "Test", LastName = "User", IsActive = true };
            db.Users.Add(user);
            db.SaveChanges();
        }
        _userId = user.Id;

        _seededToken = JwtHelper.GenerateToken(_userId, JwtKey, JwtIssuer, JwtAudience, TimeSpan.FromHours(1));
        var existingTokens = db.UserTokens.Where(t => t.UserId == _userId).ToList();
        if (existingTokens.Any())
        {
            db.UserTokens.RemoveRange(existingTokens);
            db.SaveChanges();
        }
        db.UserTokens.Add(new UserToken { UserId = _userId, Token = _seededToken, ExpiresAt = DateTime.UtcNow.AddHours(1), IsActive = true });
        db.SaveChanges();

        var redis = scope.ServiceProvider.GetRequiredService<IRedisService>();
        var userTier = new UserTierInfoDto { UserId = _userId, TierId = 1, TierName = "Free", RateLimit = 5, MonthlyQuota = 1000, ExpiresAt = DateTime.UtcNow.AddDays(1) };
        redis.SetAsync($"user_tier_info:{_userId}", userTier, TimeSpan.FromHours(1)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ProtectedRoute_WithoutBearerToken_Returns401()
    {
        var client = _factory.CreateClient();
        var resp = await client.GetAsync("/api/users/profile");
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        resp.Headers.WwwAuthenticate.ToString().Should().Contain("Bearer");
    }

    [Fact]
    public async Task ProtectedRoute_WithValidToken_ProxiesAndReturns200()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _seededToken);

        var resp = await client.GetAsync("/api/users/profile");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await resp.Content.ReadAsStringAsync();
        json.Should().Contain("\"ok\":true");
    }
}
