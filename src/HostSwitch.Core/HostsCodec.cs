using System.Text;

namespace HostSwitch.Core;

public enum HostsEncoding { NoBom, Utf8Bom, Utf16LeBom, Utf16BeBom }

/// <summary>
/// hosts 파일 바이트를 글자로 바꾸되, 구역 밖 줄을 한 바이트도 바꾸지 않도록 무손실로 다룬다.
/// BOM이 없거나 UTF-8 BOM이면 바이트 하나를 글자 하나(Latin-1)로 옮겨 다루고(어떤 코드 페이지여도 그대로 돌아온다),
/// 앱이 쓰는 줄만 UTF-8 바이트로 바꿔 끼운다. UTF-16 BOM 파일은 UTF-16 그대로 다룬다.
/// </summary>
public static class HostsCodec
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16Le = [0xFF, 0xFE];
    private static readonly byte[] Utf16Be = [0xFE, 0xFF];

    public static (HostsEncoding Encoding, string Text) Decode(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith(Utf8Bom)) return (HostsEncoding.Utf8Bom, Encoding.Latin1.GetString(span[3..]));
        if (span.StartsWith(Utf16Le)) return (HostsEncoding.Utf16LeBom, Encoding.Unicode.GetString(span[2..]));
        if (span.StartsWith(Utf16Be)) return (HostsEncoding.Utf16BeBom, Encoding.BigEndianUnicode.GetString(span[2..]));
        return (HostsEncoding.NoBom, Encoding.Latin1.GetString(span));
    }

    public static byte[] Encode(HostsEncoding encoding, string text) => encoding switch
    {
        HostsEncoding.Utf8Bom => [.. Utf8Bom, .. Encoding.Latin1.GetBytes(text)],
        HostsEncoding.Utf16LeBom => [.. Utf16Le, .. Encoding.Unicode.GetBytes(text)],
        HostsEncoding.Utf16BeBom => [.. Utf16Be, .. Encoding.BigEndianUnicode.GetBytes(text)],
        _ => Encoding.Latin1.GetBytes(text),
    };

    /// <summary>앱이 쓰는 글(유니코드)을 파일 안 표현으로.</summary>
    public static string ToStorage(HostsEncoding encoding, string unicode) =>
        IsUtf16(encoding) ? unicode : Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(unicode));

    /// <summary>파일 안 표현을 읽을 수 있는 글로(UTF-8로 읽히면 UTF-8, 아니면 바이트 그대로).</summary>
    public static string FromStorage(HostsEncoding encoding, string storage)
    {
        if (IsUtf16(encoding)) return storage;
        var bytes = Encoding.Latin1.GetBytes(storage);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return storage; }
    }

    private static bool IsUtf16(HostsEncoding e) => e is HostsEncoding.Utf16LeBom or HostsEncoding.Utf16BeBom;
}
