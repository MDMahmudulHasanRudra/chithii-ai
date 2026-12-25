using System.Text;

namespace RudraAI.Api.Services;

/// <summary>
/// How a text file is stored on disk. An edit keeps the encoding, byte-order mark and line endings the file
/// already had, because the model and the web editor only ever send plain "\n" text.
/// </summary>
internal sealed record WorkspaceText(Encoding Encoding, byte[] Mark, bool Crlf)
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16Little = new UnicodeEncoding(false, false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16Big = new UnicodeEncoding(true, false, throwOnInvalidBytes: true);

    // Maps every byte to one character and back, so text in an old encoding survives an edit unchanged.
    private static readonly Encoding SingleByte =
        Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    /// <summary>Format of a new file.</summary>
    public static readonly WorkspaceText Default = new(Utf8, [], false);

    /// <summary>Reads text bytes, or returns null for a binary file.</summary>
    /// <param name="complete">False when the bytes are only the start of a file and may end inside a character.</param>
    public static (WorkspaceText Format, string Content)? Decode(byte[] bytes, bool complete = true)
    {
        var (encoding, mark) = bytes switch
        {
            [0xEF, 0xBB, 0xBF, ..] => (Utf8, bytes[..3]),
            [0xFF, 0xFE, ..] => (Utf16Little, bytes[..2]),
            [0xFE, 0xFF, ..] => (Utf16Big, bytes[..2]),
            _ => (Utf8, Array.Empty<byte>())
        };

        var content = TryDecode(encoding, bytes.AsSpan(mark.Length), complete);
        if (content is null && encoding == Utf8 && !bytes.Contains((byte)0))
            (encoding, mark, content) = (SingleByte, [], SingleByte.GetString(bytes));

        if (content is null || content.Contains('\0'))
            return null;

        var lines = content.Count(c => c == '\n');
        var crlf = lines > 0 && content.Split("\r\n").Length - 1 > lines / 2;
        return (new WorkspaceText(encoding, mark, crlf), content);
    }

    /// <summary>Bytes for the given text in this format. Without the mark, they can be added to the end of a file.</summary>
    public byte[] Encode(string text, bool withMark = true)
    {
        if (Mark.Length > 0 && text.StartsWith('\uFEFF'))
            text = text[1..];
        if (Crlf)
            text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");

        try
        {
            var body = Encoding.GetBytes(text);
            return withMark ? [.. Mark, .. body] : body;
        }
        catch (EncoderFallbackException)
        {
            throw new WorkspaceException(415, Encoding == SingleByte
                ? "This file is not saved as UTF-8 and cannot store some of the new characters. Convert it to UTF-8 first."
                : "The text contains invalid characters.");
        }
    }

    /// <summary>Shortens text without cutting a character in half, which the database would refuse.</summary>
    public static string Cut(string value, int limit)
    {
        if (value.Length <= limit)
            return value;
        return value[..(limit > 0 && char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
    }

    /// <summary>Shortens text to a number of UTF-8 bytes, without cutting a character in half.</summary>
    public static string CutBytes(string value, int limit)
    {
        var used = 0;
        for (var i = 0; i < value.Length;)
        {
            var length = char.IsSurrogatePair(value, i) ? 2 : 1;
            used += System.Text.Encoding.UTF8.GetByteCount(value.AsSpan(i, length));
            if (used > limit)
                return value[..i];
            i += length;
        }
        return value;
    }

    /// <summary>Makes text safe for a database column of the given length, the ellipsis included.</summary>
    public static string Fit(string value, int limit)
    {
        value = value.Replace("\0", "");
        return value.Length <= limit ? value : Cut(value, limit - 1) + "…";
    }

    private static string? TryDecode(Encoding encoding, ReadOnlySpan<byte> bytes, bool complete)
    {
        var characters = new char[encoding.GetMaxCharCount(bytes.Length)];
        try
        {
            var count = encoding.GetDecoder().GetChars(bytes, characters, flush: complete);
            return new string(characters, 0, count);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
