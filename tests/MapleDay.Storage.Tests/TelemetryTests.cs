using System.Net;
using System.Text.Json;
using MapleDay.Core;
using MapleDay.Services;

namespace MapleDay.Storage.Tests;

public sealed class TelemetryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mapleday-telemetry-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExistingSettingsKeepErrorReportingPreferenceAndDiscardUsageSettings()
    {
        var defaults = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.True(defaults.AutomaticErrorReports);
        var restored = JsonSerializer.Deserialize<AppSettings>("""{"UsageAnalyticsEnabled":true,"AnonymousUsageAnalytics":false,"AutomaticErrorReports":false}""")!;
        Assert.False(restored.AutomaticErrorReports);
        Assert.DoesNotContain("UsageAnalytics", JsonSerializer.Serialize(restored));
    }

    private sealed class Server : HttpMessageHandler
    {
        public List<(string Path, string Body)> Requests { get; } = [];
        public bool Fail { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-nxopen-api-key"));
            Requests.Add((request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(token)));
            return new(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task LegacyQueueMessageIsNeverSentAndReportIdentifierIsStableOnlyForRetry()
    {
        Directory.CreateDirectory(_root);
        var server = new Server { Fail = true };
        using var http = new HttpClient(server) { BaseAddress = new("https://test/api/mapleday/") };
        using var client = new TelemetryClient(http);
        var queue = new DiagnosticQueue(_root);
        var report = DiagnosticReport.Create(new IOException("user nickname"), "storage", new(1, 0, 35, 0), false);
        var legacyJson = JsonSerializer.Serialize(report).TrimEnd('}') + ""","Message":"nickname and API key","Installation":"old-id"}""";
        await File.WriteAllTextAsync(Path.Combine(_root, report.Id + ".json"), legacyJson);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(queue, default));
        Assert.Single(queue.Pending());
        server.Fail = false;
        await client.SendAsync(queue, default);
        Assert.Equal(server.Requests[0], server.Requests[1]);

        queue.Capture(new IOException("more data"), "storage", new(1, 0, 35, 0));
        await client.SendAsync(queue, default);
        Assert.Empty(queue.Pending());
        Assert.Equal(3, server.Requests.Count);
        Assert.All(server.Requests, request =>
        {
            Assert.EndsWith("/errors", request.Path);
            using var json = JsonDocument.Parse(request.Body);
            Assert.Equal(new[] { "category", "exceptionType", "fatal", "frames", "hresult", "id", "installation", "occurred", "osVersion", "version" },
                json.RootElement.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Matches("^[a-f0-9]{64}$", json.RootElement.GetProperty("installation").GetString()!);
            Assert.DoesNotContain("nickname", request.Body);
            Assert.DoesNotContain("old-id", request.Body);
        });
        using var first = JsonDocument.Parse(server.Requests[0].Body);
        using var next = JsonDocument.Parse(server.Requests[2].Body);
        Assert.NotEqual(first.RootElement.GetProperty("installation").GetString(), next.RootElement.GetProperty("installation").GetString());
    }

    [Fact]
    public async Task NoRequestWithoutPendingReportsOrAfterOptOut()
    {
        var server = new Server();
        using var http = new HttpClient(server) { BaseAddress = new("https://test/api/mapleday/") };
        using var client = new TelemetryClient(http);
        var queue = new DiagnosticQueue(_root);
        await client.SendAsync(queue, default);
        queue.Capture(new IOException(), "storage", new(1, 0, 35, 0));
        Assert.Single(queue.Pending());
        queue.SetEnabled(false);
        await client.SendAsync(queue, default);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void QueueDeduplicatesAndDisableClearsPendingButSuspendKeepsCrashReports()
    {
        var queue=new DiagnosticQueue(Path.Combine(_root,"errors"));
        queue.Capture(new IOException("one"),"storage",new(1,0,35,0));
        queue.Capture(new IOException("two"),"storage",new(1,0,35,0));
        Assert.Single(queue.Pending());queue.Suspend();queue.SetEnabled(true);Assert.Single(queue.Pending());
        queue.SetEnabled(false);Assert.Empty(queue.Pending());queue.Capture(new IOException(),"storage",new(1,0,35,0));Assert.Empty(queue.Pending());
    }
    [Theory]
    [InlineData(false,false,"github")]
    [InlineData(true,false,"msix")]
    [InlineData(true,true,"store")]
    public void DistributionChannelSeparatesStoreFromOtherPackages(bool packaged,bool storeSigned,string expected)
        => Assert.Equal(expected,AppDistribution.Classify(packaged,storeSigned));
    public void Dispose(){if(Directory.Exists(_root))Directory.Delete(_root,true);}
}
