using System.Text;
using HostSwitch.Core;
using static HostSwitch.Core.Tests.H;

namespace HostSwitch.Core.Tests;

public class HostsDocumentTests
{
    private const string Windows = "# Copyright (c) 1993-2009 Microsoft Corp.\r\n#\r\n#\t127.0.0.1       localhost\r\n10.0.0.5 intra.local\r\n";

    [Fact]
    public void No_block_appends_one_at_the_end_with_the_files_CRLF_and_keeps_every_byte_before_it()
    {
        var doc = HostsDocument.Parse(B(Windows));
        Assert.Equal(BlockState.Absent, doc.State);
        var text = S(doc.WithBlock(["192.0.2.10\tapp.example.test"]));
        Assert.Equal(Windows + $"{Begin}\r\n192.0.2.10\tapp.example.test\r\n{End}\r\n", text);
    }

    [Fact]
    public void An_LF_file_gets_an_LF_block()
    {
        var lf = "127.0.0.1 localhost\n::1 localhost\n";
        var text = S(HostsDocument.Parse(B(lf)).WithBlock(["1.2.3.4\ta.b"]));
        Assert.Equal(lf + $"{Begin}\n1.2.3.4\ta.b\n{End}\n", text);
        Assert.DoesNotContain("\r", text);
    }

    [Fact]
    public void A_file_without_a_final_newline_stays_without_one_and_removing_the_block_restores_it_exactly()
    {
        var orig = B("127.0.0.1 localhost\r\n10.0.0.5 x.local");
        var added = HostsDocument.Parse(orig).WithBlock(["1.2.3.4\ta.b"]);
        Assert.Equal($"127.0.0.1 localhost\r\n10.0.0.5 x.local\r\n{Begin}\r\n1.2.3.4\ta.b\r\n{End}", S(added));
        Assert.Equal(orig, HostsDocument.Parse(added).WithoutBlock());
    }

    [Fact]
    public void An_empty_or_missing_hosts_gets_just_the_block()
    {
        Assert.Equal($"{Begin}\r\n{End}\r\n", S(HostsDocument.Parse([]).WithBlock([])));
    }

    [Fact]
    public void An_existing_block_is_replaced_and_the_lines_around_it_are_byte_for_byte_the_same()
    {
        var before = "# top\r\n10.0.0.1  a.local   # 주석 그대로\r\n";
        var after = "\r\n# bottom\tline\r\n192.168.0.9 b.local";
        var orig = before + $"{Begin}\r\n9.9.9.9\told.name\r\n{End}\r\n" + after;
        var text = S(HostsDocument.Parse(B(orig)).WithBlock(["1.1.1.1\tnew.name", "1.1.1.1\tnew2.name"]));
        Assert.Equal(before + $"{Begin}\r\n1.1.1.1\tnew.name\r\n1.1.1.1\tnew2.name\r\n{End}\r\n" + after, text);
    }

    [Fact]
    public void A_block_at_EOF_without_a_terminator_keeps_having_none()
    {
        var orig = $"a\r\n{Begin}\r\n{End}";
        Assert.Equal($"a\r\n{Begin}\r\n1.2.3.4\tx.y\r\n{End}", S(HostsDocument.Parse(B(orig)).WithBlock(["1.2.3.4\tx.y"])));
    }

    [Fact]
    public void Writing_the_same_block_twice_gives_the_same_bytes()
    {
        var once = HostsDocument.Parse(B(Windows)).WithBlock(["1.2.3.4\ta.b"]);
        Assert.Equal(once, HostsDocument.Parse(once).WithBlock(["1.2.3.4\ta.b"]));
    }

    [Fact]
    public void Removing_the_block_gives_back_the_original_file()
    {
        var orig = B(Windows);
        var added = HostsDocument.Parse(orig).WithBlock(["1.2.3.4\ta.b"]);
        Assert.Equal(orig, HostsDocument.Parse(added).WithoutBlock());
    }

    [Fact]
    public void A_UTF8_BOM_is_kept_and_the_Korean_marker_is_written_as_UTF8()
    {
        var orig = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(B("127.0.0.1 localhost\r\n")).ToArray();
        var outBytes = HostsDocument.Parse(orig).WithBlock(["1.2.3.4\ta.b"]);
        Assert.Equal(orig, outBytes[..orig.Length]);
        Assert.Equal($"\uFEFF127.0.0.1 localhost\r\n{Begin}\r\n1.2.3.4\ta.b\r\n{End}\r\n", Encoding.UTF8.GetString(outBytes));
        Assert.Equal(BlockState.Present, HostsDocument.Parse(outBytes).State);
        Assert.Equal(["1.2.3.4\ta.b"], HostsDocument.Parse(outBytes).BlockLines());
    }

    [Fact]
    public void A_UTF16_file_stays_UTF16()
    {
        var orig = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("127.0.0.1 localhost\r\n")).ToArray();
        var outBytes = HostsDocument.Parse(orig).WithBlock(["1.2.3.4\ta.b"]);
        Assert.Equal(orig, outBytes[..orig.Length]);
        Assert.Equal(["1.2.3.4\ta.b"], HostsDocument.Parse(outBytes).BlockLines());
    }

    [Fact]
    public void A_UTF16_file_that_would_not_round_trip_is_treated_as_broken()
    {
        // 짝 없는 서로게이트(0xD800) — 글자로 바꾸면 U+FFFD가 되어 바이트가 달라진다
        var bad = new byte[] { 0xFF, 0xFE, 0x61, 0x00, 0x00, 0xD8, 0x0D, 0x00, 0x0A, 0x00 };
        var doc = HostsDocument.Parse(bad);
        Assert.Equal(BlockState.Broken, doc.State);
        Assert.Throws<HostsBlockBrokenException>(() => doc.WithBlock([]));
    }

    [Fact]
    public void Non_UTF8_bytes_outside_the_block_such_as_CP949_Korean_are_kept_byte_for_byte()
    {
        // "# 사내" 를 CP949로 쓴 바이트(UTF-8로는 깨진 글자)
        var cp949 = new byte[] { 0x23, 0x20, 0xBB, 0xE7, 0xB3, 0xBB, 0x0D, 0x0A, 0x80, 0xFF, 0x0D, 0x0A };
        var outBytes = HostsDocument.Parse(cp949).WithBlock(["1.2.3.4\ta.b"]);
        Assert.Equal(cp949, outBytes[..cp949.Length]);
        Assert.Equal(cp949, HostsDocument.Parse(outBytes).WithoutBlock());
    }

    [Theory]
    [InlineData("시작만", "x\r\n" + Begin + "\r\n1.1.1.1 a.b\r\n")]
    [InlineData("끝만", "x\r\n" + End + "\r\n")]
    [InlineData("시작 둘", Begin + "\r\n" + Begin + "\r\n" + End + "\r\n")]
    [InlineData("끝 둘", Begin + "\r\n" + End + "\r\n" + End + "\r\n")]
    [InlineData("거꾸로", End + "\r\n" + Begin + "\r\n")]
    public void A_broken_block_is_refused_and_nothing_is_written(string why, string text)
    {
        var doc = HostsDocument.Parse(B(text));
        Assert.Equal(BlockState.Broken, doc.State);
        Assert.False(string.IsNullOrEmpty(doc.BrokenReason), why);
        Assert.Throws<HostsBlockBrokenException>(() => doc.WithBlock([]));
        Assert.Throws<HostsBlockBrokenException>(() => doc.WithoutBlock());
    }

    [Fact]
    public void A_marker_with_different_trailing_text_or_indentation_is_still_recognised()
    {
        var doc = HostsDocument.Parse(B("  # >>> HostSwitch (예전 문구)\r\n1.1.1.1\ta.b\r\n# <<< HostSwitch\r\n"));
        Assert.Equal(BlockState.Present, doc.State);
        Assert.Equal(["1.1.1.1\ta.b"], doc.BlockLines());
    }

    [Fact]
    public void Outside_lines_skip_comments_and_the_block()
    {
        var doc = HostsDocument.Parse(B($"# 1.1.1.1 c.d\r\n10.0.0.1 A.b  c.d # memo\r\n{Begin}\r\n2.2.2.2\tx.y\r\n{End}\r\n   \r\n"));
        var l = Assert.Single(doc.OutsideHostLines());
        Assert.Equal(("10.0.0.1", 2), (l.Ip, l.LineNumber));
        Assert.Equal(["a.b", "c.d"], l.Names);
    }
}
