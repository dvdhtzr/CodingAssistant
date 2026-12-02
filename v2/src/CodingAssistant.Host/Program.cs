using CodingAssistant.Host.Configuration;
using CodingAssistant.Host.Endpoints;
using CodingAssistant.Host.Errors;
using CodingAssistant.Host.Security;

var builder = WebApplication.CreateBuilder(args);

var options = builder.Configuration.GetSection(CodingAssistantOptions.Section).Get<CodingAssistantOptions>()
    ?? new CodingAssistantOptions();
var problems = options.Validate();
if (problems.Count > 0)
{
    // Fail before opening any listener.
    throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
}

builder.WebHost.UseUrls(options.BindUrl);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxRequestBodySize = 16 * 1024;
    kestrel.AddServerHeader = false;
});

// Default request logs can contain raw URLs and query strings.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);

var ownerToken = new OwnerToken(options.OwnerToken);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(ownerToken);
builder.Services.AddSingleton(services =>
    new BrowserSessions(ownerToken.Key, services.GetRequiredService<TimeProvider>()));

var app = builder.Build();
app.UseCodingAssistantSecurity();

var api = app.MapGroup("/api").WithErrorMapping();
app.MapSystemEndpoints(api);

app.Run();

/// <summary>Entry point; public so integration tests can host the app.</summary>
public partial class Program;
