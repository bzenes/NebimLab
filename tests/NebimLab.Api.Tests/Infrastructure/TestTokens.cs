using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace NebimLab.Api.Tests.Infrastructure;

internal static class TestTokens
{
    internal const string Issuer = "nebimlab-tests";
    internal const string Audience = "nebimlab-api-tests";
    private static readonly RSAParameters SigningParameters = GenerateKey();

    internal static SecurityKey VerificationKey { get; } = new RsaSecurityKey(new RSAParameters
    {
        Modulus = SigningParameters.Modulus,
        Exponent = SigningParameters.Exponent
    });

    internal static string Create(string role, string issuer = Issuer, string audience = Audience,
        bool expired = false, bool invalidSignature = false, bool noSubject = false)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim> { new("role", role) };
        if (!noSubject)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, "synthetic-user"));
        }

        var key = new RsaSecurityKey(invalidSignature ? GenerateKey() : SigningParameters);
        var token = new JwtSecurityToken(issuer, audience, claims,
            now.AddMinutes(-10), expired ? now.AddMinutes(-5) : now.AddMinutes(5),
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static RSAParameters GenerateKey()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportParameters(includePrivateParameters: true);
    }
}
