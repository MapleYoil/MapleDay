using MapleDay.Services;
using Microsoft.UI.Xaml;

namespace MapleDay;

public sealed partial class MainWindow
{
    private readonly TelemetryClient _telemetry = new();
    private readonly DispatcherTimer _telemetryTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly CancellationTokenSource _telemetryLifetime = new();
    private bool _telemetryBusy, _telemetryInitialized, _telemetryPending;
    private CancellationTokenSource? _telemetryRequest;
    private void InitializeTelemetry()
    {
        ErrorReportingToggle.IsOn = _settings.AutomaticErrorReports;
        App.Diagnostics.SetEnabled(_settings.AutomaticErrorReports);
        _telemetryTimer.Tick += async (_, _) => await SendTelemetryAsync();
        Closed += (_, _) => StopTelemetry();
        _telemetryInitialized = true;
    }
    private void StartTelemetry() { _telemetryTimer.Start(); _ = SendTelemetryAsync(); }
    private void StopTelemetry()
    {
        _telemetryTimer.Stop(); _telemetryLifetime.Cancel();
        _telemetryRequest?.Cancel();
        App.Diagnostics.Suspend();
    }
    private void ReportDiagnostic(Exception error, string category)
    {
        if (!_closed && !_dataDeleting && _settings.AutomaticErrorReports)
            App.Diagnostics.Capture(error, category, CurrentAppVersion);
    }
    private async Task SendTelemetryAsync()
    {
        if (_closed || _dataDeleting || !_settings.AutomaticErrorReports) return;
        if (_telemetryBusy) { _telemetryPending = true; return; }
        _telemetryPending = false;
        _telemetryBusy = true;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_telemetryLifetime.Token);
        _telemetryRequest = request;
        try
        {
            await _telemetry.SendAsync(App.Diagnostics, request.Token);
        }
        catch (Exception) { /* Retry offline failures without interrupting the app or reporting themselves. */ }
        finally
        {
            _telemetryRequest = null; _telemetryBusy = false;
            if (_telemetryPending && !_closed && !_dataDeleting && !_telemetryLifetime.IsCancellationRequested) _ = SendTelemetryAsync();
        }
    }
    private void TelemetryToggle_Toggled(object sender, RoutedEventArgs args)
    {
        if (!_telemetryInitialized || _closed || _dataDeleting) return;
        var previous = _settings.AutomaticErrorReports;
        _settings.AutomaticErrorReports = ErrorReportingToggle.IsOn;
        try { _settings.Save(); }
        catch (Exception error) when (IsStorageError(error))
        {
            _settings.AutomaticErrorReports = previous;
            _telemetryInitialized = false;
            ErrorReportingToggle.IsOn = previous;
            _telemetryInitialized = true;
            ErrorReportingStatus.Text = "설정을 저장하지 못했어요. 저장 공간을 확인해주세요.";
            return;
        }
        App.Diagnostics.SetEnabled(_settings.AutomaticErrorReports);
        _telemetryRequest?.Cancel();
        ErrorReportingStatus.Text = "";
        _ = SendTelemetryAsync();
    }
}
