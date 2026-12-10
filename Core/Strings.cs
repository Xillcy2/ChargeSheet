using System.Collections.Frozen;
using System.Text;

namespace ChargeSheet.Core;

/// <summary>
/// The sheet's words, read from <c>strings/&lt;language&gt;.txt</c> in the mod folder. English (<c>en.txt</c>) is always read first, so a translation
/// may leave keys out. A line is <c>key = text</c>; <c>#</c> starts a comment line; <c>\n</c> is a new line in the text. A placeholder is a name in
/// braces (<c>{name}</c>) filled when the text is built; an unknown one is left as it is. Entries keep data, never text, so every entry already on a
/// sheet shows in the new language after a translation is added (the game's language is fixed for the session).
/// </summary>
internal sealed class Strings
{
    readonly FrozenDictionary<string, string> _words;

    Strings(Dictionary<string, string> words) => _words = words.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The words now in use (English built in until <see cref="Load"/> runs).</summary>
    internal static volatile Strings Current = new(new Dictionary<string, string>());

    /// <summary>Keys the English file lacks, for the check program.</summary>
    internal IEnumerable<string> Keys => _words.Keys;

    /// <summary>
    /// Reads English and then the language's file (<paramref name="language"/> as the game names it: <c>en_GB</c>, <c>de_DE</c>, <c>pt_BR</c>):
    /// the full code first, then its language part (<c>de</c>). Returns the files read, for the ready line.
    /// </summary>
    internal static (Strings Words, List<string> Read, List<string> Problems) Load(string folder, string language)
    {
        var words = new Dictionary<string, string>(StringComparer.Ordinal);
        var read = new List<string>();
        var problems = new List<string>();
        string dir = Path.Combine(folder, "strings");
        foreach (string name in Files(language))
        {
            string path = Path.Combine(dir, name + ".txt");
            if (!File.Exists(path)) continue;
            try
            {
                Parse(File.ReadAllText(path, Encoding.UTF8), words, problems, name);
                read.Add(name);
            }
            catch (Exception e)
            {
                problems.Add($"{name}.txt: {e.Message}");
            }

            if (name != "en") break;   // the first translation found wins
        }

        return (new Strings(words), read, problems);
    }

    /// <summary>English, then the full code, then the language part. "en_GB" reads only English.</summary>
    internal static IEnumerable<string> Files(string language)
    {
        yield return "en";
        if (string.IsNullOrWhiteSpace(language)) yield break;
        string code = language.Trim();
        string part = code.Split('_', '-')[0];
        if (!code.Equals("en", StringComparison.OrdinalIgnoreCase) && !part.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            yield return code;
            if (!part.Equals(code, StringComparison.OrdinalIgnoreCase)) yield return part;
        }
    }

    internal static Strings FromText(string text)
    {
        var words = new Dictionary<string, string>(StringComparer.Ordinal);
        Parse(text, words, [], "text");
        return new Strings(words);
    }

    static void Parse(string text, Dictionary<string, string> into, List<string> problems, string file)
    {
        int number = 0;
        foreach (string raw in text.Split('\n'))
        {
            number++;
            string line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.TrimStart().StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                problems.Add($"{file}.txt line {number}: no 'key = text'");
                continue;
            }

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim().Replace("\\n", "\n", StringComparison.Ordinal);
            into[key] = value;
        }
    }

    /// <summary>The text of a key, or the key in brackets when no file has it (a missing word shows, it never throws).</summary>
    internal string this[string key] => _words.TryGetValue(key, out var text) ? text : "[" + key + "]";

    internal bool Has(string key) => _words.ContainsKey(key);

    /// <summary>The text of a key with its placeholders filled: <c>Fill("crime.booked", ("faction", "the Holy Nation"), ...)</c>.</summary>
    internal string Fill(string key, params (string Name, string Value)[] values) => FillText(this[key], values);

    internal static string FillText(string text, params (string Name, string Value)[] values)
    {
        if (values.Length == 0 || text.IndexOf('{') < 0) return text;
        var b = new StringBuilder(text.Length + 32);
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('{', i);
            if (open < 0) { b.Append(text, i, text.Length - i); break; }
            int close = text.IndexOf('}', open + 1);
            if (close < 0) { b.Append(text, i, text.Length - i); break; }
            b.Append(text, i, open - i);
            string name = text.Substring(open + 1, close - open - 1);
            string? value = null;
            foreach (var (n, v) in values)
                if (n == name) { value = v; break; }
            b.Append(value ?? text.Substring(open, close - open + 1));
            i = close + 1;
        }

        return b.ToString();
    }
}
