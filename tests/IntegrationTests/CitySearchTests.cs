using System.Net.Http.Headers;
using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class CitySearchTests : TestBase
{
    [TestMethod]
    public async Task SearchRequiresAuthenticationReturnsSafeNoStorePayloadAndValidatesLimit()
    {
        using var unauthenticatedRequest = JsonRequest("/api/cities/search?q=suzhou");
        var unauthenticated = await Http.SendAsync(unauthenticatedRequest);
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        await LoginAsAdmin();
        using var request = JsonRequest("/api/cities/search?q=Su%20-%20Zhou&limit=20");
        var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
        Assert.IsTrue(response.Headers.CacheControl?.NoCache == true);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var result = document.RootElement.EnumerateArray().First();
        CollectionAssert.AreEquivalent(
            new[] { "code", "name", "province", "label" },
            result.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.AreEqual("320500", result.GetProperty("code").GetString());
        Assert.AreEqual("苏州市 · 江苏省", result.GetProperty("label").GetString());

        using var taipeiRequest = JsonRequest("/api/cities/search?q=taipei");
        using var taipeiResponse = await Http.SendAsync(taipeiRequest);
        taipeiResponse.EnsureSuccessStatusCode();
        using var taipeiDocument = JsonDocument.Parse(await taipeiResponse.Content.ReadAsStringAsync());
        var taipei = taipeiDocument.RootElement.EnumerateArray().First();
        Assert.AreEqual("TW-TPE", taipei.GetProperty("code").GetString());
        Assert.AreEqual("台北市 · 台湾省", taipei.GetProperty("label").GetString());

        using var traditionalRequest = JsonRequest("/api/cities/search?q=%E8%87%BA%E5%8C%97");
        using var traditionalResponse = await Http.SendAsync(traditionalRequest);
        traditionalResponse.EnsureSuccessStatusCode();
        using var traditionalDocument = JsonDocument.Parse(await traditionalResponse.Content.ReadAsStringAsync());
        Assert.AreEqual("TW-TPE", traditionalDocument.RootElement.EnumerateArray().First().GetProperty("code").GetString());

        using var blankRequest = JsonRequest("/api/cities/search?q=");
        var blank = await Http.SendAsync(blankRequest);
        blank.EnsureSuccessStatusCode();
        Assert.AreEqual("[]", await blank.Content.ReadAsStringAsync());

        using var invalidLimitRequest = JsonRequest("/api/cities/search?q=苏州&limit=51");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Http.SendAsync(invalidLimitRequest)).StatusCode);
    }

    private static HttpRequestMessage JsonRequest(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
}
