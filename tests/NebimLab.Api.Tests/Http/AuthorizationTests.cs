using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using NebimLab.Api.Data;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public sealed class AuthorizationTests
{
    [Fact]
    public async Task Production_ValidatesTokenWithOidcDiscovery()
    {
        const string authority = "https://nebimlab-issuer.example.test";
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        await using var baseFactory = new ProductApiFactory(connection, signInAsAdmin: false, configureTestTrust: false);
        Exception? authenticationFailure = null;
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Authentication:Schemes:Bearer:Authority"] = authority,
                    ["Authentication:Schemes:Bearer:Audience"] = TestTokens.Audience
                }));
            builder.ConfigureTestServices(services =>
            {
                services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,
                    options => options.BackchannelHttpHandler = new DiscoveryHandler(authority));
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.Events.OnAuthenticationFailed = context =>
                    {
                        authenticationFailure = context.Exception;
                        return Task.CompletedTask;
                    };
                });
            });
        });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.Create("ReadOnly", issuer: authority));
        using var response = await client.GetAsync("/api/products");

        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"{response.StatusCode}: {authenticationFailure}");
    }

    [Theory]
    [InlineData("Development", HttpStatusCode.OK)]
    [InlineData("Production", HttpStatusCode.Unauthorized)]
    public async Task LocalSigningKey_IsAcceptedOnlyInDevelopment(string environment, HttpStatusCode expected)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        await using var baseFactory = new ProductApiFactory(connection, signInAsAdmin: false);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Authentication:Schemes:Bearer:ValidIssuer"] = TestTokens.Issuer,
                    ["Authentication:Schemes:Bearer:ValidAudiences:0"] = TestTokens.Audience,
                    ["Authentication:Schemes:Bearer:SigningKeys:0:Issuer"] = TestTokens.Issuer,
                    ["Authentication:Schemes:Bearer:SigningKeys:0:Value"] = Convert.ToBase64String(key)
                }));
        });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        var jwt = new JwtSecurityToken(TestTokens.Issuer, TestTokens.Audience,
            [new Claim("sub", "synthetic-user"), new Claim("role", "ReadOnly")],
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256));
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));

        using var response = await client.GetAsync("/api/products");

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("expired")]
    [InlineData("signature")]
    [InlineData("no-subject")]
    public async Task CatalogRead_RejectsMissingOrInvalidTokens(string failure)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await using var factory = new ProductApiFactory(connection, signInAsAdmin: false);
        using var client = CreateClient(factory);
        var token = failure switch
        {
            "missing" => null,
            "malformed" => "invalid-token",
            "issuer" => TestTokens.Create("Admin", issuer: "wrong-issuer"),
            "audience" => TestTokens.Create("Admin", audience: "wrong-audience"),
            "expired" => TestTokens.Create("Admin", expired: true),
            "signature" => TestTokens.Create("Admin", invalidSignature: true),
            "no-subject" => TestTokens.Create("Admin", noSubject: true),
            _ => throw new ArgumentOutOfRangeException(nameof(failure))
        };
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.GetAsync("/api/products");

        await AssertDeniedAsync(response, HttpStatusCode.Unauthorized);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Null(challenge.Parameter);
    }

    [Theory]
    [InlineData("ReadOnly", "GET", "/api/products", HttpStatusCode.OK)]
    [InlineData("ReadOnly", "GET", "/api/orders/1", HttpStatusCode.Forbidden)]
    [InlineData("ReadOnly", "POST", "/api/categories", HttpStatusCode.Forbidden)]
    [InlineData("Warehouse", "POST", "/api/products/1/stock-movements", HttpStatusCode.NotFound)]
    [InlineData("Warehouse", "POST", "/api/orders", HttpStatusCode.Forbidden)]
    [InlineData("Warehouse", "POST", "/api/orders/1/fulfill", HttpStatusCode.NotFound)]
    [InlineData("Sales", "POST", "/api/orders", HttpStatusCode.NotFound)]
    [InlineData("Sales", "POST", "/api/orders/1/cancel", HttpStatusCode.NotFound)]
    [InlineData("Sales", "POST", "/api/orders/1/fulfill", HttpStatusCode.Forbidden)]
    [InlineData("Sales", "POST", "/api/products/1/stock-movements", HttpStatusCode.Forbidden)]
    [InlineData("Sales", "PUT", "/api/categories/1", HttpStatusCode.Forbidden)]
    [InlineData("Warehouse", "DELETE", "/api/categories/1", HttpStatusCode.Forbidden)]
    [InlineData("Admin", "POST", "/api/categories", HttpStatusCode.Created)]
    [InlineData("Unknown", "GET", "/api/products", HttpStatusCode.Forbidden)]
    public async Task Policy_AllowsOnlyAssignedRoles(string role, string method, string route, HttpStatusCode expected)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        await using var factory = new ProductApiFactory(connection, signInAsAdmin: false);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        using var client = CreateClient(factory);
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(role));
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new
            {
                name = "Synthetic category",
                quantityDelta = 1,
                items = new[] { new { productId = 1, quantity = 1 } }
            });
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        using var response = await client.SendAsync(request);

        if (expected == HttpStatusCode.Forbidden)
        {
            await AssertDeniedAsync(response, expected);
        }
        else
        {
            Assert.Equal(expected, response.StatusCode);
        }
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    private static async Task AssertDeniedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal((int)status, problem.Status);
        Assert.True(problem.Extensions.ContainsKey("traceId"));
        Assert.Null(problem.Detail);
    }

    private sealed class DiscoveryHandler(string authority) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = ((RsaSecurityKey)TestTokens.VerificationKey).Parameters;
            var content = request.RequestUri?.AbsoluteUri switch
            {
                var uri when uri == authority + "/.well-known/openid-configuration" =>
                    JsonContent.Create(new { issuer = authority, jwks_uri = authority + "/keys" }),
                var uri when uri == authority + "/keys" =>
                    JsonContent.Create(new
                    {
                        keys = new[]
                        {
                            new { kty = "RSA", use = "sig", alg = "RS256",
                                n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) }
                        }
                    }),
                _ => throw new InvalidOperationException("Unexpected metadata request.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
