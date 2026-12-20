using System.Net;
using System.Net.Http.Json;
using UniversalPOS.Contracts.System;

namespace UniversalPOS.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class HealthTests(ApiFactory factory)
{
    [Fact]
    public async Task Health_is_ok_when_postgres_is_reachable()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync(new Uri("/api/health", UriKind.Relative));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>();
        body.ShouldNotBeNull();
        body.IsHealthy.ShouldBeTrue();
        body.Database.ShouldBe("OK");
    }

    [Fact]
    public async Task Liveness_endpoint_answers()
    {
        using var client = factory.CreateClient();
        (await client.GetAsync(new Uri("/health", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
