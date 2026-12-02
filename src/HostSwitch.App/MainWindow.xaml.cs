using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HostSwitch.Core;
using Microsoft.Win32;

namespace HostSwitch.App;

/// <summary>
/// 바꾸면 바로 반영: 켜짐 체크 · 묶음 체크 · 추가 · 고치기 · 지우기 · 순서 바꾸기가 모두 그 자리에서 hosts에 쓴다.
/// 실패하면 화면을 마지막으로 성공한 목록으로 되돌리고 까닭을 보여 준다.
/// </summary>
public partial class MainWindow : Window
{
    private readonly HostSwitchService _svc;
    private readonly bool _smoke;
    private List<HostEntry> _entries = [];
    private readonly Dictionary<string, (string Text, string Tip)> _checks = [];
    private bool _busy;
    private bool _blockBroken;
    private Tray? _tray;
    private bool _closeWhenIdle;

    public MainWindow(HostSwitchService svc, bool smoke)
    {
        _svc = svc;
        _smoke = smoke;
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && _tray is not null) Hide(); };
        Closed += (_, _) => _tray?.Dispose();
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Add_Click(this, new RoutedEventArgs())), Key.N, ModifierKeys.Control));
    }

    // ───────────── 시작 ─────────────

    private async Task StartAsync()
    {
        var firstRun = !_svc.ConfigExists;
        try { _entries = _svc.LoadEntries(); }
        catch (ConfigUnreadableException ex)
        {
            // 열 수 없는 것이지 틀린 것이 아니다: 빈 목록으로 시작해 덮어쓰지 않도록 끝낸다.
            ShowError(ex.UserMessage);
            Close();
            return;
        }
        catch (HostSwitchException ex)
        {
            var moved = _svc.ConfigPath + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(_svc.ConfigPath, moved); } catch (Exception) { moved = _svc.ConfigPath; }
            ShowError($"설정 파일을 읽지 못해 빈 목록으로 시작합니다.\n원래 파일은 {moved} 에 그대로 두었습니다.\n\n{ex.UserMessage}");
            _entries = [];
        }

        if (!_smoke)
        {
            _tray = new Tray(ShowFromTray, ToggleGroupFromTray, Close);
        }
        Rebuild();
        var doc = RefreshHostsState();

        if (doc is { State: not BlockState.Broken })
        {
            if (firstRun)
            {
                // 구역 밖 줄은 꺼진 채로, 설정 없이 남은 구역 줄은 지금처럼 켜진 채로.
                var candidates = Conflicts.BlockCandidates(doc).Concat(Conflicts.ImportCandidates(doc)).ToList();
                if (candidates.Count > 0 && !_smoke)
                {
                    var list = string.Join("\n", candidates.Take(10).Select(c => $"  {c.Ip}  {string.Join(" ", c.Names)}{(c.Enabled ? "  (HostSwitch 구역 — 켜진 채로)" : "")}"))
                        + (candidates.Count > 10 ? $"\n  … 외 {candidates.Count - 10}줄" : "");
                    if (Ask($"hosts 파일에 이미 적혀 있는 줄이 {candidates.Count}개 있습니다.\n\n{list}\n\n"
                        + "이 줄들을 앱 목록으로 가져올까요? (구역 밖 줄은 꺼진 채로 들어옵니다)\n\n"
                        + "원래 줄은 지우지 않고 그대로 둡니다. 앱으로 켜고 끄려면 나중에 [도구] → [hosts 열어 보기]에서 "
                        + "원래 줄 앞에 #을 붙여 주세요.") == MessageBoxResult.Yes)
                    {
                        await CommitAsync(HostSwitchJson.Merge(_entries, candidates, enable: null).Merged, "hosts에 있던 줄을 가져왔습니다");
                    }
                }
            }
            else if (NeedsSync(doc) && !_smoke)
            {
                // 설정 파일이 정본이지만, 설정 파일은 관리자 권한 없이도 고칠 수 있는 곳(%APPDATA%)에 있다.
                // 그래서 관리자 권한으로 hosts에 쓰기 전에 무엇이 바뀌는지 보여 주고 묻는다.
                var want = HostsRenderer.Render(_entries);
                var have = doc.BlockLines();
                var addAll = want.Except(have).ToList();
                var dropAll = have.Except(want).ToList();
                static IEnumerable<string> Shown(List<string> l, string mark) =>
                    l.Take(10).Select(x => $"  {mark} {x.Replace('\t', ' ')}").Concat(l.Count > 10 ? [$"  … 외 {l.Count - 10}줄"] : []);
                var diff = (addAll.Count + dropAll.Count == 0 ? "" : $"생길 줄 {addAll.Count}개 · 없어질 줄 {dropAll.Count}개\n")
                    + string.Join("\n", Shown(addAll, "+").Concat(Shown(dropAll, "−")));
                if (Ask("hosts 파일의 HostSwitch 구역이 앱 목록과 다릅니다(구역을 손으로 고쳤거나 빼 둔 경우).\n\n"
                    + (diff.Length > 0 ? diff : "  (줄 순서만 다름)")
                    + "\n\n목록대로 hosts를 맞출까요?\n[아니요]를 누르면 hosts는 그대로 둡니다. 목록에 모르는 줄이 있으면 먼저 지운 뒤 쓰세요 — 목록을 바꾸는 순간 목록 전체가 hosts에 쓰입니다.") == MessageBoxResult.Yes)
                    await CommitAsync(_entries, "hosts 구역을 목록대로 다시 맞췄습니다");
            }
        }

        if (_smoke) await RunSmokeAsync();
    }

    private bool NeedsSync(HostsDocument doc) =>
        doc.State == BlockState.Present ? !_svc.BlockMatches(_entries, doc) : _entries.Any(e => e.Enabled);

    // ───────────── 반영 ─────────────

    /// <summary>목록을 hosts에 쓰고(성공하면 설정 저장) DNS 캐시를 비운다. 실패하면 화면을 되돌린다.</summary>
    private async Task<bool> CommitAsync(List<HostEntry> next, string what)
    {
        if (_busy) return false;
        if (_blockBroken)
        {
            ShowError("hosts 파일 안 HostSwitch 구역이 깨져 있어 쓸 수 없습니다. 위 빨간 안내를 따라 고친 뒤 [다시 읽기]를 누르세요.");
            Rebuild();
            return false;
        }
        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _svc.Apply(next));
            _entries = [.. result.Entries];
            var flush = result.Outcome == WriteOutcome.Written ? await Task.Run(DnsCache.Flush) : null;
            var msg = new StringBuilder($"{DateTime.Now:HH:mm:ss}  {what}. ");
            msg.Append(result.Outcome == WriteOutcome.Written
                ? $"hosts에 반영하고 DNS 캐시를 비웠습니다 — 켜진 줄 {result.LineCount}개."
                : $"hosts는 이미 이 상태입니다 — 켜진 줄 {result.LineCount}개.");
            if (flush is not null) msg.Append($"  ⚠ {flush}");
            foreach (var d in result.Duplicates)
                msg.Append($"\n⚠ '{d.Name}'이(가) 켜진 줄 여러 곳에 있습니다: {string.Join(", ", d.Where)} — 위쪽 줄이 먼저 쓰입니다.");
            SetStatus(msg.ToString());
            _checks.Clear();
            return true;
        }
        catch (Exception ex) when (ex is HostSwitchException or IOException or UnauthorizedAccessException)
        {
            ShowError((ex as HostSwitchException)?.UserMessage ?? "반영하지 못했습니다: " + ex.Message);
            SetStatus($"{DateTime.Now:HH:mm:ss}  반영하지 못했습니다. 목록은 바꾸기 전 그대로입니다.");
            return false;
        }
        finally
        {
            Rebuild();
            RefreshHostsState();
            SetBusy(false);
        }
    }

    private List<HostEntry> CloneEntries() => _entries.Select(e => e.Clone()).ToList();

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Root.IsEnabled = !busy;
        Cursor = busy ? Cursors.Wait : null;
        if (!busy && _closeWhenIdle) Dispatcher.BeginInvoke(Close);
    }

    // ───────────── 화면 ─────────────

    private void Rebuild()
    {
        var selected = (Table.SelectedItem as EntryRow)?.Id;
        var rows = _entries.Select(e =>
            _checks.TryGetValue(e.Id, out var c) ? new EntryRow(e, c.Text, c.Tip) : new EntryRow(e, "", "")).ToList();
        Table.ItemsSource = rows;
        if (selected is not null) Table.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var groups = Groups();
        GroupList.ItemsSource = groups;
        NoGroups.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _tray?.Update(groups);
    }

    private List<GroupRow> Groups() => _entries
        .Where(e => e.Group.Length > 0)
        .GroupBy(e => e.Group)
        .Select(g => new GroupRow(g.Key, g.Count(e => e.Enabled), g.Count()))
        .ToList();

    /// <summary>hosts를 다시 읽어 깨진 구역 · 구역 밖 같은 이름을 알림 띠에 보인다.</summary>
    private HostsDocument? RefreshHostsState()
    {
        HostsDocument doc;
        try { doc = _svc.ReadHosts(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _blockBroken = true;
            ShowBanner($"hosts 파일을 읽지 못했습니다: {ex.Message}", critical: true);
            return null;
        }
        _blockBroken = doc.State == BlockState.Broken;
        if (_blockBroken)
        {
            ShowBanner(new HostsBlockBrokenException(doc.BrokenReason!).UserMessage, critical: true);
            return doc;
        }
        var clashes = Conflicts.OutsideClashes(doc, _entries);
        if (clashes.Count > 0)
        {
            var lines = string.Join("\n", clashes.Take(5).Select(c => $"  {c.LineNumber}번째 줄: {c.Raw}"));
            ShowBanner("hosts 파일의 HostSwitch 구역 밖에도 같은 이름이 있습니다. 앱에서 꺼도 이 줄 때문에 계속 그 IP로 갈 수 있습니다.\n"
                + lines + "\n[도구] → [hosts 열어 보기]에서 이 줄 앞에 #을 붙이고 저장한 뒤 [다시 읽기]를 누르세요.", critical: false);
        }
        else Banner.Visibility = Visibility.Collapsed;
        return doc;
    }

    private void ShowBanner(string text, bool critical)
    {
        BannerText.Text = text;
        Banner.SetResourceReference(Border.BackgroundProperty, critical ? "SystemFillColorCriticalBackgroundBrush" : "SystemFillColorCautionBackgroundBrush");
        Banner.SetResourceReference(Border.BorderBrushProperty, critical ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush");
        Banner.Visibility = Visibility.Visible;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void ShowError(string text)
    {
        if (_smoke) throw new InvalidOperationException("smoke: " + text);
        MessageBox.Show(this, text, "HostSwitch", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private MessageBoxResult Ask(string text, MessageBoxButton buttons = MessageBoxButton.YesNo) =>
        _smoke ? MessageBoxResult.Yes : MessageBox.Show(this, text, "HostSwitch", buttons, MessageBoxImage.Question);

    private EntryRow? Selected => Table.SelectedItem as EntryRow;

    // ───────────── 켜기 · 끄기 ─────────────

    private async void RowToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not EntryRow row) return;
        await ToggleRowAsync(row.Id);
    }

    private async Task ToggleRowAsync(string id)
    {
        var next = CloneEntries();
        var target = next.First(x => x.Id == id);
        target.Enabled = !target.Enabled;
        await CommitAsync(next, $"{string.Join(" ", target.Names)} {(target.Enabled ? "켬" : "끔")}");
    }

    // 트레이 메뉴 클릭은 UI 스레드에서 온다. async void라 예외도 전역 처리로 간다.
    private async void ToggleGroupFromTray(string name) => await ToggleGroupAsync(name);

    private async void Group_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GroupRow g) await ToggleGroupAsync(g.Name);
    }

    /// <summary>묶음이 모두 켜져 있으면 모두 끄고, 아니면 모두 켠다.</summary>
    private async Task ToggleGroupAsync(string name)
    {
        var next = CloneEntries();
        var members = next.Where(x => x.Group == name).ToList();
        if (members.Count == 0) return;
        var turnOn = !members.All(x => x.Enabled);
        members.ForEach(x => x.Enabled = turnOn);
        await CommitAsync(next, $"묶음 '{name}' {(turnOn ? "켬" : "끔")}");
    }

    // ───────────── 추가 · 고치기 · 지우기 · 순서 ─────────────

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return; // Ctrl+N은 창이 잠겨 있어도 들어온다
        var dlg = new EntryDialog(null, Groups().Select(g => g.Name), Selected?.Group) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        var next = CloneEntries();
        next.Add(dlg.Result);
        if (await CommitAsync(next, $"{string.Join(" ", dlg.Result.Names)} 추가"))
            Table.SelectedItem = (Table.ItemsSource as List<EntryRow>)?.LastOrDefault();
    }

    private async void Edit_Click(object sender, RoutedEventArgs e) => await EditSelectedAsync();

    private async void Table_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 켜짐 체크를 빠르게 두 번 누른 것은 고치기가 아니다
        if (e.OriginalSource is DependencyObject d && FindParent<CheckBox>(d) is not null) return;
        await EditSelectedAsync();
    }

    private async Task EditSelectedAsync()
    {
        if (Selected is not { } row) { SetStatus("고칠 줄을 먼저 고르세요."); return; }
        var dlg = new EntryDialog(row.Entry, Groups().Select(g => g.Name), null) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        var next = CloneEntries();
        next[next.FindIndex(x => x.Id == row.Id)] = dlg.Result;
        await CommitAsync(next, $"{string.Join(" ", dlg.Result.Names)} 고침");
    }

    private async void Delete_Click(object sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    private async Task DeleteSelectedAsync()
    {
        if (Selected is not { } row) { SetStatus("지울 줄을 먼저 고르세요."); return; }
        if (Ask($"이 줄을 지울까요?\n\n{row.Ip}  {row.NamesText}") != MessageBoxResult.Yes) return;
        var next = CloneEntries();
        next.RemoveAll(x => x.Id == row.Id);
        await CommitAsync(next, $"{row.NamesText} 지움");
    }

    private async void Up_Click(object sender, RoutedEventArgs e) => await MoveAsync(-1);
    private async void Down_Click(object sender, RoutedEventArgs e) => await MoveAsync(+1);

    private async Task MoveAsync(int delta)
    {
        if (Selected is not { } row) { SetStatus("옮길 줄을 먼저 고르세요."); return; }
        var next = CloneEntries();
        var i = next.FindIndex(x => x.Id == row.Id);
        var j = i + delta;
        if (j < 0 || j >= next.Count) return;
        (next[i], next[j]) = (next[j], next[i]);
        await CommitAsync(next, "순서 바꿈");
    }

    private async void Table_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete: e.Handled = true; await DeleteSelectedAsync(); break;
            case Key.Enter: e.Handled = true; await EditSelectedAsync(); break;
            case Key.Space when Selected is { } row: e.Handled = true; await ToggleRowAsync(row.Id); break;
        }
    }

    // ───────────── 이름 확인 ─────────────

    private async void Check_Click(object sender, RoutedEventArgs e) => await CheckNamesAsync();

    private async Task CheckNamesAsync()
    {
        if (_entries.Count == 0) { SetStatus("확인할 줄이 없습니다."); return; }
        SetBusy(true);
        try
        {
            SetStatus("이름을 풀어 보는 중…");
            var names = _entries.SelectMany(x => x.Names).Distinct().ToList();
            var results = (await Task.WhenAll(names.Select(n => NameCheck.ResolveAsync(n))))
                .ToDictionary(r => r.Name);
            _checks.Clear();
            int ok = 0, bad = 0;
            foreach (var entry in _entries)
            {
                var parts = entry.Names.Select(n => results[n]).ToList();
                var tip = string.Join("\n", parts.Select(Describe));
                string text;
                if (entry.Enabled)
                {
                    var wrong = parts.Where(r => !r.Matches(entry.Ip)).ToList();
                    if (wrong.Count == 0) { text = "✓ 이 IP로 갑니다"; ok++; }
                    else { text = "✗ " + string.Join(", ", wrong.Select(Describe)); bad++; }
                }
                else text = "꺼짐 · " + string.Join(", ", parts.Select(Describe));
                _checks[entry.Id] = (text, tip);
            }
            Rebuild();
            SetStatus($"{DateTime.Now:HH:mm:ss}  이름 확인 — 켜진 줄 중 맞음 {ok} · 다름 {bad}. "
                + (bad > 0 ? "다르면 [다시 읽기]의 알림을 보거나, 구역 밖 같은 이름 · 백신 차단을 확인하세요. " : "")
                + "브라우저는 따로 DNS를 기억해 1분쯤 늦게 바뀔 수 있습니다(창을 모두 닫았다 열면 바로 바뀜).");
        }
        finally { SetBusy(false); }

        static string Describe(NameResult r) =>
            r.Error is not null ? $"{r.Name} → ({r.Error})" : $"{r.Name} → {string.Join(", ", r.Addresses)}";
    }

    // ───────────── 가져오기 · 내보내기 ─────────────

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "HostSwitch 목록 (*.json)|*.json|모든 파일 (*.*)|*.*", Title = "가져올 목록 파일" };
        if (dlg.ShowDialog(this) != true) return;
        List<HostEntry> incoming;
        try { incoming = HostSwitchJson.Parse(await File.ReadAllTextAsync(dlg.FileName), Path.GetFileName(dlg.FileName)); }
        catch (HostSwitchException ex) { ShowError(ex.UserMessage); return; }
        catch (IOException ex) { ShowError("파일을 읽지 못했습니다: " + ex.Message); return; }
        await ImportAsync(incoming, Path.GetFileName(dlg.FileName));
    }

    private async Task ImportAsync(List<HostEntry> incoming, string from)
    {
        if (incoming.Count == 0) { ShowError($"{from}: 항목이 하나도 없습니다."); return; }
        var groups = incoming.Select(x => x.Group.Length > 0 ? x.Group : "(묶음 없음)").Distinct();
        var answer = Ask($"{from}에 {incoming.Count}줄이 있습니다 (묶음: {string.Join(", ", groups)}).\n\n"
            + "[예] 가져와서 바로 켜기\n[아니요] 꺼진 채로 가져오기 (나중에 묶음 체크로 켬)\n[취소] 그만두기\n\n"
            + "이미 목록에 똑같은 줄이 있으면 건너뜁니다.", MessageBoxButton.YesNoCancel);
        if (answer == MessageBoxResult.Cancel) return;
        var (merged, added, skipped) = HostSwitchJson.Merge(_entries, incoming, enable: answer == MessageBoxResult.Yes);
        await CommitAsync(merged, $"{from}에서 {added}줄 가져옴{(skipped > 0 ? $"(같은 줄 {skipped}개 건너뜀)" : "")}");
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_entries.Count == 0) { SetStatus("내보낼 줄이 없습니다."); return; }
        var toExport = _entries;
        var name = "hostswitch-목록";
        if (Selected is { Group.Length: > 0 } row)
        {
            var a = Ask($"고른 줄의 묶음 '{row.Group}'만 내보낼까요?\n\n[예] 이 묶음만\n[아니요] 목록 전체", MessageBoxButton.YesNoCancel);
            if (a == MessageBoxResult.Cancel) return;
            if (a == MessageBoxResult.Yes) { toExport = _entries.Where(x => x.Group == row.Group).ToList(); name = row.Group; }
        }
        var dlg = new SaveFileDialog { Filter = "HostSwitch 목록 (*.json)|*.json", FileName = SafeFileName(name) + ".json", Title = "목록 내보내기" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, HostSwitchJson.Serialize(toExport), new UTF8Encoding(false));
            SetStatus($"{DateTime.Now:HH:mm:ss}  {toExport.Count}줄을 {dlg.FileName} 에 저장했습니다. 이 파일을 팀원에게 주고 [가져오기…]로 열게 하세요.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("저장하지 못했습니다: " + ex.Message); }
    }

    private static string SafeFileName(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    // ───────────── 도구 ─────────────

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        var doc = RefreshHostsState();
        if (doc is null || doc.State == BlockState.Broken) return;
        SetStatus($"{DateTime.Now:HH:mm:ss}  hosts를 다시 읽었습니다. "
            + (NeedsSync(doc) ? "hosts 구역이 목록과 다릅니다 — 아무 체크나 바꾸면 목록대로 맞춥니다." : "hosts 구역이 목록과 같습니다."));
    }

    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        ToolsBtn.ContextMenu.PlacementTarget = ToolsBtn;
        ToolsBtn.ContextMenu.IsOpen = true;
    }

    private void OpenHosts_Click(object sender, RoutedEventArgs e) => Launch(Path.Combine(Environment.SystemDirectory, "notepad.exe"), _svc.HostsPath);
    private void OpenBackups_Click(object sender, RoutedEventArgs e) { Directory.CreateDirectory(_svc.BackupDir); Launch(Explorer, _svc.BackupDir); }
    private void OpenData_Click(object sender, RoutedEventArgs e) { Directory.CreateDirectory(_svc.DataDir); Launch(Explorer, _svc.DataDir); }

    // 관리자 권한으로 돌므로 실행 파일은 늘 전체 경로로(현재 폴더 · PATH의 가짜를 피함).
    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private void Launch(string exe, string arg)
    {
        try { Process.Start(new ProcessStartInfo(exe) { ArgumentList = { arg }, UseShellExecute = false }); }
        catch (Exception ex) { ShowError($"{Path.GetFileName(exe)}를 열지 못했습니다: {ex.Message}"); }
    }

    private async void RemoveBlock_Click(object sender, RoutedEventArgs e)
    {
        if (Ask("목록의 모든 줄을 끄고, hosts 파일에서 HostSwitch 구역을 통째로 뺄까요?\n\n"
            + "hosts는 앱을 쓰기 전 모양으로 돌아갑니다. 목록은 꺼진 채로 남아 있어 나중에 다시 켤 수 있습니다.") != MessageBoxResult.Yes) return;
        if (_blockBroken) { ShowError("구역이 깨져 있어 앱이 뺄 수 없습니다. 메모장으로 '# >>> HostSwitch'부터 '# <<< HostSwitch'까지 지워 주세요."); return; }
        SetBusy(true);
        try
        {
            var off = CloneEntries();
            off.ForEach(x => x.Enabled = false);
            var outcome = await Task.Run(() => _svc.RemoveBlock());
            await Task.Run(() => _svc.SaveEntries(off));
            _entries = off;
            if (outcome == WriteOutcome.Written) await Task.Run(DnsCache.Flush);
            SetStatus($"{DateTime.Now:HH:mm:ss}  hosts에서 HostSwitch 구역을 뺐습니다. 모든 줄이 꺼졌습니다.");
        }
        catch (Exception ex) when (ex is HostSwitchException or IOException or UnauthorizedAccessException)
        {
            ShowError(((ex as HostSwitchException)?.UserMessage ?? ex.Message)
                + "\n\n(목록을 저장하지 못했다면, 다음에 켤 때 앱이 hosts 구역을 다시 만들지 묻습니다.)");
        }
        finally { Rebuild(); RefreshHostsState(); SetBusy(false); }
    }

    // ───────────── 트레이 · 창 ─────────────

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_busy)
        {
            // 쓰는 도중(트레이 '끝내기' 포함)에는 닫지 않고, 끝나면 닫는다.
            e.Cancel = true;
            _closeWhenIdle = true;
            SetStatus("hosts에 쓰는 중입니다. 끝나면 닫습니다…");
        }
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var cur = d; cur is not null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            if (cur is T t) return t;
        return null;
    }

    // ───────────── CI 연기 시험 ─────────────

    private async Task RunSmokeAsync()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "sample-11f-meristem.json");
        var incoming = HostSwitchJson.Parse(await File.ReadAllTextAsync(sample), "견본");
        await ImportAsync(incoming, "견본");
        if (!File.ReadAllText(_svc.HostsPath).Contains("10.150.108.31\tms.intobe.kr")) throw new InvalidOperationException("smoke: 가져와 켠 줄이 hosts에 없음");
        await ToggleGroupAsync("11층 meristem");
        if (File.ReadAllText(_svc.HostsPath).Contains("ms.intobe.kr")) throw new InvalidOperationException("smoke: 묶음을 껐는데 hosts에 남음");
        await CheckNamesAsync();
        File.WriteAllText(Path.Combine(_svc.DataDir, "..", "smoke-ok.txt"), StatusText.Text);
        Application.Current.Shutdown(0);
    }
}

internal sealed class RelayCommand(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
