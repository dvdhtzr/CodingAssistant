using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CodingAssistant.Host.Tests;

/// <summary>Reads the refusals of the API.</summary>
internal static class ApiErrors
{
    public static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();

    public static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code) =>
        Assert.Equal((status, code), (response.StatusCode, await CodeOf(response)));
}
