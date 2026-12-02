using HostSwitch.Core;
using static HostSwitch.Core.Tests.H;

namespace HostSwitch.Core.Tests;

public class ValidationAndConflictTests
{
    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10")]
    [InlineData(" 0.0.0.0 ", "0.0.0.0")]
    [InlineData("::1", "::1")]
    [InlineData("FE80:0000::0001", "fe80::1")]
    public void Valid_IPs_are_normalised(string input, string expected)
    {
        Assert.True(HostValidation.TryNormalizeIp(input, out var n, out _));
        Assert.Equal(expected, n);
    }

    [Theory]
    [InlineData("")]
    [InlineData("192.0.2")]
    [InlineData("256.1.1.1")]
    [InlineData("010.1.1.1")]
    [InlineData("1")]
    [InlineData("app.example.test")]
    [InlineData("fe80::1%eth0")]
    [InlineData("1.2.3.4.5")]
    [InlineData("１０.０.０.１")] // 전각 숫자(한글 IME)
    public void Invalid_IPs_are_refused_with_a_message(string input)
    {
        Assert.False(HostValidation.TryNormalizeIp(input, out _, out var err));
        Assert.NotEmpty(err);
    }

    [Theory]
    [InlineData("APP.Example.TEST", "app.example.test")]
    [InlineData("api.example.test.", "api.example.test")]
    [InlineData("intranet", "intranet")]
    [InlineData("1st.example", "1st.example")]
    public void Valid_names_are_normalised(string input, string expected)
    {
        Assert.True(HostValidation.TryNormalizeName(input, out var n, out _));
        Assert.Equal(expected, n);
    }

    [Theory]
    [InlineData("*.example.test")]
    [InlineData("https://app.example.test")]
    [InlineData("-bad.kr")]
    [InlineData("bad-.kr")]
    [InlineData("a..b")]
    [InlineData("under_score.kr")]
    [InlineData("한글.kr")]
    public void Invalid_names_are_refused_with_a_message(string input)
    {
        Assert.False(HostValidation.TryNormalizeName(input, out _, out var err));
        Assert.NotEmpty(err);
    }

    [Fact]
    public void A_63_char_label_is_fine_and_64_is_not()
    {
        Assert.True(HostValidation.TryNormalizeName(new string('a', 63) + ".kr", out _, out _));
        Assert.False(HostValidation.TryNormalizeName(new string('a', 64) + ".kr", out _, out _));
    }

    [Fact]
    public void Normalize_splits_names_on_spaces_and_commas_and_drops_repeats()
    {
        var e = HostValidation.Normalize(new HostEntry { Ip = "1.2.3.4", Names = ["A.kr, b.kr", "a.kr"] });
        Assert.Equal(["a.kr", "b.kr"], e.Names);
        Assert.Throws<HostSwitchException>(() => HostValidation.Normalize(new HostEntry { Ip = "1.2.3.4", Names = [" "] }));
    }

    [Fact]
    public void Renderer_writes_only_enabled_entries_one_name_per_line_and_no_comment_lines()
    {
        var lines = HostsRenderer.Render([E("1.1.1.1", "a.kr b.kr"), E("2.2.2.2", "c.kr", on: false)]);
        Assert.Equal(["1.1.1.1\ta.kr", "1.1.1.1\tb.kr"], lines);
    }

    [Fact]
    public void The_same_name_in_two_enabled_entries_is_reported_but_not_when_one_is_off()
    {
        var a = E("1.1.1.1", "app.example.test", group: "사무실");
        var b = E("2.2.2.2", "app.example.test", group: "외부");
        var clash = Assert.Single(Conflicts.DuplicateEnabledNames([a, b]));
        Assert.Equal("app.example.test", clash.Name);
        Assert.Equal(2, clash.Where.Count);
        b.Enabled = false;
        Assert.Empty(Conflicts.DuplicateEnabledNames([a, b]));
    }

    [Fact]
    public void A_name_also_present_outside_the_block_is_reported()
    {
        var doc = HostsDocument.Parse(B("10.0.0.1 app.example.test\r\n#1.1.1.1 api.example.test\r\n"));
        var hit = Assert.Single(Conflicts.OutsideClashes(doc, [E("1.1.1.1", "app.example.test api.example.test")]));
        Assert.Equal(1, hit.LineNumber);
    }

    [Fact]
    public void Block_lines_left_without_a_config_come_back_as_enabled_entries_one_per_IP()
    {
        var doc = HostsDocument.Parse(B($"{Begin}\r\n10.1.1.1\ta.kr\r\n10.1.1.1\tb.kr\r\n10.2.2.2\tc.kr\r\n{End}\r\n"));
        var c = Conflicts.BlockCandidates(doc);
        Assert.Equal(["10.1.1.1", "10.2.2.2"], c.Select(e => e.Ip));
        Assert.Equal(["a.kr", "b.kr"], c[0].Names);
        Assert.All(c, e => Assert.True(e.Enabled));
    }

    [Fact]
    public void Import_candidates_skip_localhost_and_unparseable_lines_and_come_in_off()
    {
        var doc = HostsDocument.Parse(B("127.0.0.1 localhost\r\n::1 localhost\r\nfoo bar.kr\r\n10.0.0.1 a.kr b.kr\r\n"));
        var c = Assert.Single(Conflicts.ImportCandidates(doc));
        Assert.Equal(("10.0.0.1", false), (c.Ip, c.Enabled));
        Assert.Equal(["a.kr", "b.kr"], c.Names);
    }
}
