using System.Security.Cryptography;
using System.Text.Json;
using MapleDay.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MapleDay.Views;

public sealed class RecordSyncView : UserControl
{
    private readonly RecordSyncClient _client = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Button _restore = new() { Content = "동기화 전 백업 복원" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private Task? _operation;

    public event EventHandler? Changed;

    public RecordSyncView()
    {
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "기록 백업", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "PC 간 기록 동기화가 종료되었습니다. 이전에 이 PC에 저장한 백업을 복원할 수 있습니다.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(_restore);
        content.Children.Add(_status);
        Content = content;
    }

    public void Initialize(AppSettings settings)
        => _restore.Click += async (_, _) => await (_operation = RestoreAsync(settings));

    private async Task RestoreAsync(AppSettings settings)
    {
        _restore.IsEnabled = false;
        _status.Text = "";
        try
        {
            var backups = _client.Backups();
            if (backups.Length == 0)
            {
                _status.Text = "이 PC에 저장된 동기화 백업이 없어요.";
                return;
            }

            var choice = new ComboBox { ItemsSource = backups, DisplayMemberPath = "Label", SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = "선택한 백업으로 이 PC의 기록을 복원합니다. 현재 기록은 먼저 백업합니다.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(choice);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "동기화 전 기록 복원",
                Content = panel, PrimaryButtonText = "복원", CloseButtonText = "닫기", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _lifetime.IsCancellationRequested) return;
            await _client.RestoreAsync(settings, ((SyncBackup)choice.SelectedItem).Path, _lifetime.Token);
            Changed?.Invoke(this, EventArgs.Empty);
            _status.Text = "백업을 복원했어요.";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or CryptographicException or InvalidOperationException or FormatException
            or System.Runtime.InteropServices.COMException)
        {
            _status.Text = "백업을 복원하지 못했어요.";
        }
        finally { _restore.IsEnabled = !_lifetime.IsCancellationRequested; }
    }

    public async Task StopAsync()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        if (_operation is not null) await _operation;
        _client.Dispose();
    }
}
