using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CodingAssistant.Host.Tests;

/// <summary>Hosts the v2 app in memory with a fixed test owner token and a temporary data directory.</summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public const string OwnerToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string _dataDirectory =
        Path.Combine(Path.GetTempPath(), "ca-v2-test-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CodingAssistant:OwnerToken", OwnerToken);
        builder.UseSetting("CodingAssistant:DataDirectory", _dataDirectory);
    }

    public HttpClient CreateAuthenticatedClient(string token = OwnerToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}
