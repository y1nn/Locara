using System.Text;

namespace Locara.Core;

/// <summary>Loose Source localization catalogs in Valve KeyValues 1 syntax.</summary>
public sealed class SourceKeyValuesFormat : IFormatHandler
{
    public static SourceKeyValuesFormat Instance { get; } = new();
    public string Name => "source-kv1";

    public bool Supports(string path)
    {
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || XUnityTranslationFormat.Instance.Supports(path)) return false;
        path = LocaleClassifier.StripContainerPrefix(path);
        int slash = path.LastIndexOf('/');
        if (slash < 0 || !Path.GetFileName(path[..slash]).Equals("resource", StringComparison.OrdinalIgnoreCase))
            return false;
        string stem = Path.GetFileNameWithoutExtension(path);
        int separator = stem.LastIndexOf('_');
        return separator > 0 && LocaleClassifier.IsKnownLocaleToken(stem[(separator + 1)..]);
    }

    internal static bool HasCatalogRoot(string path)
    {
        try
        {
            Identity.RequireNoLinks(path);
            using var stream = File.OpenRead(path);
            using var reader = new StreamReader(stream);
            char[] prefix = new char[4096];
            int length = reader.ReadBlock(prefix);
            var parser = new CatalogParser(new string(prefix, 0, length));
            return parser.TryReadLangRoot();
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<TextSlot> Extract(byte[] bytes)
    {
        var (text, _, _) = TextEncodingHelper.DecodeText(bytes);
        return new CatalogParser(text).Parse().Where(entry => !string.IsNullOrWhiteSpace(entry.Value.Text))
            .Select(entry => new TextSlot(entry.Locator, entry.Value.Text, entry.Key)).ToArray();
    }

    public byte[] Apply(byte[] bytes, IReadOnlyDictionary<string, string> translations)
    {
        var (text, encoding, preamble) = TextEncodingHelper.DecodeText(bytes);
        var entries = new CatalogParser(text).Parse();
        StringBuilder? output = null;
        int previous = 0;
        foreach (var entry in entries)
        {
            var value = entry.Value;
            if (string.IsNullOrWhiteSpace(value.Text) ||
                !translations.TryGetValue(entry.Locator, out string? target) || target == value.Text)
                continue;
            if (target.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                throw new InvalidDataException("A Valve catalog translation contains an unsupported control character.");
            if (Tokens.Validate(value.Text, target, "source").Length != 0)
                throw new InvalidDataException("A Valve catalog translation changed its placeholders.");
            output ??= new StringBuilder(text.Length);
            output.Append(text.AsSpan(previous, value.Start - previous)).Append('"');
            foreach (char c in target)
            {
                string? escaped = c switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    _ => null
                };
                if (escaped == null) output.Append(c);
                else output.Append(escaped);
            }
            output.Append('"');
            previous = value.End;
        }
        if (output == null) return bytes;
        output.Append(text.AsSpan(previous));
        return TextEncodingHelper.EncodeText(output.ToString(), encoding, preamble);
    }

    private enum Kind { End, Word, Open, Close, Condition, Directive }
    private readonly record struct Lexeme(Kind Kind, int Start, int End, string Text);
    private sealed record Entry(string Locator, string Key, Lexeme Value);

    private sealed class CatalogParser(string text)
    {
        private int position;

        public bool TryReadLangRoot()
        {
            var root = Read();
            while (root.Kind == Kind.Directive)
            {
                if (!root.Text.Equals("#base", StringComparison.OrdinalIgnoreCase)
                    && !root.Text.Equals("#include", StringComparison.OrdinalIgnoreCase))
                    return false;
                ExpectWord(Read());
                root = Read();
            }
            return root.Kind == Kind.Word && root.Text.Equals("lang", StringComparison.OrdinalIgnoreCase)
                && Read().Kind == Kind.Open;
        }

        public List<Entry> Parse()
        {
            if (text.Contains('\0') || !TryReadLangRoot()) throw Malformed();
            List<Entry>? entries = null;
            var field = Read();
            while (field.Kind != Kind.Close)
            {
                string key = ExpectWord(field);
                var value = Read();
                if (key.Equals("Tokens", StringComparison.OrdinalIgnoreCase))
                {
                    if (entries != null || value.Kind != Kind.Open) throw Malformed();
                    entries = ReadTokens();
                }
                else if (value.Kind == Kind.Open)
                    SkipObject();
                else
                    ExpectWord(value);
                field = Read();
                if (field.Kind == Kind.Condition) field = Read();
            }
            if (entries == null || Read().Kind != Kind.End) throw Malformed();
            return entries;
        }

        private List<Entry> ReadTokens()
        {
            var entries = new List<Entry>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var key = Read();
            while (key.Kind != Kind.Close)
            {
                string name = ExpectWord(key);
                if (name.Length == 0 || !keys.Add(name))
                    throw new InvalidDataException("A Valve localization catalog contains a blank or duplicate token name.");
                var value = Read();
                ExpectWord(value);
                entries.Add(new("key:" + name, name, value));
                key = Read();
                if (key.Kind == Kind.Condition) key = Read();
            }
            return entries;
        }

        private void SkipObject()
        {
            int depth = 1;
            while (depth > 0)
            {
                switch (Read().Kind)
                {
                    case Kind.Open: depth++; break;
                    case Kind.Close: depth--; break;
                    case Kind.Word:
                    case Kind.Condition: break;
                    default: throw Malformed();
                }
            }
        }

        private Lexeme Read()
        {
            SkipTrivia();
            int start = position;
            if (position == text.Length) return new(Kind.End, start, start, "");
            char c = text[position++];
            if (c == '{' || c == '}') return new(c == '{' ? Kind.Open : Kind.Close, start, position, "");
            if (c == '[')
            {
                int end = text.IndexOf(']', position);
                if (end < 0 || text.AsSpan(position, end - position).IndexOfAny('\r', '\n', '[') >= 0)
                    throw Malformed();
                position = end + 1;
                return new(Kind.Condition, start, position, "");
            }
            if (c == '"')
            {
                var value = new StringBuilder();
                while (position < text.Length)
                {
                    c = text[position++];
                    if (c == '"') return new(Kind.Word, start, position, value.ToString());
                    if (c == '\\' && position < text.Length)
                    {
                        char escape = text[position];
                        char decoded = escape switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            '"' or '\\' => escape,
                            _ => '\0'
                        };
                        if (decoded != '\0')
                        {
                            c = decoded;
                            position++;
                        }
                    }
                    value.Append(c);
                }
                throw Malformed();
            }
            while (position < text.Length && !char.IsWhiteSpace(text[position])
                && text[position] is not ('{' or '}' or '"' or '['))
                position++;
            return new(c == '#' ? Kind.Directive : Kind.Word, start, position, text[start..position]);
        }

        private void SkipTrivia()
        {
            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position]))
                {
                    position++;
                    continue;
                }
                if (text.AsSpan(position).StartsWith("//", StringComparison.Ordinal))
                {
                    while (position < text.Length && text[position] is not ('\n' or '\r')) position++;
                    continue;
                }
                break;
            }
        }

        private static string ExpectWord(Lexeme token) => token.Kind == Kind.Word ? token.Text : throw Malformed();
        private static InvalidDataException Malformed() => new("Malformed Valve KeyValues localization catalog.");
    }
}
