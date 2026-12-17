using System.Net;
using System.Text.Json;

namespace CretFlow.Api.Tests.Runs;

// "Remove them" and "Keep them" as the attention list's dialog sends them (S-055): with the ids of the held links it
// showed.
internal static class HeldRemovalsApi
{
    public const string Changed = "heldRemovalsChanged";

    // The links the attention list shows as held for the flow, by id; none when the flow has no open item for them.
    public static async Task<IReadOnlyList<Guid>> ShownAsync(Browser browser, Guid flowId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/attention?state=open");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return [.. document.RootElement.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("kind").GetString() == "flow.removalsHeld" && item.GetProperty("subject").GetProperty("id").GetGuid() == flowId)
            .SelectMany(item => item.GetProperty("heldRemovals").EnumerateArray())
            .SelectMany(group => group.GetProperty("events").EnumerateArray())
            .Select(held => held.GetProperty("linkId").GetGuid())];
    }

    public static Task<HttpResponseMessage> SendAsync(Browser browser, Guid flowId, string choice, IEnumerable<Guid> linkIds) =>
        browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/held-removals/{choice}", new { linkIds });

    // The answer for the held removals as the list shows them now.
    public static async Task<HttpStatusCode> AnswerAsync(Browser browser, Guid flowId, string choice)
    {
        using var response = await SendAsync(browser, flowId, choice, await ShownAsync(browser, flowId));
        return response.StatusCode;
    }

    // The reason of a refusal; none for an answer without a body.
    public static async Task<string?> ReasonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (body.Length == 0)
        {
            return null;
        }

        using var problem = JsonDocument.Parse(body);
        return problem.RootElement.TryGetProperty("reason", out var reason) ? reason.GetString() : null;
    }
}
