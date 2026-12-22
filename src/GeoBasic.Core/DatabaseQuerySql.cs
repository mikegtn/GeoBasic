using System.Text;

namespace GeoBasic.Core;

/// <summary>Shared SQL fragments for portable, identifier-quoted read queries.</summary>
internal static class DatabaseQuerySql
{
    internal static string Projection(DatabaseQuery query, Func<string, string> quote)
    {
        if (query.Projections.Count == 0)
        {
            if (query.Joins.Count > 0)
                throw new InvalidOperationException("Select on a joined query requires an explicit projection.");
            return "*";
        }

        return string.Join(", ", query.Projections.Select(projection =>
        {
            string column = Column(query, projection.Column, quote);
            return projection.OutputAlias is null ? column : column + " AS " + quote(projection.OutputAlias);
        }));
    }

    internal static string From(DatabaseQuery query, Func<string, string> quote)
    {
        var sql = new StringBuilder(quote(query.Table));
        if (query.BaseAlias is not null)
            sql.Append(" AS ").Append(quote(query.BaseAlias));

        foreach (var join in query.Joins)
        {
            sql.Append(join.Kind == DatabaseJoinKind.Inner ? " INNER JOIN " : " LEFT JOIN ");
            sql.Append(quote(join.Table)).Append(" AS ").Append(quote(join.Alias));
            sql.Append(" ON ").Append(Column(query, join.LeftColumn, quote));
            sql.Append(" = ").Append(Column(query, join.RightColumn, quote));
        }
        return sql.ToString();
    }

    internal static string Column(DatabaseQuery query, string column, Func<string, string> quote)
    {
        var reference = query.Reference(column);
        return reference.Alias is null ? quote(reference.Name) : quote(reference.Alias) + "." + quote(reference.Name);
    }
}
