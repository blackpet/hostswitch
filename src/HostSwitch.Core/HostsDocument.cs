using System.Text;

namespace HostSwitch.Core;

public enum BlockState { Absent, Present, Broken }

/// <summary>hosts 파일에서 찾은, 주석이 아닌 한 줄(구역 밖 줄 검사용).</summary>
public sealed record HostLine(int LineNumber, string Ip, IReadOnlyList<string> Names, string Raw);

/// <summary>
/// hosts 파일 한 벌. 구역 밖 글은 문자열을 잘라 붙이기만 하므로 바뀌지 않는다.
/// </summary>
public sealed class HostsDocument
{
    public const string BeginMarker = "# >>> HostSwitch (자동 관리 — 손으로 고치지 마세요)";
    public const string EndMarker = "# <<< HostSwitch";
    private const string BeginPrefix = "# >>> HostSwitch";
    private const string EndPrefix = "# <<< HostSwitch";

    private readonly record struct Line(int Start, string Content, string Terminator)
    {
        public int End => Start + Content.Length + Terminator.Length;
    }

    private readonly List<Line> _lines;
    private readonly int _beginLine = -1;
    private readonly int _endLine = -1;

    public byte[] OriginalBytes { get; }
    public HostsEncoding Encoding { get; }
    public string Text { get; }
    /// <summary>파일이 주로 쓰는 줄바꿈. 줄바꿈이 하나도 없으면 Windows 기본인 CRLF.</summary>
    public string NewLine { get; }
    public bool EndsWithNewLine { get; }
    public BlockState State { get; }
    public string? BrokenReason { get; }

    private HostsDocument(byte[] bytes)
    {
        OriginalBytes = bytes;
        (Encoding, Text) = HostsCodec.Decode(bytes);
        _lines = SplitLines(Text);
        EndsWithNewLine = Text.EndsWith('\n');
        var crlf = _lines.Count(l => l.Terminator == "\r\n");
        var lf = _lines.Count(l => l.Terminator == "\n");
        NewLine = lf > crlf ? "\n" : "\r\n";

        var begins = new List<int>();
        var ends = new List<int>();
        for (var i = 0; i < _lines.Count; i++)
        {
            var t = _lines[i].Content.Trim();
            if (t.StartsWith(BeginPrefix, StringComparison.Ordinal)) begins.Add(i);
            else if (t.StartsWith(EndPrefix, StringComparison.Ordinal)) ends.Add(i);
        }

        (State, BrokenReason) = (begins.Count, ends.Count) switch
        {
            (0, 0) => (BlockState.Absent, null),
            (1, 1) when begins[0] < ends[0] => (BlockState.Present, null),
            (1, 1) => (BlockState.Broken, $"끝 줄(# <<< HostSwitch, {ends[0] + 1}번째 줄)이 시작 줄({begins[0] + 1}번째 줄)보다 앞에 있습니다."),
            (> 1, _) => (BlockState.Broken, $"시작 줄(# >>> HostSwitch)이 {begins.Count}개 있습니다({Lines(begins)})."),
            (_, > 1) => (BlockState.Broken, $"끝 줄(# <<< HostSwitch)이 {ends.Count}개 있습니다({Lines(ends)})."),
            (1, 0) => (BlockState.Broken, $"시작 줄({begins[0] + 1}번째 줄)은 있는데 끝 줄(# <<< HostSwitch)이 없습니다."),
            _ => (BlockState.Broken, $"끝 줄({ends[0] + 1}번째 줄)은 있는데 시작 줄(# >>> HostSwitch)이 없습니다."),
        };
        if (State == BlockState.Present) (_beginLine, _endLine) = (begins[0], ends[0]);
        // UTF-16 파일에 깨진 글자가 있으면 글자로 바꿨다 되돌릴 때 바이트가 달라진다: 구역 밖을 지키려고 쓰지 않는다.
        if (!HostsCodec.Encode(Encoding, Text).AsSpan().SequenceEqual(bytes))
            (State, BrokenReason) = (BlockState.Broken, "hosts 파일 인코딩(UTF-16)에 깨진 글자가 있어, 다른 줄을 바꾸지 않고는 쓸 수 없습니다. 메모장으로 열어 다른 이름으로 저장 → 인코딩 'ANSI' 또는 'UTF-8'로 저장해 주세요.");
    }

    private static string Lines(List<int> idx) => string.Join(", ", idx.Select(i => $"{i + 1}번째 줄"));

    public static HostsDocument Parse(byte[] bytes) => new(bytes);

    private static List<Line> SplitLines(string text)
    {
        var lines = new List<Line>();
        var start = 0;
        while (start < text.Length)
        {
            var nl = text.IndexOf('\n', start);
            if (nl < 0) { lines.Add(new Line(start, text[start..], "")); break; }
            var contentEnd = nl > start && text[nl - 1] == '\r' ? nl - 1 : nl;
            lines.Add(new Line(start, text[start..contentEnd], text[contentEnd..(nl + 1)]));
            start = nl + 1;
        }
        return lines;
    }

    /// <summary>구역 안 줄(시작 · 끝 줄 제외)을 읽을 수 있는 글로.</summary>
    public IReadOnlyList<string> BlockLines() => State != BlockState.Present
        ? []
        : _lines.Skip(_beginLine + 1).Take(_endLine - _beginLine - 1)
            .Select(l => HostsCodec.FromStorage(Encoding, l.Content)).ToList();

    /// <summary>구역 밖의, 주석이 아닌 hosts 줄들.</summary>
    public IReadOnlyList<HostLine> OutsideHostLines()
    {
        var result = new List<HostLine>();
        for (var i = 0; i < _lines.Count; i++)
        {
            if (State == BlockState.Present && i >= _beginLine && i <= _endLine) continue;
            var raw = HostsCodec.FromStorage(Encoding, _lines[i].Content);
            var hash = raw.IndexOf('#');
            var body = hash >= 0 ? raw[..hash] : raw;
            var parts = body.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var names = parts.Skip(1).Select(n => n.TrimEnd('.').ToLowerInvariant()).ToList();
            result.Add(new HostLine(i + 1, parts[0], names, raw.Trim()));
        }
        return result;
    }

    /// <summary>구역을 주어진 줄들로 바꾼(없으면 끝에 붙인) 파일 바이트.</summary>
    public byte[] WithBlock(IEnumerable<string> lines)
    {
        ThrowIfBroken();
        var nl = NewLine;
        var sb = new StringBuilder();
        sb.Append(BeginMarker).Append(nl);
        foreach (var l in lines) sb.Append(l).Append(nl);
        sb.Append(EndMarker);
        string text;
        if (State == BlockState.Present)
        {
            var begin = _lines[_beginLine];
            var end = _lines[_endLine];
            sb.Append(end.Terminator);
            text = Text[..begin.Start] + HostsCodec.ToStorage(Encoding, sb.ToString()) + Text[end.End..];
        }
        else
        {
            // 원래 끝 줄바꿈 유무를 그대로: 끝에 줄바꿈이 없던 파일이면 구역 끝에도 두지 않는다.
            var lead = Text.Length > 0 && !EndsWithNewLine ? nl : "";
            if (Text.Length == 0 || EndsWithNewLine) sb.Append(nl);
            text = Text + HostsCodec.ToStorage(Encoding, lead + sb);
        }
        return HostsCodec.Encode(Encoding, text);
    }

    /// <summary>구역(시작 줄부터 끝 줄까지)을 통째로 뺀 파일 바이트. 앱이 붙이기 전 모양으로 돌아간다.</summary>
    public byte[] WithoutBlock()
    {
        ThrowIfBroken();
        if (State == BlockState.Absent) return OriginalBytes;
        var begin = _lines[_beginLine];
        var end = _lines[_endLine];
        var before = Text[..begin.Start];
        var after = Text[end.End..];
        // 끝에 줄바꿈이 없던 파일에 붙였던 구역이면, 그때 넣은 줄바꿈 하나도 걷는다.
        if (after.Length == 0 && end.Terminator.Length == 0)
        {
            if (before.EndsWith("\r\n")) before = before[..^2];
            else if (before.EndsWith('\n')) before = before[..^1];
        }
        return HostsCodec.Encode(Encoding, before + after);
    }

    private void ThrowIfBroken()
    {
        if (State == BlockState.Broken) throw new HostsBlockBrokenException(BrokenReason!);
    }
}
