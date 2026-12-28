using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Gadbad.Proxy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Gadbad.Tests;

public class ApiClientTests
{
    [Fact]
    public async Task Accepts_an_untrusted_certificate_from_this_computer()
    {
        using var certificate = SelfSigned();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        await using var server = builder.Build();
        server.MapGet("/", () => "secure");
        await server.StartAsync();
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        using var api = new ApiClient();
        using var answer = await api.SendAsync(new Uri(address), "GET", "/", [], new RequestBody([], ""), CancellationToken.None);

        Assert.Equal(200, answer.Status);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("[::1]", true)]
    [InlineData("192.168.1.5", false)]
    [InlineData("localhost.example.com", false)]
    public void Knows_this_computer(string host, bool expected) => Assert.Equal(expected, ApiClient.IsThisComputer(host));

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=nobody", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows can't serve TLS with a key that was never stored, so take it through a PFX.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
