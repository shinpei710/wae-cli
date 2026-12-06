using System.Security.Cryptography;
using System.Text;

namespace MapEditorCli;

internal sealed record IniEntry(string Section, string Key, string Value, int Line);

/// <summary>Keeps the original text for unchanged records, including opaque map packs.</summary>
internal sealed class IniDocument
{
    private sealed class Line(string text, string ending, int number)
    {
        public string Text = text;
        public readonly string Ending = ending;
        public readonly int Number = number;
        public bool Removed;
    }

    private sealed class Block(string name)
    {
        public readonly string Name = name;
        public readonly List<Line> Lines = [];
        public readonly Dictionary<string, List<Line>> Keys = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly List<Block> blocks = [];
    private readonly Dictionary<string, List<Block>> sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Encoding encoding;
    private readonly byte[] preamble;
    private readonly string newline;

    private IniDocument(string text, Encoding encoding, byte[] preamble)
    {
        this.encoding = encoding;
        this.preamble = preamble;
        int firstBreak = text.AsSpan().IndexOfAny('\r', '\n');
        newline = firstBreak < 0 ? "\r\n" : ReadLineEnding(text, firstBreak);

        var block = new Block(string.Empty);
        blocks.Add(block);

        int number = 0;
        int start = 0;
        while (start < text.Length)
        {
            int relativeEnd = text.AsSpan(start).IndexOfAny('\r', '\n');
            int end = relativeEnd < 0 ? text.Length : start + relativeEnd;
            string ending = ReadLineEnding(text, end);
            var line = new Line(text[start..end], ending, ++number);
            var content = WithoutComment(line.Text).Trim();

            if (content.Length >= 3 && content[0] == '[' && content[^1] == ']')
            {
                block = AddBlock(content[1..^1].Trim().ToString());
            }
            else if (block.Name.Length > 0 && TryValueSpan(line.Text, out string key, out _, out _))
            {
                Index(block, key, line);
            }

            block.Lines.Add(line);
            start = end + ending.Length;
        }
    }

    public static IniDocument FromBytes(byte[] bytes, string? name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var (bom, length) = DetectBom(bytes);
        var contents = bytes.AsSpan(length);
        Encoding encoding;

        if (name is not null)
        {
            try
            {
                encoding = Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            }
            catch (ArgumentException)
            {
                throw new CliException("invalid_encoding", $"Unknown encoding '{name}'.");
            }

            if (bom is not null && bom.CodePage != encoding.CodePage)
                throw new CliException("invalid_encoding", "The requested encoding conflicts with the file's byte-order mark.");
        }
        else if (bom is not null)
        {
            encoding = bom;
        }
        else
        {
            encoding = new UTF8Encoding(false, true);
            try
            {
                encoding.GetCharCount(contents);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            }
        }

        try
        {
            string text = encoding.GetString(contents);
            if (text.Contains('\0') || !contents.SequenceEqual(encoding.GetBytes(text)))
                throw new CliException("invalid_encoding", "The file cannot be losslessly read with this encoding.");

            return new IniDocument(text, encoding, bytes[..length]);
        }
        catch (DecoderFallbackException)
        {
            throw new CliException("invalid_encoding", $"The file cannot be decoded as {encoding.WebName}.");
        }
    }

    private static (Encoding? Encoding, int Length) DetectBom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }))
            return (new UTF32Encoding(false, true, true), 4);
        if (bytes.StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
            return (new UTF32Encoding(true, true, true), 4);
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return (new UTF8Encoding(true, true), 3);
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE }))
            return (new UnicodeEncoding(false, true, true), 2);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF }))
            return (new UnicodeEncoding(true, true, true), 2);

        return (null, 0);
    }

    public string EncodingName => encoding.WebName;
    public IEnumerable<string> SectionNames => sections.Keys;
    public bool HasSection(string section) => sections.ContainsKey(section);
    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public IEnumerable<IniEntry> Entries(string section)
    {
        if (!sections.TryGetValue(section, out var matching))
            yield break;

        foreach (var block in matching)
        {
            foreach (var line in block.Lines)
            {
                if (!line.Removed && TryValueSpan(line.Text, out string key, out int start, out int end))
                    yield return new IniEntry(block.Name, key, line.Text[start..end], line.Number);
            }
        }
    }

    public string? Get(string section, string key)
    {
        var line = Find(section, key, forEdit: false);
        return line is null ? null : Value(line);
    }

    public string? Edit(string section, string key, string? value)
    {
        var line = Find(section, key, forEdit: true);
        if (line is not null)
        {
            TryValueSpan(line.Text, out _, out int start, out int end);
            string before = line.Text[start..end];

            if (value is null)
                line.Removed = true;
            else if (value != before)
                line.Text = line.Text[..start] + value + line.Text[end..];

            return before;
        }

        if (value is not null)
        {
            if (!sections.TryGetValue(section, out var matching))
            {
                var block = AddBlock(section);
                block.Lines.Add(new Line(string.Empty, newline, 0));
                block.Lines.Add(new Line($"[{section}]", newline, 0));
                matching = sections[section];
            }

            if (matching.Count != 1)
                throw new CliException("ambiguous_entry", $"Cannot insert into duplicate section [{section}].");

            var next = new Line($"{key}={value}", newline, 0);
            matching[0].Lines.Add(next);
            Index(matching[0], key, next);
        }

        return null;
    }

    public byte[] ToBytes()
    {
        var text = new StringBuilder();
        Line? prior = null;
        foreach (var line in blocks.SelectMany(block => block.Lines).Where(line => !line.Removed))
        {
            if (prior is not null)
                text.Append(prior.Ending.Length == 0 ? newline : prior.Ending);

            text.Append(line.Text);
            prior = line;
        }

        if (prior is not null)
            text.Append(prior.Ending);

        try
        {
            byte[] contents = encoding.GetBytes(text.ToString());
            return [.. preamble, .. contents];
        }
        catch (EncoderFallbackException)
        {
            throw new CliException("unrepresentable_text", $"A patch value cannot be encoded as {EncodingName}. Select the map's encoding with --encoding.");
        }
    }

    private Line? Find(string section, string key, bool forEdit)
    {
        if (!sections.TryGetValue(section, out var matching))
            return null;

        Line? result = null;
        foreach (var block in matching)
        {
            if (!block.Keys.TryGetValue(key, out var lines))
                continue;

            foreach (var line in lines)
            {
                if (line.Removed)
                    continue;
                if (result is not null && forEdit)
                    throw new CliException("ambiguous_entry", $"[{section}] {key} has duplicate definitions.");

                result = line;
            }
        }

        return result;
    }

    private Block AddBlock(string name)
    {
        var block = new Block(name);
        blocks.Add(block);
        if (!sections.TryGetValue(name, out var matching))
        {
            matching = [];
            sections.Add(name, matching);
        }

        matching.Add(block);
        return block;
    }

    private static void Index(Block block, string key, Line line)
    {
        if (!block.Keys.TryGetValue(key, out var index))
        {
            index = [];
            block.Keys.Add(key, index);
        }

        index.Add(line);
    }

    private static string Value(Line line)
    {
        TryValueSpan(line.Text, out _, out int start, out int end);
        return line.Text[start..end];
    }

    private static bool TryValueSpan(string text, out string key, out int start, out int end)
    {
        var content = WithoutComment(text);
        int equals = content.IndexOf('=');
        key = equals < 0 ? string.Empty : content[..equals].Trim().ToString();
        start = equals + 1;
        end = content.Length;
        if (key.Length == 0)
            return false;

        while (start < end && char.IsWhiteSpace(text[start]))
            start++;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;

        return true;
    }

    private static ReadOnlySpan<char> WithoutComment(string text)
    {
        int comment = text.IndexOf(';');

        return comment < 0 ? text.AsSpan() : text.AsSpan(0, comment);
    }

    private static string ReadLineEnding(string text, int end)
    {
        if (end == text.Length)
            return string.Empty;
        if (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n')
            return "\r\n";

        return text[end].ToString();
    }
}
