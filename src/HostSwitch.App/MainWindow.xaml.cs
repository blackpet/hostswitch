using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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
    private readonly string? _smokeDir;
    private bool _smoke => _smokeDir is not null;
    private List<HostEntry> _entries = [];
    private IReadOnlyList<HostLine> _originals = [];
    private readonly Dictionary<string, (string Text, string Tip, CheckKind Kind)> _checks = [];
    private readonly Dictionary<string, GroupInfo> _groupInfos = [];
    private readonly GroupInfo _originalGroup = new("", isOriginal: true);
    private List<RowVm> _rows = [];
    private ScrollViewer? _sv;
    private DateTime? _lastApplied;
    private bool _busy;
    private bool _blockBroken;
    private Tray? _tray;
    private bool _closeWhenIdle;

    public MainWindow(HostSwitchService svc, string? smokeDir)
    {
        _svc = svc;
        _smokeDir = smokeDir;
        InitializeComponent();
        Table.Loaded += (_, _) =>
        {
            _sv = FindChild<ScrollViewer>(Table);
            Table.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => UpdateSticky()));
            UpdateSticky();
        };
        Table.SizeChanged += (_, _) => UpdateSticky();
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
        var doc = RefreshHostsState();
        Rebuild();

        if (doc is { State: not BlockState.Broken })
        {
            if (firstRun)
            {
                // 구역 밖 원래 줄은 목록 아래 '원래 줄'로 보여 주기만 한다.
                // 설정 파일 없이 HostSwitch 구역만 남아 있으면(설정을 지웠거나 다른 계정) 그 줄을 켜진 채로 되살릴지 묻는다.
                var candidates = Conflicts.BlockCandidates(doc);
                if (candidates.Count > 0 && !_smoke)
                {
                    var list = string.Join("\n", candidates.Take(10).Select(c => $"  {c.Ip}  {string.Join(" ", c.Names)}"))
                        + (candidates.Count > 10 ? $"\n  … 외 {candidates.Count - 10}줄" : "");
                    if (Ask($"hosts 파일의 HostSwitch 구역에 줄이 {candidates.Count}개 남아 있는데 앱 목록(설정 파일)은 비어 있습니다.\n\n{list}\n\n"
                        + "이 줄들을 켜진 채로 목록에 되살릴까요?\n[아니요]를 누르면 다음에 목록을 바꿀 때 이 줄들은 hosts에서 빠집니다.") == MessageBoxResult.Yes)
                    {
                        await CommitAsync(HostSwitchJson.Merge(_entries, candidates, enable: null).Merged, "HostSwitch 구역에 남은 줄을 되살렸습니다");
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
            _lastApplied = DateTime.Now;
            var flush = result.Outcome == WriteOutcome.Written ? await Task.Run(DnsCache.Flush) : null;
            var msg = new StringBuilder($"{DateTime.Now:HH:mm:ss}  {what}. ");
            msg.Append(result.Outcome == WriteOutcome.Written
                ? $"hosts에 반영하고 DNS 캐시를 비웠습니다 — 켜진 줄 {result.LineCount}개."
                : $"hosts는 이미 이 상태입니다 — 켜진 줄 {result.LineCount}개.");
            if (flush is not null) msg.Append($"  ⚠ {flush}");
            foreach (var d in result.Duplicates)
                msg.Append($"\n⚠ '{d.Name}'이(가) 켜진 줄 여러 곳에 있습니다: {string.Join(", ", d.Where)} — 위쪽 줄이 먼저 쓰입니다.");
            SetStatus(msg.ToString(), warn: flush is not null || result.Duplicates.Count > 0);
            _checks.Clear();
            return true;
        }
        catch (Exception ex) when (ex is HostSwitchException or IOException or UnauthorizedAccessException)
        {
            ShowError((ex as HostSwitchException)?.UserMessage ?? "반영하지 못했습니다: " + ex.Message);
            SetStatus($"{DateTime.Now:HH:mm:ss}  반영하지 못했습니다. 목록은 바꾸기 전 그대로입니다.", warn: true);
            return false;
        }
        finally
        {
            RefreshHostsState();
            Rebuild();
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

    private GroupInfo GroupFor(string name)
    {
        if (!_groupInfos.TryGetValue(name, out var g)) _groupInfos[name] = g = new GroupInfo(name, isOriginal: false);
        return g;
    }

    /// <summary>목록(앱 항목은 묶음별, 맨 끝에 hosts 원래 줄)을 다시 그린다. 모양이 같으면 있던 칸을 고쳐 쓴다.</summary>
    private void Rebuild()
    {
        var order = _entries.Select(e => e.Group).Distinct().ToList();
        var rows = new List<RowVm>();
        foreach (var name in order)
        {
            var g = GroupFor(name);
            var members = _entries.Where(e => e.Group == name).ToList();
            g.Update(members.Count(e => e.Enabled), members.Count);
            rows.AddRange(members.Select(e => RowVm.ForEntry(e, g)));
        }
        _originalGroup.Update(_originals.Count, _originals.Count);
        rows.AddRange(_originals.Select(l => RowVm.ForLine(l, _originalGroup)));
        foreach (var r in rows)
            if (_checks.TryGetValue(r.Key, out var c)) r.SetCheck(c.Text, c.Tip, c.Kind);

        var sameShape = rows.Count == _rows.Count && rows.Zip(_rows).All(p => p.First.Key == p.Second.Key && p.First.Group == p.Second.Group);
        if (sameShape)
        {
            for (var i = 0; i < rows.Count; i++) _rows[i].UpdateFrom(rows[i]);
        }
        else
        {
            var selected = (Table.SelectedItem as RowVm)?.Key;
            var offset = _sv?.VerticalOffset ?? 0;
            _rows = rows;
            var view = new ListCollectionView(_rows);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RowVm.Group)));
            Table.ItemsSource = view;
            if (selected is not null) Table.SelectedItem = _rows.FirstOrDefault(r => r.Key == selected);
            Dispatcher.BeginInvoke(() => { _sv?.ScrollToVerticalOffset(offset); UpdateSticky(); }, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        EmptyState.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var on = _entries.Count(e => e.Enabled);
        var groups = order.Count(n => n.Length > 0);
        SummaryText.Text = $"켜진 줄 {on}개 · 전체 {_entries.Count}개 · 묶음 {groups}개"
            + (_originals.Count > 0 ? $" · hosts 원래 줄 {_originals.Count}개" : "")
            + (_lastApplied is { } t ? $" · 마지막 반영 {t:HH:mm:ss}" : "");
        _tray?.Update(Groups());
        UpdateCommands();
    }

    private List<GroupRow> Groups() => _entries
        .GroupBy(e => e.Group)
        .Select(g => new GroupRow(g.Key, g.Count(e => e.Enabled), g.Count()))
        .ToList();

    private void UpdateCommands()
    {
        var row = Selected;
        var app = row?.IsApp == true;
        EditBtn.IsEnabled = DeleteBtn.IsEnabled = app;
        UpBtn.IsEnabled = app && Neighbor(row!.Entry!, -1) >= 0;
        DownBtn.IsEnabled = app && Neighbor(row!.Entry!, +1) >= 0;
    }

    /// <summary>같은 묶음 안에서 위(-1) · 아래(+1) 이웃의 _entries 위치. 없으면 -1.</summary>
    private int Neighbor(HostEntry e, int delta)
    {
        var i = _entries.FindIndex(x => x.Id == e.Id);
        for (var j = i + delta; j >= 0 && j < _entries.Count; j += delta)
            if (_entries[j].Group == e.Group) return j;
        return -1;
    }

    private void Table_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCommands();

    /// <summary>위로 밀려 올라간 묶음의 머리를 목록 위에 붙여 둔다. 다음 묶음 머리가 다가오면 밀어 올린다.</summary>
    private void UpdateSticky()
    {
        if (_sv is null || Table.ItemsSource is not ICollectionView { Groups: { } groups })
        {
            Sticky.Visibility = Visibility.Collapsed;
            return;
        }
        GroupItem? current = null;
        var nextTop = double.PositiveInfinity;
        foreach (var g in groups)
        {
            if (Table.ItemContainerGenerator.ContainerFromItem(g) is not GroupItem gi || !gi.IsVisible) continue;
            var top = gi.TranslatePoint(new Point(0, 0), _sv).Y;
            if (top < -0.5) current = gi;
            else { nextTop = top; break; }
        }
        if (current is null)
        {
            Sticky.Visibility = Visibility.Collapsed;
            return;
        }
        Sticky.Content = ((CollectionViewGroup)current.DataContext).Name;
        Sticky.Width = _sv.ViewportWidth;
        Sticky.Visibility = Visibility.Visible;
        var h = Sticky.ActualHeight > 0 ? Sticky.ActualHeight : 46;
        StickyShift.Y = Math.Min(0, nextTop - h);
    }

    /// <summary>hosts를 다시 읽어 원래 줄 · 깨진 구역 · 구역 밖 같은 이름을 살핀다(그리기는 Rebuild).</summary>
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
        _originals = doc.OutsideHostLines();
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
            ShowBanner("hosts 원래 줄에도 같은 이름이 있습니다. 앱에서 꺼도 이 줄 때문에 계속 그 IP로 갈 수 있습니다.\n"
                + lines + "\n[hosts 열기]에서 이 줄 앞에 #을 붙여 저장한 뒤, … → [hosts 다시 읽기]를 누르세요.", critical: false);
        }
        else Banner.Visibility = Visibility.Collapsed;
        return doc;
    }

    private void ShowBanner(string text, bool critical)
    {
        BannerText.Text = text;
        BannerIcon.Text = critical ? "\uEA39" : "\uE7BA";
        BannerIcon.SetResourceReference(TextBlock.ForegroundProperty, critical ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush");
        Banner.SetResourceReference(Border.BackgroundProperty, critical ? "SystemFillColorCriticalBackgroundBrush" : "SystemFillColorCautionBackgroundBrush");
        Banner.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        Banner.Visibility = Visibility.Visible;
    }

    private void SetStatus(string text, bool warn = false)
    {
        StatusText.Text = text;
        StatusIcon.Text = warn ? "\uE7BA" : "\uE946";
        StatusIcon.SetResourceReference(TextBlock.ForegroundProperty, warn ? "SystemFillColorCautionBrush" : "TextFillColorTertiaryBrush");
    }

    private void ShowError(string text)
    {
        if (_smoke) throw new InvalidOperationException("smoke: " + text);
        MessageBox.Show(this, text, "HostSwitch", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private MessageBoxResult Ask(string text, MessageBoxButton buttons = MessageBoxButton.YesNo) =>
        _smoke ? MessageBoxResult.Yes : MessageBox.Show(this, text, "HostSwitch", buttons, MessageBoxImage.Question);

    private RowVm? Selected => Table.SelectedItem as RowVm;
    private RowVm? SelectedApp => Selected is { IsApp: true } r ? r : null;

    // ───────────── 켜기 · 끄기 ─────────────

    private async void RowToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RowVm { IsApp: true } row) return;
        Table.SelectedItem = row;
        await ToggleRowAsync(row.Key);
    }

    private async Task ToggleRowAsync(string id)
    {
        var next = CloneEntries();
        var target = next.First(x => x.Id == id);
        target.Enabled = !target.Enabled;
        await CommitAsync(next, $"{string.Join(" ", target.Names)} {(target.Enabled ? "켬" : "끔")}");
    }

    private async void GroupSwitch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GroupInfo { IsOriginal: false } g) await ToggleGroupAsync(g.Name);
    }

    // 트레이 메뉴 클릭은 UI 스레드에서 온다. async void라 예외도 전역 처리로 간다.
    private async void ToggleGroupFromTray(string name) => await ToggleGroupAsync(name);

    /// <summary>묶음이 모두 켜져 있으면 모두 끄고, 아니면 모두 켠다.</summary>
    private async Task ToggleGroupAsync(string name)
    {
        var next = CloneEntries();
        var members = next.Where(x => x.Group == name).ToList();
        if (members.Count == 0) return;
        var turnOn = !members.All(x => x.Enabled);
        members.ForEach(x => x.Enabled = turnOn);
        await CommitAsync(next, $"묶음 '{(name.Length == 0 ? "묶음 없음" : name)}' {(turnOn ? "켬" : "끔")}");
    }

    // ───────────── 추가 · 고치기 · 지우기 · 순서 ─────────────

    private IEnumerable<string> GroupNames() => _entries.Select(e => e.Group).Where(g => g.Length > 0).Distinct();

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return; // Ctrl+N은 창이 잠겨 있어도 들어온다
        var dlg = new EntryDialog(null, GroupNames(), SelectedApp?.Entry!.Group) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        var next = CloneEntries();
        next.Add(dlg.Result);
        if (await CommitAsync(next, $"{string.Join(" ", dlg.Result.Names)} 추가"))
        {
            Table.SelectedItem = _rows.FirstOrDefault(r => r.Key == dlg.Result.Id);
            Table.ScrollIntoView(Table.SelectedItem);
        }
    }

    private async void Edit_Click(object sender, RoutedEventArgs e) => await EditSelectedAsync();
    private async void Delete_Click(object sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    private async void EditRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RowVm row) { Table.SelectedItem = row; await EditSelectedAsync(); }
    }

    private async void DeleteRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RowVm row) { Table.SelectedItem = row; await DeleteSelectedAsync(); }
    }

    private async void Table_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 스위치 · 단추를 빠르게 두 번 누른 것은 고치기가 아니다
        if (e.OriginalSource is DependencyObject d && (FindParent<ButtonBase>(d) is not null || FindParent<ListBoxItem>(d) is null)) return;
        await EditSelectedAsync();
    }

    private async Task EditSelectedAsync()
    {
        if (SelectedApp is not { } row)
        {
            SetStatus(Selected is { IsOriginal: true } ? "hosts 원래 줄은 HostSwitch가 고치지 않습니다. 복사 단추로 목록에 넣은 뒤 고치세요." : "고칠 줄을 먼저 고르세요.");
            return;
        }
        var dlg = new EntryDialog(row.Entry, GroupNames(), null) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        var next = CloneEntries();
        next[next.FindIndex(x => x.Id == row.Key)] = dlg.Result;
        await CommitAsync(next, $"{string.Join(" ", dlg.Result.Names)} 고침");
    }

    private async Task DeleteSelectedAsync()
    {
        if (SelectedApp is not { } row) { SetStatus("지울 줄을 먼저 고르세요. (hosts 원래 줄은 지우지 않습니다)"); return; }
        if (Ask($"이 줄을 목록에서 지울까요?\n\n{row.Ip}  {row.NamesText}") != MessageBoxResult.Yes) return;
        var next = CloneEntries();
        next.RemoveAll(x => x.Id == row.Key);
        await CommitAsync(next, $"{row.NamesText} 지움");
    }

    private async void Up_Click(object sender, RoutedEventArgs e) => await MoveAsync(-1);
    private async void Down_Click(object sender, RoutedEventArgs e) => await MoveAsync(+1);

    /// <summary>같은 묶음 안에서 이웃과 자리를 바꾼다(화면도 묶음 안 순서로 보인다).</summary>
    private async Task MoveAsync(int delta)
    {
        if (SelectedApp is not { } row) return;
        var j = Neighbor(row.Entry!, delta);
        if (j < 0) return;
        var next = CloneEntries();
        var i = next.FindIndex(x => x.Id == row.Key);
        (next[i], next[j]) = (next[j], next[i]);
        await CommitAsync(next, "순서 바꿈");
    }

    private async void CopyOriginal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RowVm { Line: { } line }) return;
        HostEntry entry;
        try
        {
            entry = HostValidation.Normalize(new HostEntry { Ip = line.Ip, Names = [.. line.Names], Group = "hosts에서 복사", Memo = $"hosts {line.LineNumber}번째 줄에서", Enabled = false });
        }
        catch (HostSwitchException ex) { ShowError("이 줄은 목록에 넣을 수 없습니다: " + ex.UserMessage); return; }
        var (merged, added, _) = HostSwitchJson.Merge(_entries, [entry], enable: false);
        if (added == 0) { SetStatus("이미 목록에 같은 줄이 있습니다."); return; }
        await CommitAsync(merged, $"{line.LineNumber}번째 줄을 목록에 복사(꺼짐). 앱으로 켜고 끄려면 원래 줄 앞에 #을 붙이세요");
    }

    private async void Table_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete: e.Handled = true; await DeleteSelectedAsync(); break;
            case Key.Enter: e.Handled = true; await EditSelectedAsync(); break;
            case Key.Space when SelectedApp is { } row: e.Handled = true; await ToggleRowAsync(row.Key); break;
        }
    }

    // ───────────── 이름 확인 ─────────────

    private async void Check_Click(object sender, RoutedEventArgs e) => await CheckNamesAsync();

    private async Task CheckNamesAsync()
    {
        if (_rows.Count == 0) { SetStatus("확인할 줄이 없습니다."); return; }
        SetBusy(true);
        try
        {
            SetStatus("이름을 풀어 보는 중…");
            var names = _rows.SelectMany(r => r.Entry?.Names ?? (IEnumerable<string>)r.Line!.Names).Distinct().ToList();
            var results = (await Task.WhenAll(names.Select(n => NameCheck.ResolveAsync(n)))).ToDictionary(r => r.Name);
            _checks.Clear();
            int ok = 0, bad = 0;
            foreach (var row in _rows)
            {
                var parts = (row.Entry?.Names ?? (IEnumerable<string>)row.Line!.Names).Select(n => results[n]).ToList();
                var tip = string.Join("\n", parts.Select(Describe));
                if (row.Enabled)
                {
                    var wrong = parts.Where(r => !r.Matches(row.Ip)).ToList();
                    if (wrong.Count == 0) { _checks[row.Key] = ("이 IP로 갑니다", tip, CheckKind.Ok); if (row.IsApp) ok++; }
                    else { _checks[row.Key] = (string.Join(", ", wrong.Select(Short)), tip, CheckKind.Bad); if (row.IsApp) bad++; }
                }
                else _checks[row.Key] = (string.Join(", ", parts.Select(Short)), tip, CheckKind.Info);
            }
            Rebuild();
            SetStatus($"{DateTime.Now:HH:mm:ss}  이름 확인 — 켜진 줄 중 맞음 {ok} · 다름 {bad}. "
                + (bad > 0 ? "다르면 위 알림(원래 줄 · 깨진 구역)이나 백신 차단을 확인하세요. " : "")
                + "브라우저는 DNS를 따로 기억해 1분쯤 늦게 바뀔 수 있습니다(창을 모두 닫았다 열면 바로 바뀜).", warn: bad > 0);
        }
        finally { SetBusy(false); }

        static string Describe(NameResult r) =>
            r.Error is not null ? $"{r.Name} → ({r.Error})" : $"{r.Name} → {string.Join(", ", r.Addresses)}";
        static string Short(NameResult r) =>
            r.Error is not null ? r.Error : string.Join(", ", r.Addresses.Take(2)) + (r.Addresses.Count > 2 ? " …" : "");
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
        if (SelectedApp?.Entry is { Group.Length: > 0 } sel)
        {
            var a = Ask($"고른 줄의 묶음 '{sel.Group}'만 내보낼까요?\n\n[예] 이 묶음만\n[아니요] 목록 전체", MessageBoxButton.YesNoCancel);
            if (a == MessageBoxResult.Cancel) return;
            if (a == MessageBoxResult.Yes) { toExport = _entries.Where(x => x.Group == sel.Group).ToList(); name = sel.Group; }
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
        Rebuild();
        if (doc is null || doc.State == BlockState.Broken) return;
        SetStatus($"{DateTime.Now:HH:mm:ss}  hosts를 다시 읽었습니다. "
            + (NeedsSync(doc) ? "hosts 구역이 목록과 다릅니다 — 아무 체크나 바꾸면 목록대로 맞춥니다." : "hosts 구역이 목록과 같습니다."));
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MoreBtn.ContextMenu.PlacementTarget = MoreBtn;
        MoreBtn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        MoreBtn.ContextMenu.IsOpen = true;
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
            _lastApplied = DateTime.Now;
            SetStatus($"{DateTime.Now:HH:mm:ss}  hosts에서 HostSwitch 구역을 뺐습니다. 모든 줄이 꺼졌습니다.");
        }
        catch (Exception ex) when (ex is HostSwitchException or IOException or UnauthorizedAccessException)
        {
            ShowError(((ex as HostSwitchException)?.UserMessage ?? ex.Message)
                + "\n\n(목록을 저장하지 못했다면, 다음에 켤 때 앱이 hosts 구역을 다시 만들지 묻습니다.)");
        }
        finally { RefreshHostsState(); Rebuild(); SetBusy(false); }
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

    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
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
        Width = 1040;
        Height = 660;
        var sample = Path.Combine(AppContext.BaseDirectory, "sample-dev-servers.json");
        var incoming = HostSwitchJson.Parse(await File.ReadAllTextAsync(sample), "견본");
        await ImportAsync(incoming, "견본");
        if (!File.ReadAllText(_svc.HostsPath).Contains("192.0.2.10\tapp.example.test")) throw new InvalidOperationException("smoke: 가져와 켠 줄이 hosts에 없음");
        await ToggleGroupAsync("개발 서버");
        if (File.ReadAllText(_svc.HostsPath).Contains("app.example.test")) throw new InvalidOperationException("smoke: 묶음을 껐는데 hosts에 남음");
        await ToggleGroupAsync("개발 서버");
        var more = CloneEntries();
        more.Add(new HostEntry { Ip = "198.51.100.20", Names = ["stage.example.test"], Group = "스테이징", Enabled = true, Memo = "스테이징 웹" });
        more.Add(new HostEntry { Ip = "198.51.100.21", Names = ["stage-api.example.test"], Group = "스테이징", Enabled = false });
        more.Add(new HostEntry { Ip = "203.0.113.5", Names = ["legacy.example.test"], Group = "", Enabled = false, Memo = "예전 서버" });
        await CommitAsync(more, "연기 시험 줄 추가");
        await ToggleRowAsync(_entries.First(x => x.Names[0] == "api.example.test").Id); // 일부만 켜진 묶음
        await CheckNamesAsync();
        if (_originals.Count == 0) throw new InvalidOperationException("smoke: hosts 원래 줄이 목록에 없음");

        Table.SelectedItem = _rows[1];
        await Settle();
        Snap(this, "1-light.png");
        _originalGroup.IsExpanded = true;
        await Settle();
        _sv?.ScrollToVerticalOffset(150);
        await Settle();
        if (Sticky.Visibility != Visibility.Visible) throw new InvalidOperationException("smoke: 스크롤했는데 sticky 머리가 없음");
        Snap(this, "2-sticky.png");
        Application.Current.ThemeMode = ThemeMode.Dark;
        _sv?.ScrollToVerticalOffset(0);
        await Settle();
        Snap(this, "3-dark.png");
        var dlg = new EntryDialog(_entries[0], GroupNames(), null) { Owner = this };
        dlg.Show();
        await Settle();
        Snap(dlg, "4-dialog-dark.png");
        dlg.Close();
        Application.Current.ThemeMode = ThemeMode.Light;
        Banner.Visibility = Visibility.Collapsed;
        await Settle();
        Snap(this, "5-light-again.png");

        File.WriteAllText(Path.Combine(_smokeDir!, "smoke-ok.txt"), StatusText.Text);
        Application.Current.Shutdown(0);
    }

    private async Task Settle()
    {
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await Task.Delay(400);
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>창 내용을 PNG로(창 틀 제외, 1.5배).</summary>
    private void Snap(Window w, string name)
    {
        if (w.Content is not FrameworkElement el) return;
        el.UpdateLayout();
        var m = el.Margin;
        var (width, height) = (el.ActualWidth + m.Left + m.Right, el.ActualHeight + m.Top + m.Bottom);
        const double scale = 1.5;
        var bg = w.TryFindResource("SolidBackgroundFillColorBaseBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(bg, null, new Rect(0, 0, width, height));
            // VisualBrush는 기본으로 그려진 부분만 잘라 늘리므로, 요소 크기 그대로 그리게 한다.
            var brush = new System.Windows.Media.VisualBrush(el)
            {
                ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, el.ActualWidth, el.ActualHeight),
                Stretch = System.Windows.Media.Stretch.None,
                AlignmentX = System.Windows.Media.AlignmentX.Left,
                AlignmentY = System.Windows.Media.AlignmentY.Top,
            };
            dc.DrawRectangle(brush, null, new Rect(m.Left, m.Top, el.ActualWidth, el.ActualHeight));
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(Path.Combine(_smokeDir!, name));
        enc.Save(f);
    }
}

internal sealed class RelayCommand(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
