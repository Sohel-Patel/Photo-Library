using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PhotoLibrary.Server.Tests;

public class ServerStartupTests
{
    [Fact]
    public async Task Server_starts_and_answers_requests()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        // No endpoints exist yet in Phase 0, so any path gives 404.
        // A 404 still proves that the host started and handled the request.
        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
