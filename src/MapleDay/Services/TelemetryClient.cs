using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace MapleDay.Services;

public sealed class TelemetryClient : IDisposable
{
    private readonly HttpClient _http;

    public TelemetryClient(HttpClient? http = null)
    {
        _http = http ?? new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = new Uri("https://server.morialuluka.com/api/mapleday/"), Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MapleDay-Diagnostics/1.0");
    }

    public async Task SendAsync(DiagnosticQueue queue, CancellationToken token)
    {
        foreach (var pending in queue.Pending())
        {
            token.ThrowIfCancellationRequested();
            var report = pending.Report;
            // The existing API requires a 64-digit value here. A report-specific value stays
            // stable for retries and cannot link different reports to the same installation.
            var requestKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(report.Id)));
            using var sent = await _http.PostAsJsonAsync("errors", new
            {
                report.Id, Installation = requestKey, report.Category, report.ExceptionType, report.Hresult,
                report.Frames, report.Version, report.OsVersion, report.Fatal, report.Occurred
            }, token);
            // A legacy app might already have sent this report before it upgraded.
            if (sent.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Conflict))
                sent.EnsureSuccessStatusCode();
            queue.Acknowledge(pending.Path);
        }
    }

    public void Dispose() => _http.Dispose();
}
