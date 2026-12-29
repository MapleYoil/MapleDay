using System.Text.Json;
using MapleDay.Core;
using MapleDay.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.Services.Store;

namespace MapleDay;

public sealed partial class MainWindow
{
    private const string GitHubReleasesUrl = "https://github.com/MapleYoil/MapleDay/releases/latest";
    private readonly GitHubDocumentClient _githubDocuments = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private CancellationTokenSource? _updateRequest;
    private bool _updatesInitialized, _updateChecking;
    private bool _updateHistoryDialogOpen;
    private string _localUpdatePreview = "";
    private Version? _availableStoreVersion;
    private TaskbarUpdateBadge? _taskbarUpdateBadge;
    private StoreContext? _storeContext;
    private bool _storeUpdateAvailable;
    private bool IsStoreInstall => WindowsStartup.IsPackaged && Windows.ApplicationModel.Package.Current.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.Store;
    private Version CurrentAppVersion
    {
        get
        {
            if (!WindowsStartup.IsPackaged) return typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            return new(version.Major, version.Minor, version.Build, version.Revision);
        }
    }

    private void InitializeUpdates()
    {
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _taskbarUpdateBadge = new TaskbarUpdateBadge(window);
        AppVersionText.Text = $"현재 버전 {CurrentAppVersion.ToString(4)}";
        if (_settings.MarkInstalledUpdateNoticesRead(CurrentAppVersion))
        {
            try { _settings.Save(); }
            catch (Exception error) when (IsStorageError(error))
            { ShowReminderMessage("업데이트 알림의 읽음 상태를 저장하지 못했어요.", InfoBarSeverity.Warning); }
            RefreshReminderList();
        }
        UpdateNotificationsToggle.IsOn = _settings.UpdateNotifications;
        UpdateNotificationsHint.Text = "스토어에 새 버전이 있으면 앱과 Windows에서 알려줍니다. 설치와 자동 업데이트는 Microsoft Store에서 관리합니다.";
        if (!IsStoreInstall)
        {
            UpdateNotificationsToggle.Visibility = UpdateNotificationsHint.Visibility = CheckUpdateButton.Visibility = Visibility.Collapsed;
            InstallUpdateButton.Content = "GitHub 릴리즈 열기";
            InstallUpdateButton.Visibility = Visibility.Visible;
        }
        UpdateStatusText.Text = IsStoreInstall ? "Microsoft Store에서 업데이트를 관리합니다." : "심각한 버그 수정판은 GitHub 릴리즈에서 받을 수 있습니다.";
        LoadLocalUpdatePreview();
        _updateTimer.Tick += (_, _) => StartAutomaticUpdates();
        Closed += (_, _) => { StopUpdates(); _githubDocuments.Dispose(); _taskbarUpdateBadge?.Dispose(); };
        _updatesInitialized = true;
    }

    private void StartAutomaticUpdates()
    {
        if (!IsStoreInstall || !_settings.UpdateNotifications || _closed || _dataDeleting) return;
        _updateTimer.Start();
        _ = CheckForUpdatesAsync();
    }

    private void StopUpdates()
    {
        _updateTimer.Stop();
        _updateRequest?.Cancel();
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs args)
        => await CheckForUpdatesAsync();

    private void UpdateNotificationsToggle_Toggled(object sender, RoutedEventArgs args)
    {
        if (!_updatesInitialized || _dataDeleting) return;
        var previous = _settings.UpdateNotifications;
        _settings.UpdateNotifications = UpdateNotificationsToggle.IsOn;
        try { _settings.Save(); }
        catch (Exception error) when (IsStorageError(error))
        {
            _settings.UpdateNotifications = previous;
            _updatesInitialized = false;
            UpdateNotificationsToggle.IsOn = previous;
            _updatesInitialized = true;
            ShowReminderMessage("앱 업데이트 알림 설정을 저장하지 못했어요.", InfoBarSeverity.Warning);
            return;
        }
        NotifyPreparedUpdate();
        RefreshUpdateBadge();
        if (_settings.UpdateNotifications) StartAutomaticUpdates();
        else StopUpdates();
    }

    private void RefreshUpdateBadge()
    {
        var unread = _settings.ReminderNotices.Any(notice => !notice.Read && notice.AnnouncementTitle == "앱 업데이트");
        var visible = _storeUpdateAvailable && unread && _settings.UpdateNotifications
            && _settings.RemindersEnabled
            && !_closed && !_dataDeleting;
        SettingsUpdateBadge.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(SettingsNavigationItem, visible ? "설정, 새 버전이 있습니다. 업데이트를 확인할 수 있습니다." : "설정");
        ToolTipService.SetToolTip(SettingsNavigationItem, visible ? "① 새 버전 있음 · 설정에서 업데이트" : "설정");
        _tray?.SetUpdateAvailable(visible);
        _taskbarUpdateBadge?.SetVisible(visible);
    }

    private void MarkUpdateNoticesRead(bool clearUnavailableStoreVersion = false)
    {
        if (_closed || _dataDeleting) return;
        var changed = _settings.MarkUpdateNoticesRead();
        if (clearUnavailableStoreVersion && !string.IsNullOrEmpty(_settings.NotifiedUpdateVersion))
        {
            _settings.NotifiedUpdateVersion = "";
            changed = true;
        }
        if (changed)
        {
            try { _settings.Save(); }
            catch (Exception error) when (IsStorageError(error))
            { ShowReminderMessage("업데이트 알림의 읽음 상태를 저장하지 못했어요.", InfoBarSeverity.Warning); }
            RefreshReminderList();
        }
        RefreshUpdateBadge();
    }

    private async Task<bool> CheckStoreUpdateAsync(CancellationToken token)
    {
        if (_storeContext is null)
        {
            _storeContext = StoreContext.GetDefault();
            WinRT.Interop.InitializeWithWindow.Initialize(_storeContext, WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
        var currentPackage = Windows.ApplicationModel.Package.Current.Id.Name;
        var updates = await _storeContext.GetAppAndOptionalStorePackageUpdatesAsync();
        token.ThrowIfCancellationRequested();
        var update = updates.FirstOrDefault(item => string.Equals(item.Package.Id.Name, currentPackage, StringComparison.OrdinalIgnoreCase));
        if (update is null) return false;
        var version = update.Package.Id.Version;
        var candidate = new Version(version.Major, version.Minor, version.Build, version.Revision);
        if (candidate > CurrentAppVersion) _availableStoreVersion = candidate;
        return true;
    }

    private async Task CheckForUpdatesAsync()
    {
        if (!IsStoreInstall || _updateChecking || _closed || _dataDeleting) return;
        _updateChecking = true;
        using var request = new CancellationTokenSource();
        _updateRequest = request;
        CheckUpdateButton.IsEnabled = InstallUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "Microsoft Store에서 새 버전 확인 중…";
        try
        {
            _availableStoreVersion = null;
            _storeUpdateAvailable = await CheckStoreUpdateAsync(request.Token);
            if (_closed || _dataDeleting) return;
            InstallUpdateButton.Visibility = _storeUpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
            UpdateDetailsExpander.Visibility = Visibility.Collapsed;
            if (!_storeUpdateAvailable)
            {
                MarkUpdateNoticesRead(clearUnavailableStoreVersion: true);
                UpdateStatusText.Text = "Microsoft Store에서 최신 버전을 사용 중입니다.";
                ShowLocalUpdatePreview();
                return;
            }

            UpdateStatusText.Text = "Microsoft Store에 설치 가능한 새 버전이 있어요.";
            NotifyPreparedUpdate();
            RefreshUpdateBadge();
            try
            {
                var json = await _githubDocuments.UpdateHistoryAsync(allowCachedFallback: true, request.Token);
                if (_closed || _dataDeleting || request.IsCancellationRequested) return;
                var history = UpdateHistoryCatalog.Parse(json);
                var pending = UpdateHistoryCatalog.Between(history, CurrentAppVersion, _availableStoreVersion ?? history[0].Version);
                if (pending.Count > 0)
                    ShowUpdateDetails(pending[0].Version, UpdateHistoryCatalog.ToMarkdown(pending), pending);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException
                or KeyNotFoundException or FormatException or OperationCanceledException) { }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!_closed && !_dataDeleting) UpdateStatusText.Text = "업데이트 확인을 중단했습니다.";
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or OperationCanceledException)
        {
            if (!_closed && !_dataDeleting) UpdateStatusText.Text = "업데이트를 확인하지 못했어요. Microsoft Store에서 확인해주세요.";
        }
        finally
        {
            _updateRequest = null;
            _updateChecking = false;
            CheckUpdateButton.IsEnabled = InstallUpdateButton.IsEnabled = true;
        }
    }

    private void LoadLocalUpdatePreview()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "release-notes-preview.txt");
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 64 * 1024) return;
            _localUpdatePreview = AppUpdatePolicy.NormalizeReleaseNotes(File.ReadAllText(file));
            ShowLocalUpdatePreview();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _localUpdatePreview = "";
        }
    }

    private void ShowLocalUpdatePreview()
    {
        if (string.IsNullOrWhiteSpace(_localUpdatePreview)) return;
        ShowUpdateDetails(null, _localUpdatePreview, preview: true);
    }

    private void ShowUpdateDetails(Version? version, string notes, IReadOnlyList<UpdateHistoryEntry>? history = null, bool preview = false)
    {
        var oldest = history?.LastOrDefault()?.Version;
        UpdateDetailsExpander.Header = preview ? "다음 업데이트 내용 미리보기"
            : history is { Count: > 1 } ? $"{oldest?.ToString(4)} ~ {version?.ToString(4)} 업데이트 내용"
            : $"{version?.ToString(4)} 업데이트 내용";
        UpdateDetailsHint.Text = preview ? "검토용 빌드에만 표시되는 초안입니다. 아직 사용자에게 배포되지 않았습니다." : "설치하기 전에 변경사항을 확인하세요.";
        UpdateDetailsHint.Visibility = Visibility.Visible;
        MarkdownText.Set(UpdateDetailsText, string.IsNullOrWhiteSpace(notes)
            ? "이번 버전의 상세 변경사항이 등록되지 않았습니다."
            : notes);
        UpdateDetailsExpander.Visibility = Visibility.Visible;
        UpdateDetailsExpander.IsExpanded = true;
    }

    private async void AllUpdateHistoryButton_Click(object sender, RoutedEventArgs args)
    {
        if (_updateHistoryDialogOpen || _closed || _dataDeleting) return;
        _updateHistoryDialogOpen = true;
        var source = sender as Button;
        if (source is not null) source.IsEnabled = false;
        try
        {
            var history = UpdateHistoryCatalog.Parse(await _githubDocuments.UpdateHistoryAsync(allowCachedFallback: true, _supportLifetime.Token));
            var page = 0;
            var entries = new StackPanel { Spacing = 0 };
            var previous = new Button { Content = "이전", MinWidth = 84 };
            var next = new Button { Content = "다음", MinWidth = 84 };
            var pageText = new TextBlock { MinWidth = 80, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var pager = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
            AutomationProperties.SetName(previous, "이전 업데이트 내역 페이지");
            AutomationProperties.SetName(next, "다음 업데이트 내역 페이지");
            pager.Children.Add(previous); pager.Children.Add(pageText); pager.Children.Add(next);

            void RenderPage()
            {
                entries.Children.Clear();
                foreach (var entry in UpdateHistoryCatalog.Page(history, page))
                {
                    var item = new StackPanel { Spacing = 8, Padding = new Thickness(0, 16, 0, 16) };
                    item.Children.Add(new TextBlock
                    {
                        Text = $"{entry.Version.ToString(4)} - {entry.Date:yyyy.MM.dd}",
                        FontSize = 16,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    });
                    item.Children.Add(MarkdownText.Create(entry.Notes));
                    entries.Children.Add(new Border
                    {
                        BorderBrush = AppTheme.Brush("LineBrush"),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        Child = item
                    });
                }
                previous.IsEnabled = page > 0;
                var pages = UpdateHistoryCatalog.PageCount(history);
                next.IsEnabled = page + 1 < pages;
                pageText.Text = $"{page + 1} / {pages}";
                AutomationProperties.SetName(pageText, $"{pages}페이지 중 {page + 1}페이지");
            }

            previous.Click += (_, _) => { if (page > 0) { page--; RenderPage(); } };
            next.Click += (_, _) => { if (page + 1 < UpdateHistoryCatalog.PageCount(history)) { page++; RenderPage(); } };
            RenderPage();
            var content = new Grid { Width = Math.Max(320, Math.Min(680, Root.ActualWidth - 96)) };
            content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var scroller = new ScrollViewer
            {
                MaxHeight = Math.Max(320, Math.Min(600, Root.ActualHeight - 220)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = entries
            };
            Grid.SetRow(scroller, 0); Grid.SetRow(pager, 1);
            content.Children.Add(scroller); content.Children.Add(pager);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = "모든 업데이트 내역",
                Content = content,
                CloseButtonText = "닫기"
            };
            await dialog.ShowAsync();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            if (!_closed && !_dataDeleting)
                await new ContentDialog
                {
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = "업데이트 내역을 불러오지 못했어요",
                    Content = "GitHub 연결을 확인한 뒤 다시 시도해주세요.", CloseButtonText = "닫기"
                }.ShowAsync();
        }
        finally { if (source is not null) source.IsEnabled = true; _updateHistoryDialogOpen = false; }
    }

    private void NotifyPreparedUpdate()
    {
        if (!_storeUpdateAvailable || !_settings.UpdateNotifications || !_settings.RemindersEnabled
            || _closed || _dataDeleting) return;
        var version = _availableStoreVersion?.ToString(4) ?? "store";
        if (_settings.NotifiedUpdateVersion == version) return;
        var previous = _settings.NotifiedUpdateVersion;
        _settings.NotifiedUpdateVersion = version;
        if (!AddAnnouncementNotice("앱 업데이트", "Microsoft Store에 설치 가능한 새 버전이 있어요.", "mapleday:update",
            version: _availableStoreVersion?.ToString(4)))
            _settings.NotifiedUpdateVersion = previous;
    }

    private async void InstallUpdateButton_Click(object sender, RoutedEventArgs args)
    {
        if (_closed || _dataDeleting) return;
        try
        {
            var uri = IsStoreInstall ? "ms-windows-store://downloadsandupdates" : GitHubReleasesUrl;
            if (await Launcher.LaunchUriAsync(new Uri(uri))) return;
            if (IsStoreInstall && await Launcher.LaunchUriAsync(new Uri("https://apps.microsoft.com/detail/9N133XQDNS1F?hl=ko-KR&gl=KR"))) return;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        UpdateStatusText.Text = IsStoreInstall ? "Microsoft Store를 열지 못했어요." : "GitHub 릴리즈를 열지 못했어요.";
    }
}
