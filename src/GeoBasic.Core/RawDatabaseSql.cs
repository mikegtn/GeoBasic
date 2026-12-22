namespace GeoBasic.Core;

internal static class RawDatabaseSql
{
    private static readonly HashSet<string> StatementKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WITH", "INSERT", "UPDATE", "DELETE", "MERGE", "CREATE", "ALTER", "DROP", "TRUNCATE", "SHOW", "DESCRIBE", "EXPLAIN"
    };

    private static readonly HashSet<string> TransactionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT", "TRANSACTION", "TRAN", "AUTOCOMMIT", "EXEC", "EXECUTE", "CALL",
        "USE", "IMPLICIT_TRANSACTIONS", "XACT_ABORT", "NOCOUNT", "ROWCOUNT", "FOREIGN_KEY_CHECKS", "UNIQUE_CHECKS"
    };

    internal static void Validate(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        bool first = true;
        bool terminated = false;
        for (int i = 0; i < sql.Length;)
        {
            char character = sql[i];
            if (char.IsWhiteSpace(character)) { i++; continue; }
            if (sql.AsSpan(i).StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 2 < sql.Length && !char.IsWhiteSpace(sql[i + 2]))
                    throw new InvalidOperationException("SQL line comments require whitespace after --.");
                while (i < sql.Length && sql[i] is not ('\r' or '\n')) i++;
                continue;
            }
            if (sql.AsSpan(i).StartsWith("/*", StringComparison.Ordinal))
            {
                if ((i + 2 < sql.Length && sql[i + 2] is '!' or '+') ||
                    sql.AsSpan(i).StartsWith("/*M!", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Executable SQL comments are unavailable.");
                int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0 || sql.AsSpan(i + 2, end - i - 2).Contains("/*", StringComparison.Ordinal))
                    throw new InvalidOperationException("SQL comments must be closed and cannot be nested.");
                i = end + 2;
                continue;
            }
            if (terminated)
                throw new InvalidOperationException("Raw SQL accepts a single statement.");
            if (character == ';') { terminated = true; i++; continue; }
            if (char.IsLetter(character) || character == '_')
            {
                int start = i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                string word = sql[start..i];
                if ((first && !StatementKinds.Contains(word)) || TransactionWords.Contains(word))
                    throw new InvalidOperationException("Raw SQL accepts schema and data statements without transaction or session control.");
                first = false;
                continue;
            }
            if (first)
                throw new InvalidOperationException("Raw SQL requires a recognised schema or data statement.");
            if (character is '\'' or '"' or '`' or '[')
            {
                i = SkipQuoted(sql, i, character == '[' ? ']' : character);
                continue;
            }
            if (character == '@')
            {
                bool serverVariable = i + 1 < sql.Length && sql[i + 1] == '@';
                i += serverVariable ? 2 : 1;
                int start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || serverVariable && sql[i] == '.')) i++;
                if (i == start || !(char.IsLetter(sql[start]) || sql[start] == '_'))
                    throw new InvalidOperationException("Raw SQL requires named @parameters.");
                continue;
            }
            if (character is '$' or '#')
                throw new InvalidOperationException("Use named @parameters and standard SQL comments and quoting.");
            i++;
        }
        if (first)
            throw new InvalidOperationException("Raw SQL requires a statement.");
    }

    private static int SkipQuoted(string sql, int index, char closing)
    {
        for (int i = index + 1; i < sql.Length; i++)
        {
            if (sql[i] == '\\')
                throw new InvalidOperationException("Use a named SQL parameter for backslash-containing values.");
            if (sql[i] != closing) continue;
            if (i + 1 < sql.Length && sql[i + 1] == closing) { i++; continue; }
            return i + 1;
        }
        throw new InvalidOperationException("SQL quoted values and identifiers must be closed.");
    }

    internal static string ParameterName(string name)
    {
        string bare = name.StartsWith('@') ? name[1..] : name;
        if (bare.Length == 0 || !(char.IsLetter(bare[0]) || bare[0] == '_') ||
            bare.Any(character => !char.IsLetterOrDigit(character) && character != '_'))
            throw new InvalidOperationException("Raw SQL requires named @parameters.");
        return "@" + bare;
    }
}
