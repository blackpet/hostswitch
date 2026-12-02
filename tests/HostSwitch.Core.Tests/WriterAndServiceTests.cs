using HostSwitch.Core;
using static HostSwitch.Core.Tests.H;

namespace HostSwitch.Core.Tests;

public class WriterAndServiceTests
{
    private const string Hosts = @"C:\etc\hosts";
    private const string Data = @"C:\data";
    private static readonly byte[] Orig = B("127.0.0.1 localhost\r\n");

    private static (FakeFs fs, HostSwitchService svc) Setup()
    {
        var fs = new FakeFs();
        fs.Files[Hosts] = Orig;
        var t = new DateTime(2026, 12, 2, 9, 0, 0);
        return (fs, new HostSwitchService(fs, Hosts, Data, () => t = t.AddSeconds(1)));
    }

    private static string[] Backups(FakeFs fs) => fs.Files.Keys.Where(k => k.Contains("hosts-")).Order().ToArray();

    [Fact]
    public void Apply_writes_the_block_backs_up_the_old_file_and_saves_the_list()
    {
        var (fs, svc) = Setup();
        var r = svc.Apply([E("10.150.108.31", "ms.intobe.kr", group: "11층 meristem")]);
        Assert.Equal((WriteOutcome.Written, 1), (r.Outcome, r.LineCount));
        Assert.Contains("10.150.108.31\tms.intobe.kr", S(fs.Files[Hosts]));
        Assert.Equal(Orig, fs.Files[Backups(fs).Single()]);
        Assert.Equal("ms.intobe.kr", Assert.Single(svc.LoadEntries()).Names.Single());
        Assert.False(fs.Files.ContainsKey(Hosts + HostsWriter.TempSuffix));
    }

    [Fact]
    public void Applying_the_same_list_again_writes_nothing()
    {
        var (fs, svc) = Setup();
        svc.Apply([E("1.2.3.4", "a.kr")]);
        var writes = fs.Writes;
        Assert.Equal(WriteOutcome.Unchanged, svc.Apply([E("1.2.3.4", "a.kr")]).Outcome);
        Assert.Single(Backups(fs));
        Assert.Equal(writes + 1, fs.Writes); // 설정 파일 임시 쓰기 하나뿐(hosts · 백업은 그대로)
    }

    [Fact]
    public void Only_the_last_10_backups_are_kept()
    {
        var (fs, svc) = Setup();
        for (var i = 0; i < 13; i++) svc.Apply([E("1.2.3.4", $"a{i}.kr")]);
        var b = Backups(fs);
        Assert.Equal(10, b.Length);
        Assert.EndsWith("hosts-20261202-090013-000", b[^1]);
    }

    [Fact]
    public void A_failure_while_swapping_leaves_hosts_as_it_was_removes_the_temp_file_and_keeps_the_old_list()
    {
        var (fs, svc) = Setup();
        svc.Apply([E("1.2.3.4", "a.kr")]);
        var before = fs.Files[Hosts];
        fs.FailReplace = (_, _) => new IOException("sharing", unchecked((int)0x80070020));
        var ex = Assert.Throws<HostsWriteException>(() => svc.Apply([E("9.9.9.9", "b.kr")]));
        Assert.Equal(WriteFailure.Locked, ex.Kind);
        Assert.True(ex.Restored);
        Assert.Contains("Windows 보안", ex.UserMessage);
        Assert.Equal(before, fs.Files[Hosts]);
        Assert.False(fs.Files.ContainsKey(Hosts + HostsWriter.TempSuffix));
        Assert.Equal("a.kr", svc.LoadEntries().Single().Names.Single());
    }

    [Fact]
    public void When_the_list_cannot_be_saved_hosts_is_put_back_so_the_two_never_disagree()
    {
        var (fs, svc) = Setup();
        svc.Apply([E("1.2.3.4", "a.kr")]);
        var before = fs.Files[Hosts];
        fs.FailReplace = (src, _) => src.EndsWith("config.json.tmp") ? new IOException("locked by OneDrive") : null;
        var ex = Assert.Throws<HostSwitchException>(() => svc.Apply([E("9.9.9.9", "b.kr")]));
        Assert.Contains("되돌렸습니다", ex.UserMessage);
        Assert.Equal(before, fs.Files[Hosts]);
        Assert.Equal("a.kr", svc.LoadEntries().Single().Names.Single());
    }

    [Fact]
    public void An_unreadable_config_is_reported_as_such_not_as_an_empty_list()
    {
        var (fs, svc) = Setup();
        svc.Apply([E("1.2.3.4", "a.kr")]);
        var real = fs.Files[svc.ConfigPath];
        fs.Files.Remove(svc.ConfigPath);
        var locked = new LockedFs(fs, svc.ConfigPath);
        var svc2 = new HostSwitchService(locked, Hosts, Data);
        fs.Files[svc.ConfigPath] = real;
        Assert.Throws<ConfigUnreadableException>(() => svc2.LoadEntries());
    }

    private sealed class LockedFs(FakeFs inner, string locked) : IFileSystem
    {
        public bool Exists(string p) => inner.Exists(p);
        public byte[] ReadAllBytes(string p) => p == locked ? throw new IOException("locked") : inner.ReadAllBytes(p);
        public void WriteAllBytes(string p, byte[] b) => inner.WriteAllBytes(p, b);
        public void Replace(string s, string d) => inner.Replace(s, d);
        public void Delete(string p) => inner.Delete(p);
        public void CreateDirectory(string p) => inner.CreateDirectory(p);
        public IEnumerable<string> GetFiles(string d, string pat) => inner.GetFiles(d, pat);
        public bool IsReadOnly(string p) => inner.IsReadOnly(p);
        public bool IsReparsePoint(string p) => inner.IsReparsePoint(p);
    }

    [Fact]
    public void A_denied_temp_write_is_reported_as_access_denied()
    {
        var (fs, svc) = Setup();
        fs.FailWrite = p => p.EndsWith(HostsWriter.TempSuffix) ? new UnauthorizedAccessException() : null;
        var ex = Assert.Throws<HostsWriteException>(() => svc.Apply([E("1.2.3.4", "a.kr")]));
        Assert.Equal(WriteFailure.AccessDenied, ex.Kind);
        Assert.Contains("관리자 권한", ex.UserMessage);
        Assert.Equal(Orig, fs.Files[Hosts]);
        Assert.False(svc.ConfigExists);
    }

    [Fact]
    public void A_file_changed_after_the_swap_is_caught_by_the_read_back_and_restored()
    {
        var (fs, svc) = Setup();
        fs.TamperAfterReplace = _ => B("tampered");
        var ex = Assert.Throws<HostsWriteException>(() => svc.Apply([E("1.2.3.4", "a.kr")]));
        Assert.Equal((WriteFailure.VerifyFailed, true), (ex.Kind, ex.Restored));
        Assert.Equal(Orig, fs.Files[Hosts]);
    }

    [Fact]
    public void When_restoring_also_fails_the_message_says_how_to_restore_from_backup()
    {
        var (fs, svc) = Setup();
        fs.TamperAfterReplace = _ => B("tampered");
        fs.FailWrite = p => p == Hosts ? new UnauthorizedAccessException() : null;
        var ex = Assert.Throws<HostsWriteException>(() => svc.Apply([E("1.2.3.4", "a.kr")]));
        Assert.False(ex.Restored);
        Assert.Contains("백업 폴더", ex.UserMessage);
    }

    [Fact]
    public void Hosts_changed_by_someone_else_between_read_and_write_is_not_overwritten()
    {
        var fs = new FakeFs();
        fs.Files[Hosts] = Orig;
        var w = new HostsWriter(fs, Hosts, Data);
        fs.Files[Hosts] = B("someone else\r\n");
        var ex = Assert.Throws<HostsWriteException>(() => w.Write(Orig, B("new")));
        Assert.Equal(WriteFailure.ChangedUnderneath, ex.Kind);
        Assert.Equal("someone else\r\n", S(fs.Files[Hosts]));
    }

    [Fact]
    public void A_read_only_hosts_is_not_touched()
    {
        var (fs, svc) = Setup();
        fs.ReadOnly.Add(Hosts);
        var ex = Assert.Throws<HostsWriteException>(() => svc.Apply([E("1.2.3.4", "a.kr")]));
        Assert.Equal(WriteFailure.ReadOnly, ex.Kind);
        Assert.Equal(Orig, fs.Files[Hosts]);
        Assert.Empty(Backups(fs));
    }

    [Theory]
    [InlineData("")]
    [InlineData("backup")]
    [InlineData("config.json")]
    public void A_settings_or_backup_path_that_is_a_link_stops_the_elevated_write(string under)
    {
        var (fs, svc) = Setup();
        fs.Links.Add(under.Length == 0 ? Data : Path.Combine(Data, under));
        var ex = Assert.ThrowsAny<HostSwitchException>(() => svc.Apply([E("1.2.3.4", "a.kr")]));
        Assert.Contains("링크", ex.UserMessage);
        Assert.Equal(Orig, fs.Files[Hosts]);
        Assert.Empty(Backups(fs));
    }

    [Fact]
    public void A_broken_block_is_not_written_over()
    {
        var (fs, svc) = Setup();
        fs.Files[Hosts] = B($"{Begin}\r\n1.1.1.1 a.kr\r\n");
        Assert.Throws<HostsBlockBrokenException>(() => svc.Apply([E("1.2.3.4", "a.kr")]));
        Assert.Equal($"{Begin}\r\n1.1.1.1 a.kr\r\n", S(fs.Files[Hosts]));
    }

    [Fact]
    public void An_invalid_entry_stops_the_apply_before_hosts_is_touched()
    {
        var (fs, svc) = Setup();
        Assert.Throws<HostSwitchException>(() => svc.Apply([E("300.1.1.1", "a.kr")]));
        Assert.Equal(Orig, fs.Files[Hosts]);
    }

    [Fact]
    public void RemoveBlock_gives_back_the_original_hosts_but_keeps_the_list()
    {
        var (fs, svc) = Setup();
        svc.Apply([E("1.2.3.4", "a.kr")]);
        svc.RemoveBlock();
        Assert.Equal(Orig, fs.Files[Hosts]);
        Assert.Single(svc.LoadEntries());
    }

    [Fact]
    public void Real_files_on_disk_round_trip_through_the_physical_file_system()
    {
        var dir = Directory.CreateTempSubdirectory("hostswitch-");
        try
        {
            var hosts = Path.Combine(dir.FullName, "hosts");
            File.WriteAllBytes(hosts, Orig);
            var svc = new HostSwitchService(new PhysicalFileSystem(), hosts, Path.Combine(dir.FullName, "data"));
            svc.Apply([E("1.2.3.4", "a.kr")]);
            Assert.Contains("1.2.3.4\ta.kr", File.ReadAllText(hosts));
            Assert.Single(Directory.GetFiles(svc.BackupDir));
            svc.RemoveBlock();
            Assert.Equal(Orig, File.ReadAllBytes(hosts));
            Assert.False(File.Exists(hosts + HostsWriter.TempSuffix));
        }
        finally { dir.Delete(true); }
    }
}
