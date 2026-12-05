namespace LazyTsql.Core.Syntax;

public enum SqlTokenKind : byte
{
    Plain,
    Keyword,
    String,
    Comment,
    Number,
    Variable,
}

/// <summary>
/// Lexical classification for syntax highlighting. It does not parse; it only tracks the state that spans lines
/// (nested block comments, strings, bracketed and quoted identifiers, Postgres dollar-quoted bodies) so every
/// character gets a kind. Without a dialect it classifies T-SQL.
/// </summary>
public static class SqlTokenizer
{
    /// <summary>The SQL Server keywords and type names; other providers carry their own on <see cref="SqlDialect"/>.</summary>
    public static IReadOnlyCollection<string> KeywordNames => SqlDialect.SqlServer.ReservedWords;

    public static bool IsKeyword(string word) => SqlDialect.SqlServer.IsReservedWord(word);

    private enum State
    {
        Code,
        BlockComment,
        String,
        Bracketed,
        Quoted,
        DollarString,
    }

    /// <summary>Classifies each line of a SQL Server script.</summary>
    public static SqlTokenKind[][] Classify(IReadOnlyList<string> lines) => Classify(lines, SqlDialect.SqlServer);

    /// <summary>
    /// Classifies each line of a script written for <paramref name="dialect"/>. Postgres reads <c>"..."</c> as a quoted
    /// identifier, has no <c>[bracketed]</c> names, and reads <c>$$...$$</c> and <c>$tag$...$tag$</c> as one string.
    /// </summary>
    public static SqlTokenKind[][] Classify(IReadOnlyList<string> lines, SqlDialect dialect)
    {
        var postgres = dialect.Provider == DatabaseProvider.Postgres;
        var keywords = dialect.ReservedWords;
        var result = new SqlTokenKind[lines.Count][];
        var state = State.Code;
        var commentDepth = 0;
        var dollarTag = string.Empty;

        for (var row = 0; row < lines.Count; row++)
        {
            var line = lines[row];
            var kinds = result[row] = new SqlTokenKind[line.Length];
            var i = 0;
            while (i < line.Length)
            {
                var c = line[i];
                switch (state)
                {
                    case State.BlockComment:
                        var close = At(line, i, "*/");
                        var open = !close && At(line, i, "/*");
                        var width = close || open ? 2 : 1;
                        Fill(kinds, i, i + width, SqlTokenKind.Comment);
                        i += width;
                        if (open) commentDepth++;
                        else if (close && --commentDepth == 0) state = State.Code;
                        continue;
                    case State.String:
                        kinds[i] = SqlTokenKind.String;
                        i = CloseQuoted(line, i, '\'', ref state, kinds, SqlTokenKind.String);
                        continue;
                    case State.Bracketed:
                        i = CloseQuoted(line, i, ']', ref state, kinds, SqlTokenKind.Plain);
                        continue;
                    case State.Quoted:
                        i = CloseQuoted(line, i, '"', ref state, kinds, SqlTokenKind.Plain);
                        continue;
                    case State.DollarString:
                        var closing = line.IndexOf(dollarTag, i, StringComparison.Ordinal);
                        var stop = closing < 0 ? line.Length : closing + dollarTag.Length;
                        Fill(kinds, i, stop, SqlTokenKind.String);
                        i = stop;
                        if (closing >= 0) state = State.Code;
                        continue;
                }

                var previous = i > 0 ? line[i - 1] : ' ';
                if (At(line, i, "--"))
                {
                    Fill(kinds, i, line.Length, SqlTokenKind.Comment);
                    i = line.Length;
                }
                else if (At(line, i, "/*"))
                {
                    Fill(kinds, i, i + 2, SqlTokenKind.Comment);
                    i += 2;
                    state = State.BlockComment;
                    commentDepth = 1;
                }
                else if (c == '\'' || (c is 'N' or 'n' && At(line, i + 1, "'") && !IsWordPart(previous)))
                {
                    var start = c == '\'' ? 1 : 2;
                    Fill(kinds, i, i + start, SqlTokenKind.String);
                    i += start;
                    state = State.String;
                }
                else if (c == '"' || (c == '[' && !postgres))
                {
                    i++;
                    state = c == '[' ? State.Bracketed : State.Quoted;
                }
                else if (postgres && c == '$' && DollarQuote.TryRead(line, i, out var tag))
                {
                    Fill(kinds, i, i + tag.Length, SqlTokenKind.String);
                    i += tag.Length;
                    state = State.DollarString;
                    dollarTag = tag;
                }
                else if (c == '@')
                {
                    var end = WordEnd(line, i + 1);
                    Fill(kinds, i, end, SqlTokenKind.Variable);
                    i = end;
                }
                else if (char.IsAsciiDigit(c) && !IsWordPart(previous))
                {
                    var end = i;
                    while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '.')) end++;
                    Fill(kinds, i, end, SqlTokenKind.Number);
                    i = end;
                }
                else if (IsWordPart(c))
                {
                    var end = WordEnd(line, i);
                    // After a dot the word is a member (t.date), never a keyword.
                    if (previous != '.' && keywords.Contains(line[i..end])) Fill(kinds, i, end, SqlTokenKind.Keyword);
                    i = end;
                }
                else
                {
                    i++;
                }
            }
        }

        return result;
    }

    /// <summary>Advances inside a quoted run; a doubled delimiter is an escape, a single one ends the run.</summary>
    private static int CloseQuoted(string line, int i, char delimiter, ref State state, SqlTokenKind[] kinds, SqlTokenKind kind)
    {
        if (line[i] != delimiter) return i + 1;
        if (At(line, i + 1, delimiter.ToString()))
        {
            kinds[i + 1] = kind;
            return i + 2;
        }

        state = State.Code;
        return i + 1;
    }

    private static int WordEnd(string line, int start)
    {
        var end = start;
        while (end < line.Length && (IsWordPart(line[end]) || line[end] is '@' or '$')) end++;
        return end;
    }

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '#';

    private static bool At(string line, int index, string value) =>
        index >= 0 && index + value.Length <= line.Length && string.CompareOrdinal(line, index, value, 0, value.Length) == 0;

    private static void Fill(SqlTokenKind[] kinds, int start, int end, SqlTokenKind kind) =>
        kinds.AsSpan(start, end - start).Fill(kind);
}
