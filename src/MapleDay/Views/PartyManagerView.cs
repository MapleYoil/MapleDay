using MapleDay.Core;
using MapleDay.Models;
using MapleDay.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MapleDay.Views;

public sealed class PartyManagerView : UserControl
{
    private sealed record PartyBossRow(PartyBoss Boss, string Label);
    private sealed record BossDifficultyRow(string Value, string Label);
    private readonly StackPanel _root = new() { Spacing = 16, Padding = new Thickness(24), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListView _list = new() { DisplayMemberPath = "Name", MaxHeight = 220 };
    private readonly ListView _bosses = new() { DisplayMemberPath = "Label", MaxHeight = 220 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sharedLootHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListView _sharedLoot = new() { MaxHeight = 260, Visibility = Visibility.Collapsed };
    private readonly PartySettlementView _settlement = new();
    private AppSettings? _settings;
    private SchedulerCharacter[] _characters = [];
    private bool _dialog;
    public event EventHandler? Changed;
    public PartyManagerView()
    {
        Content = new ScrollViewer { Content = _root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _root.Children.Add(new TextBlock { Text = "파티", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _root.Children.Add(new TextBlock { Text = "구성원과 보스를 저장하고 캘린더·물욕템 정산에서 불러오세요.", TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (label, handler) in new (string, RoutedEventHandler)[] { ("파티 추가", async (_, _) => await EditPartyAsync(null)),
            ("파티 수정", async (_, _) => { if (_list.SelectedItem is PartyPreset party) await EditPartyAsync(party); }), ("파티 삭제", async (_, _) => await DeleteAsync()) })
        { var button = new Button { Content = label }; button.Click += handler; actions.Children.Add(button); }
        var bossActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (label, handler) in new (string, RoutedEventHandler)[] { ("보스 추가", async (_, _) => await EditBossAsync(null)),
            ("보스 수정", async (_, _) => { if (_bosses.SelectedItem is PartyBossRow row) await EditBossAsync(row.Boss); else _status.Text = "수정할 보스를 선택해주세요."; }),
            ("보스 삭제", async (_, _) => await DeleteBossAsync()) })
        { var button = new Button { Content = label }; button.Click += handler; bossActions.Children.Add(button); }
        _root.Children.Add(actions); _root.Children.Add(_list); _root.Children.Add(_summary);
        _root.Children.Add(new TextBlock { Text = "등록한 보스", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _root.Children.Add(bossActions); _root.Children.Add(_bosses); _root.Children.Add(_status);
        _root.Children.Add(new TextBlock { Text = "이전에 공유한 물욕템", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _root.Children.Add(_sharedLootHint); _root.Children.Add(_sharedLoot);
        _root.Children.Add(new TextBlock { Text = "파티 분배금 계산", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _root.Children.Add(new TextBlock { Text = "판매 수수료와 전달 수수료를 반영한 예상 정산입니다. 저장은 처치 기록의 물욕템 정산에서 진행합니다.", TextWrapping = TextWrapping.Wrap });
        _root.Children.Add(_settlement);
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is not PartyPreset party) return;
            RefreshSelection(party);
            _settlement.Apply(party);
        };
    }
    private void RefreshSelection(PartyPreset party)
    {
        _summary.Text = string.Join(" · ", party.Members.Select(member => member.Name));
        var selectedBoss = (_bosses.SelectedItem as PartyBossRow)?.Boss;
        var rows = party.Bosses.Select(boss => new PartyBossRow(boss,
            BossLootCatalog.DifficultyLabel(boss.Difficulty) + " " + boss.Name + $" · {boss.Members.Length}인")).ToArray();
        _bosses.ItemsSource = rows;
        _bosses.SelectedItem = rows.FirstOrDefault(row => row.Boss.Name == selectedBoss?.Name && row.Boss.Difficulty == selectedBoss?.Difficulty) ?? rows.FirstOrDefault();
        var loot = _settings?.BossLootRecords.Where(record => record.SharedPartyId == party.Id).OrderByDescending(record => record.Date).ThenBy(record => record.ItemName).ToArray() ?? [];
        _sharedLoot.ItemsSource = loot.Select(record => $"{record.Date:yy.MM.dd} · {BossLootCatalog.DifficultyLabel(record.Difficulty)} {record.Boss} · {record.ItemName} · 판매 {BossIncome.Money(record.Amount)} · "
            + (record.Settlement?.State == "complete" ? "정산 완료" : record.Settlement?.State == "partial" ? "부분 수령" : "미정산")).ToArray();
        _sharedLootHint.Text = loot.Length == 0 ? "이 PC에 저장된 공유 기록이 없습니다." : $"이 PC에 저장된 기록 {loot.Length:N0}건";
        _sharedLoot.Visibility = loot.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    public void SetContext(AppSettings settings, IEnumerable<SchedulerCharacter> characters)
    {
        _settings = settings; _characters = characters.ToArray();
        var selected = (_list.SelectedItem as PartyPreset)?.Id;
        _list.ItemsSource = settings.Parties.Where(PartySettlement.Valid).ToArray();
        _list.SelectedItem = settings.Parties.FirstOrDefault(party => party.Id == selected) ?? settings.Parties.FirstOrDefault();
        if (settings.Parties.Count == 0)
        {
            _summary.Text = "등록한 파티가 없습니다. 파티 없이도 아래에서 분배금을 계산할 수 있습니다.";
            _bosses.ItemsSource = null;
            _sharedLoot.ItemsSource = null;
            _sharedLoot.Visibility = Visibility.Collapsed;
            _sharedLootHint.Text = "";
        }
        else if (_list.SelectedItem is PartyPreset party) RefreshSelection(party);
    }
    private bool Save(List<PartyPreset> parties)
    {
        if (_settings is null) return false;
        var old = _settings.Parties; _settings.Parties = parties;
        try { _settings.Save(); SetContext(_settings, _characters); Changed?.Invoke(this, EventArgs.Empty); _status.Text = "저장했습니다. 기존 일정과 정산은 변경되지 않습니다."; return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { _settings.Parties = old; _status.Text = "파티를 저장하지 못했어요."; return false; }
    }
    private async Task DeleteAsync()
    {
        if (_dialog || _settings is null || _list.SelectedItem is not PartyPreset party) return;
        _dialog = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = RequestedTheme, Title = "파티 삭제", Content = "파티만 삭제합니다. 이미 저장한 일정과 정산은 유지됩니다.", PrimaryButtonText = "삭제", CloseButtonText = "취소" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) Save(_settings.Parties.Where(item => item.Id != party.Id).ToList());
        }
        finally { _dialog = false; }
    }

    private async Task EditBossAsync(PartyBoss? existing)
    {
        if (_dialog || _settings is null || _list.SelectedItem is not PartyPreset party) { _status.Text = "먼저 파티를 만들고 선택해주세요."; return; }
        _dialog = true;
        try
        {
            var choices = BossRecordChoices.Single.ToArray();
            var allBosses = choices.Select(item => item.Name).Distinct(StringComparer.Ordinal).ToArray();
            var search = new TextBox { Header = "보스 검색", PlaceholderText = "보스 이름" };
            var boss = new ComboBox { Header = "보스 (하드 스우 이상 체력 순)", ItemsSource = allBosses, HorizontalAlignment = HorizontalAlignment.Stretch };
            var difficulty = new ComboBox { Header = "난이도", DisplayMemberPath = "Label", HorizontalAlignment = HorizontalAlignment.Stretch };
            void RefreshDifficulties(string? preferred = null)
            {
                preferred ??= (difficulty.SelectedItem as BossDifficultyRow)?.Value;
                var rows = choices.Where(item => item.Name == boss.SelectedItem as string)
                    .Select(item => new BossDifficultyRow(item.Difficulty, BossLootCatalog.DifficultyLabel(item.Difficulty))).ToArray();
                difficulty.ItemsSource = rows;
                difficulty.SelectedItem = rows.FirstOrDefault(item => item.Value == preferred) ?? rows.FirstOrDefault();
            }
            boss.SelectionChanged += (_, _) => RefreshDifficulties();
            boss.SelectedItem = allBosses.FirstOrDefault(item => item == existing?.Name) ?? allBosses.FirstOrDefault();
            RefreshDifficulties(existing?.Difficulty);
            search.TextChanged += (_, _) =>
            {
                var selected = boss.SelectedItem as string;
                var filtered = allBosses.Where(item => item.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
                boss.ItemsSource = filtered; boss.SelectedItem = filtered.FirstOrDefault(item => item == selected) ?? filtered.FirstOrDefault();
            };
            var memberGrid = new Grid { RowSpacing = 8, ColumnSpacing = 12 };
            for (var column = 0; column < 3; column++) memberGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            for (var row = 0; row < Math.Max(1, (party.Members.Length + 2) / 3); row++) memberGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var memberChecks = new List<(PartyMember Member, CheckBox Check)>();
            for (var index = 0; index < party.Members.Length; index++)
            {
                var member = party.Members[index];
                var check = new CheckBox { Content = member.Name, IsChecked = existing?.Members.Contains(member.Id) ?? index < BossParty.Maximum(boss.SelectedItem as string ?? "") };
                Grid.SetRow(check, index / 3); Grid.SetColumn(check, index % 3); memberGrid.Children.Add(check); memberChecks.Add((member, check));
            }
            var limit = new TextBlock { TextWrapping = TextWrapping.Wrap };
            void UpdateLimit()
            {
                if (boss.SelectedItem is not string selected) { limit.Text = "보스를 선택해주세요."; return; }
                var maximum = BossParty.Maximum(selected);
                var checkedMembers = memberChecks.Where(item => item.Check.IsChecked == true).ToArray();
                foreach (var extra in checkedMembers.Skip(maximum)) extra.Check.IsChecked = false;
                limit.Text = $"참여자 선택 · 최대 {maximum}인";
            }
            boss.SelectionChanged += (_, _) => UpdateLimit(); UpdateLimit();
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
            var form = new StackPanel { Spacing = 14 };
            form.Children.Add(new TextBlock { Text = party.Name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            form.Children.Add(new TextBlock { Text = "이 파티가 함께 잡을 보스와 난이도, 참여자만 선택하세요.", TextWrapping = TextWrapping.Wrap });
            var selections = new Grid { ColumnSpacing = 12 };
            selections.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) }); selections.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(difficulty, 1); selections.Children.Add(boss); selections.Children.Add(difficulty);
            form.Children.Add(search); form.Children.Add(selections); form.Children.Add(limit); form.Children.Add(memberGrid); form.Children.Add(error);
            var width = Math.Min(680, Math.Max(420, XamlRoot.Size.Width - 96));
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = RequestedTheme, Title = existing is null ? "보스 추가" : "보스 수정",
                PrimaryButtonText = "저장", CloseButtonText = "취소", Content = form, Width = width, MinWidth = width, MaxWidth = width };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    if (boss.SelectedItem is not string selectedBoss || difficulty.SelectedItem is not BossDifficultyRow selectedDifficulty)
                        throw new ArgumentException("보스와 난이도를 선택해주세요.");
                    var memberIds = memberChecks.Where(item => item.Check.IsChecked == true).Select(item => item.Member.Id).ToArray();
                    if (memberIds.Length == 0 || memberIds.Length > BossParty.Maximum(selectedBoss)) throw new ArgumentException("보스 참여 인원을 확인해주세요.");
                    if (party.Bosses.Any(item => item.Name == selectedBoss && item.Difficulty == selectedDifficulty.Value
                        && (existing is null || item.Name != existing.Name || item.Difficulty != existing.Difficulty)))
                        throw new ArgumentException("이미 등록한 보스와 난이도입니다.");
                    var value = new PartyBoss(selectedBoss, selectedDifficulty.Value, memberIds);
                    var slots = existing is null ? party.Bosses.Append(value).ToArray()
                        : party.Bosses.Select(item => item.Name == existing.Name && item.Difficulty == existing.Difficulty ? value : item).ToArray();
                    var updated = party with { Bosses = slots };
                    if (!PartySettlement.Valid(updated)) throw new ArgumentException("보스·난이도·참여자를 확인해주세요.");
                    if (!Save(_settings.Parties.Select(item => item.Id == party.Id ? updated : item).ToList())) { error.Text = _status.Text; args.Cancel = true; }
                }
                catch (Exception exception) when (exception is ArgumentException or OverflowException) { error.Text = exception.Message; args.Cancel = true; }
            };
            await dialog.ShowAsync();
        }
        finally { _dialog = false; }
    }

    private async Task DeleteBossAsync()
    {
        if (_dialog || _settings is null || _list.SelectedItem is not PartyPreset party || _bosses.SelectedItem is not PartyBossRow selected)
        { _status.Text = "삭제할 보스를 선택해주세요."; return; }
        _dialog = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = RequestedTheme, Title = "보스 삭제",
                Content = $"{BossLootCatalog.DifficultyLabel(selected.Boss.Difficulty)} {selected.Boss.Name}을(를) 이 파티에서 삭제합니다. 기존 일정과 정산은 유지됩니다.",
                PrimaryButtonText = "삭제", CloseButtonText = "취소" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var updated = party with { Bosses = party.Bosses.Where(item => item.Name != selected.Boss.Name || item.Difficulty != selected.Boss.Difficulty).ToArray() };
            Save(_settings.Parties.Select(item => item.Id == party.Id ? updated : item).ToList());
        }
        finally { _dialog = false; }
    }

    private async Task EditPartyAsync(PartyPreset? existing)
    {
        if (_dialog || _settings is null) return; _dialog = true;
        try
        {
            var name = new TextBox { Header = "파티 이름", MaxLength = 80, Text = existing?.Name ?? "" };
            var count = new NumberBox { Header = "구성원 수 (인)", Minimum = 1, Maximum = 6, Value = existing?.Members.Length ?? 2, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            var fields = new StackPanel { Spacing = 10 };
            var editors = new List<(string Id, TextBox Name, ComboBox Character, NumberBox Weight)>();
            var options = new[] { new ScheduleCharacter("", "", "직접 입력 (다른 파티원)") }.Concat(_characters.Select(character => new ScheduleCharacter(character.Ocid, character.Name, character.Name + " · " + character.Character.World))).ToArray();
            var leader = new ComboBox { Header = "파티장", DisplayMemberPath = "Name" };
            void Members()
            {
                var n = double.IsFinite(count.Value) ? (int)count.Value : 0; if (n is < 1 or > 6) return;
                var selectedLeader = (leader.SelectedItem as PartyMember)?.Id ?? existing?.LeaderId;
                var old = editors.ToArray(); editors.Clear(); fields.Children.Clear();
                var header = new Grid { ColumnSpacing = 10 };
                header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new() { Width = new GridLength(1.45, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new() { Width = new GridLength(110) });
                foreach (var (label, column) in new[] { ("이름", 0), ("내 캐릭터 연결", 1), ("분배 비율", 2) })
                {
                    var labelText = new TextBlock { Text = label }; Grid.SetColumn(labelText, column); header.Children.Add(labelText);
                }
                fields.Children.Add(header);
                for (var i = 0; i < n; i++)
                {
                    var stored = existing?.Members.ElementAtOrDefault(i);
                    var id = old.ElementAtOrDefault(i).Id ?? stored?.Id ?? Guid.NewGuid().ToString("N");
                    var text = new TextBox { MaxLength = 50, Text = old.ElementAtOrDefault(i).Name?.Text ?? stored?.Name ?? (i == 0 ? "파티장" : $"파티원 {i}") };
                    var character = new ComboBox { ItemsSource = options, DisplayMemberPath = "Label", HorizontalAlignment = HorizontalAlignment.Stretch };
                    character.SelectedItem = options.FirstOrDefault(option => option.Ocid == ((old.ElementAtOrDefault(i).Character?.SelectedItem as ScheduleCharacter)?.Ocid ?? stored?.Ocid)) ?? options[0];
                    character.SelectionChanged += (_, _) => { if (character.SelectedItem is ScheduleCharacter { Ocid.Length: > 0 } selected) text.Text = selected.Name; };
                    var weight = new NumberBox { Minimum = 0, Maximum = 1000000, Value = old.ElementAtOrDefault(i).Weight?.Value ?? (double)(stored?.Weight ?? 1) };
                    AutomationProperties.SetName(text, $"구성원 {i + 1} 이름"); AutomationProperties.SetName(character, $"구성원 {i + 1} 내 캐릭터 연결"); AutomationProperties.SetName(weight, $"구성원 {i + 1} 분배 비율");
                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(1.45, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(110) });
                    Grid.SetColumn(character, 1); Grid.SetColumn(weight, 2); row.Children.Add(text); row.Children.Add(character); row.Children.Add(weight);
                    editors.Add((id, text, character, weight)); fields.Children.Add(row);
                }
                leader.ItemsSource = editors.Select(editor => new PartyMember(editor.Id, editor.Name.Text)).ToArray();
                leader.SelectedItem = ((PartyMember[])leader.ItemsSource).FirstOrDefault(member => member.Id == selectedLeader) ?? ((PartyMember[])leader.ItemsSource)[0];
            }
            Members(); count.ValueChanged += (_, _) => Members();
            var note = new TextBox { Header = "메모", AcceptsReturn = true, MaxLength = 2000, Text = existing?.Note ?? "" };
            var fee = new ComboBox { Header = "기본 경매장 수수료", ItemsSource = new[] { "0%", "3%", "5%" }, SelectedIndex = existing?.AuctionFee switch { 0 => 0, 5 => 2, _ => 1 } };
            var transfer = new ComboBox { Header = "기본 전달 방식", ItemsSource = new[] { "경매장", "직접 교환 5%", "수수료 없음" }, SelectedIndex = existing?.Transfer switch { "trade" => 1, "none" => 2, _ => 0 } };
            var memberError = new TextBlock { TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(memberError, AutomationLiveSetting.Polite);

            var basics = new Grid { ColumnSpacing = 12 };
            basics.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
            basics.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(count, 1); basics.Children.Add(name); basics.Children.Add(count);
            var memberForm = new StackPanel { Spacing = 14 };
            memberForm.Children.Add(new TextBlock { Text = "파티 정보", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            memberForm.Children.Add(new TextBlock { Text = "파티를 저장한 뒤 메인 화면에서 보스를 하나씩 추가할 수 있습니다. 내 캐릭터는 본인 항목에만 연결하세요.", TextWrapping = TextWrapping.Wrap });
            memberForm.Children.Add(basics); memberForm.Children.Add(fields); memberForm.Children.Add(leader); memberForm.Children.Add(memberError);

            var settlementGrid = new Grid { ColumnSpacing = 12 };
            settlementGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); settlementGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(transfer, 1); settlementGrid.Children.Add(fee); settlementGrid.Children.Add(transfer);
            memberForm.Children.Insert(memberForm.Children.Count - 1, settlementGrid);
            memberForm.Children.Insert(memberForm.Children.Count - 1, note);
            var pageHeight = Math.Max(280, XamlRoot.Size.Height - 230);
            var memberPage = new ScrollViewer { Content = memberForm, MaxHeight = pageHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

            var width = Math.Min(760, Math.Max(420, XamlRoot.Size.Width - 96));
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = RequestedTheme,
                Title = existing is null ? "새 파티" : "파티 수정", PrimaryButtonText = "저장", CloseButtonText = "취소", Content = memberPage,
                Width = width, MinWidth = width, MaxWidth = width };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    var members = editors.Select(editor => new PartyMember(editor.Id, editor.Name.Text.Trim(), (editor.Character.SelectedItem as ScheduleCharacter)?.Ocid ?? "", (decimal)editor.Weight.Value)).ToArray();
                    var leaderId = (leader.SelectedItem as PartyMember)?.Id ?? "";
                    if (name.Text.Trim().Length is 0 or > 80 || !PartySettlement.ValidMembers(members, leaderId))
                        throw new ArgumentException("파티 이름·구성원 이름·분배 비율·파티장을 확인해주세요.");
                    var memberIds = members.Select(member => member.Id).ToHashSet(StringComparer.Ordinal);
                    var preservedBosses = (existing?.Bosses ?? []).Select(slot =>
                    {
                        var selected = slot.Members.Where(memberIds.Contains).Take(BossParty.Maximum(slot.Name)).ToArray();
                        return slot with { Members = selected.Length > 0 ? selected : members.Take(BossParty.Maximum(slot.Name)).Select(member => member.Id).ToArray() };
                    }).ToArray();
                    var party = new PartyPreset(existing?.Id ?? Guid.NewGuid().ToString("N"), name.Text.Trim(), members, leaderId,
                        preservedBosses, fee.SelectedIndex switch { 0 => 0, 2 => 5, _ => 3 }, transfer.SelectedIndex switch { 1 => "trade", 2 => "none", _ => "auction" }, note.Text);
                    if (!PartySettlement.Valid(party)) throw new ArgumentException("이름·비율·보스별 참여자를 확인해주세요. 보스별 최대 인원을 초과할 수 없습니다.");
                    if (!Save(_settings.Parties.Where(item => item.Id != party.Id).Append(party).ToList())) { memberError.Text = _status.Text; args.Cancel = true; }
                }
                catch (Exception ex) when (ex is ArgumentException or OverflowException) { memberError.Text = ex.Message; args.Cancel = true; }
            };
            await dialog.ShowAsync();
        }
        finally { _dialog = false; }
    }
}
