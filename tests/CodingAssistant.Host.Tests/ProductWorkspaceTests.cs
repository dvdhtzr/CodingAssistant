using System.Net;

namespace CodingAssistant.Host.Tests;

public sealed class ProductWorkspaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Product_shell_serves_only_fixed_assets_independently_of_observatory(bool observatory)
    {
        var root = Path.Combine(Path.GetTempPath(), "ca-v9-web-" + Guid.NewGuid().ToString("N"));
        var assets = Path.Combine(root, "wwwroot", "product", "assets");
        Directory.CreateDirectory(assets);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(assets, "..", "product.html"),
                "<html><title>V9 fixture shell</title></html>", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(assets, "index-a.js"), "/* fixture */", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(assets, "owner-token.dpapi"), "not an asset", TestContext.Current.CancellationToken);
            using var host = new TestHost { QualificationWebRoot = root, ObservatoryEnabled = observatory };
            using var client = host.CreateClient();
            var cancellation = TestContext.Current.CancellationToken;
            using var shell = await client.GetAsync("/", cancellation);
            Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
            Assert.Contains("V9 fixture shell", await shell.Content.ReadAsStringAsync(cancellation));
            Assert.Contains("default-src 'none'", shell.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("no-store", shell.Headers.CacheControl!.ToString());

            using var js = await client.GetAsync("/product/assets/index-a.js", cancellation);
            Assert.Equal(HttpStatusCode.OK, js.StatusCode);
            Assert.Equal("text/javascript", js.Content.Headers.ContentType!.MediaType);
            foreach (var path in new[] { "/product/assets/owner-token.dpapi", "/product/assets/index-a.js.map", "/product/assets/missing.js",
                "/product/product.html", "/product/assets/sub/index-a.js" })
            {
                using var denied = await client.GetAsync(path, cancellation);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            }

            using var api = await client.GetAsync("/api/projects", cancellation);
            Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
            using var standalone = await client.GetAsync("/observatory", cancellation);
            Assert.Equal(observatory ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound, standalone.StatusCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
