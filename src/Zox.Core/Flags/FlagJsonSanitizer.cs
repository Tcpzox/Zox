using System.Globalization;
using System.Text;

namespace Zox.Core.Flags;

/// <summary>
/// Repairs the JSON people actually paste into a flag manager.
///
/// Flag lists circulate as half-JSON: missing braces, a trailing comma before
/// the closing brace, python single quotes, bare keys, True/False/None, and
/// // comments from whatever config file the list was copied out of. Every
/// one of those fails a strict parser, and <see cref="FlagsImporter"/> used to
/// answer all of them with "0 flags", which reads as "your list is junk".
///
/// <see cref="Sanitize"/> fixes exactly those issues and reports each one, so
/// the UI can say "added the missing { }" instead of failing silently. It
/// never invents flags: if the text still will not parse after repair, the
/// caller gets nothing, same as before.
///
/// The scanner is string-aware on purpose. A regex like `,\s*}` is correct on
/// hand-written lists and silently corrupts an FString value that happens to
/// contain `,"}` — one pass that tracks string state does not have that bug.
/// </summary>
public static class FlagJsonSanitizer
{
    /// <summary>The repaired text plus a human-readable line for each fix applied.</summary>
    public sealed record Repair(string Text, IReadOnlyList<string> Fixes)
    {
        public bool Changed => Fixes.Count > 0;

        public static readonly Repair Untouched = new("", Array.Empty<string>());
    }

    /// <summary>Keys of metadata blocks that must never be read as flags when a
    /// table ships them next to the real list (imtheo's dump, our own cache).</summary>
    internal static readonly string[] ContainerKeys = ["fflags", "flags", "offsets"];

    public static Repair Sanitize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return Repair.Untouched;

        var fixes = new List<string>();
        string text = input.Trim();

        if (text.StartsWith('\uFEFF'))
        {
            text = text.TrimStart('\uFEFF').TrimStart();
            fixes.Add("removed a byte-order mark");
        }

        // Pass 1: comments out (string-aware, so "//" inside a value survives).
        text = StripComments(text, fixes);

        // Pass 2: python's "=" separator, only when the text has no ":" at all.
        // This runs BEFORE bare-key quoting on purpose: the quoting pass only
        // quotes a name it can see followed by ':', so `FFlagFoo = true` (a
        // python-style line with no braces and no colon) must first become
        // `FFlagFoo : true` or the key would survive bare and unparseable.
        if (text.Contains('=') && !ContainsOutsideStrings(text, ':'))
        {
            text = ReplaceOutsideStrings(text, '=', ':');
            fixes.Add("replaced = with :");
        }

        // Pass 3: quotes, bare keys, python literals, trailing commas.
        text = Normalize(text, fixes);

        // Pass 4: wrap and balance. Only wrap text that actually looks like
        // name/value pairs — wrapping "42" or "not json at all" would report a
        // fix we did not make, and prose can never become flags either way.
        string t = text.TrimStart();
        if (t.Length > 0 && t[0] is not ('{' or '[')
            && ContainsOutsideStrings(text, ':'))
        {
            text = text.TrimEnd().TrimEnd(',');
            text = "{\n" + text + "\n}";
            fixes.Add("wrapped the list in { }");
        }

        text = Balance(text, fixes);
        return new Repair(text, fixes);
    }

    // ------------------------------------------------------------- pass 1

    /// <summary>Remove // and /* */ comments without touching string contents.</summary>
    private static string StripComments(string text, List<string> fixes)
    {
        var sb = new StringBuilder(text.Length);
        bool changed = false;
        int i = 0;
        bool inString = false;
        char quote = '"';
        bool escaped = false;

        while (i < text.Length)
        {
            char c = text[i];

            if (inString)
            {
                sb.Append(c);
                if (escaped) { escaped = false; }
                else if (c == '\\') { escaped = true; }
                else if (c == quote) { inString = false; }
                i++;
                continue;
            }

            if (c is '"' or '\'')
            {
                inString = true;
                quote = c;
                sb.Append(c);
                i++;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                changed = true;
                while (i < text.Length && text[i] != '\n') i++;   // keep the newline
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                changed = true;
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(i + 2, text.Length);
                continue;
            }

            sb.Append(c);
            i++;
        }

        if (changed)
            fixes.Add("removed comments");
        return sb.ToString();
    }

    // ------------------------------------------------------------- pass 2

    /// <summary>
    /// One string-aware pass that: converts single-quoted strings, quotes bare
    /// keys, lowercases python's True/False/None, drops trailing commas.
    /// </summary>
    private static string Normalize(string text, List<string> fixes)
    {
        var sb = new StringBuilder(text.Length + 16);
        bool sawSingleQuotes = false, sawBareKey = false, sawPythonWord = false,
             sawTrailingComma = false;

        int i = 0;
        bool inString = false;
        bool inSingle = false;      // the current string was single-quoted
        bool escaped = false;
        char lastSignificant = '\0';

        while (i < text.Length)
        {
            char c = text[i];

            if (inString)
            {
                if (inSingle)
                {
                    if (escaped) { escaped = false; sb.Append(c); i++; continue; }
                    if (c == '\\') { escaped = true; sb.Append(c); i++; continue; }
                    if (c == '\'') { inString = false; sb.Append('"'); i++; continue; }
                    if (c == '"') { sb.Append('\\').Append('"'); i++; continue; }
                    sb.Append(c);
                    i++;
                    continue;
                }

                sb.Append(c);
                if (escaped) { escaped = false; }
                else if (c == '\\') { escaped = true; }
                else if (c == '"') { inString = false; }
                i++;
                continue;
            }

            if (c == '\'')
            {
                inString = true;
                inSingle = true;
                sawSingleQuotes = true;
                sb.Append('"');
                lastSignificant = '"';
                i++;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                inSingle = false;
                sb.Append(c);
                lastSignificant = c;
                i++;
                continue;
            }

            // trailing comma: ',' whose next significant char closes a container
            if (c == ',')
            {
                int j = i + 1;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                if (j < text.Length && text[j] is '}' or ']')
                {
                    sawTrailingComma = true;
                    i++;                       // drop the comma, keep going
                    continue;
                }
                if (j >= text.Length)
                {
                    // a comma at the very end: harmless once wrapped, but drop it
                    // so the wrapped form does not need a second repair pass
                    sawTrailingComma = true;
                    i++;
                    continue;
                }
                sb.Append(c);
                lastSignificant = c;
                i++;
                continue;
            }

            // a key position: start of text, right after '{' or ',' — quote bare
            // identifiers. Start-of-text matters because wrapping happens later:
            // `FFlagFoo: "true"` has its key in key position before any brace exists.
            if ((lastSignificant is '{' or ',' or '\0')
                && (char.IsLetter(c) || c is '_' or '$'))
            {
                int start = i;
                int j = i;
                while (j < text.Length &&
                       (char.IsLetterOrDigit(text[j]) || text[j] is '_' or '$' or '-' or '.'))
                    j++;
                int k = j;
                while (k < text.Length && char.IsWhiteSpace(text[k])) k++;
                if (k < text.Length && text[k] == ':')
                {
                    sb.Append('"').Append(text[start..j]).Append('"');
                    sawBareKey = true;
                    lastSignificant = '"';
                    i = j;
                    continue;
                }
                // not a key — fall through to the bare-word handling below
            }

            // bare word value: python literals and friends
            if (char.IsLetter(c))
            {
                int j = i;
                while (j < text.Length && char.IsLetterOrDigit(text[j])) j++;
                string word = text[i..j];
                string? mapped = word.ToLowerInvariant() switch
                {
                    "true" => "true",
                    "false" => "false",
                    "none" or "null" => "null",
                    _ => null,
                };
                if (mapped is not null)
                {
                    sb.Append(mapped);
                    if (mapped != word)
                        sawPythonWord = true;
                    lastSignificant = mapped[^1];
                    i = j;
                    continue;
                }
                // any other bare word sitting in a value position is a string
                bool valuePosition = lastSignificant is ':' or '[' or ',';
                if (valuePosition)
                {
                    sb.Append('"').Append(word).Append('"');
                    sawBareKey = true;         // same class of fix: quoted a bare token
                    lastSignificant = '"';
                    i = j;
                    continue;
                }
            }

            sb.Append(c);
            if (!char.IsWhiteSpace(c))
                lastSignificant = c;
            i++;
        }

        if (sawSingleQuotes) fixes.Add("converted single quotes to double quotes");
        if (sawBareKey) fixes.Add("quoted bare names");
        if (sawPythonWord) fixes.Add("converted python true/false/none");
        if (sawTrailingComma) fixes.Add("removed a trailing comma");

        return sb.ToString();
    }

    // ------------------------------------------------------------- pass 4

    /// <summary>Append the closing braces/brackets the text is missing.</summary>
    private static string Balance(string text, List<string> fixes)
    {
        var stack = new Stack<char>();
        bool inString = false;
        bool escaped = false;

        foreach (char c in text)
        {
            if (inString)
            {
                if (escaped) { escaped = false; }
                else if (c == '\\') { escaped = true; }
                else if (c == '"') { inString = false; }
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '{' || c == '[') stack.Push(c);
            else if (c is '}' or ']' && stack.Count > 0
                     && (c == '}' ? stack.Peek() == '{' : stack.Peek() == '['))
                stack.Pop();
        }

        if (stack.Count == 0)
            return text;

        int missing = stack.Count;
        var close = new StringBuilder();
        while (stack.Count > 0)
            close.Append(stack.Pop() == '{' ? '}' : ']');
        fixes.Add(missing == 1
            ? "closed 1 unclosed brace"
            : $"closed {missing} unclosed braces");
        return text.TrimEnd() + close;
    }

    // ------------------------------------------------------------- helpers

    private static bool ContainsOutsideStrings(string text, char target)
    {
        bool inString = false;
        bool escaped = false;
        foreach (char c in text)
        {
            if (inString)
            {
                if (escaped) { escaped = false; }
                else if (c == '\\') { escaped = true; }
                else if (c == '"') { inString = false; }
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == target) return true;
        }
        return false;
    }

    private static string ReplaceOutsideStrings(string text, char from, char to)
    {
        var sb = new StringBuilder(text.Length);
        bool inString = false;
        bool escaped = false;
        foreach (char c in text)
        {
            if (inString)
            {
                sb.Append(c);
                if (escaped) { escaped = false; }
                else if (c == '\\') { escaped = true; }
                else if (c == '"') { inString = false; }
                continue;
            }
            if (c == '"') { inString = true; sb.Append(c); continue; }
            sb.Append(c == from ? to : c);
        }
        return sb.ToString();
    }

    /// <summary>Parse "20:12 29/09/2026" (imtheo) or ISO-8601 from a stamp string.</summary>
    internal static bool TryParseStamp(string? value, out DateTimeOffset parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string s = value.Trim();
        string[] formats =
        [
            "HH:mm dd/MM/yyyy", "dd/MM/yyyy HH:mm", "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd",
            "dd/MM/yyyy", "MM/dd/yyyy",
        ];
        if (DateTimeOffset.TryParseExact(s, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out parsed))
            return true;

        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out parsed);
    }
}
