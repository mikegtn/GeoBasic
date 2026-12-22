using GeoBasic.Core;

internal static class DatabaseExpressionModelTests
{
    internal static void Run()
    {
        var platform = DatabaseExpression.Column("platforms");
        var filter = platform.Compare(">=", new DatabaseValue(2L)).And(platform.IsNotNull());
        var original = new DatabaseQuery("stations");
        var filtered = original.Where(filter);
        Check(!original.HasFilters && filtered.HasFilters, "Expression filters are immutable.");
        Check(filtered.RequiresAdvancedQuerySupport && !filtered.HasWriteIncompatibleShape, "Simple predicates can filter portable writes.");
        Check(platform.Compare("=", new DatabaseValue(null)) is DatabaseNullTestExpression { Negated: false }, "SQL NULL equality.");
        Check(platform.Compare("<>", new DatabaseValue(null)) is DatabaseNullTestExpression { Negated: true }, "SQL NULL inequality.");
        Throws(() => platform.Compare("<", new DatabaseValue(null)), "Invalid NULL comparison.");
        Throws(() => platform.Compare("= 0 OR 1=1", new DatabaseValue(2L)), "Invalid operator.");
        Throws(() => platform.Aggregate("execute"), "Invalid aggregate name.");
        Throws(() => DatabaseExpression.Column("*").Aggregate("COUNT", true), "Distinct wildcard.");

        var values = new[] { new DatabaseValue(1L), new DatabaseValue(2L) };
        var membership = (DatabaseInExpression)platform.In(values);
        values[0] = new DatabaseValue(9L);
        Check((long)((DatabaseLiteralExpression)membership.Values[0]).Value.Value! == 1, "Membership values copied.");

        var grouped = original.GroupBy("region").GroupBy(["REGION"])
            .ProjectAs("region", "Region")
            .Aggregate("COUNT", "*", "Total")
            .Having(DatabaseExpression.Column("*").Aggregate("COUNT").Compare(">", new DatabaseValue(1L)));
        grouped.ValidateRead();
        Check(grouped.GroupColumns.Count == 1, "GroupBy unique references.");
        Throws(() => original.GroupBy("region").ValidateRead(), "Grouped Select requires projections.");
        original.GroupBy("region").ValidateRead(false);
        Throws(() => original.Aggregate("SUM", "platforms", "Total").ProjectAs("region", "Region").ValidateRead(), "Ungrouped projection.");
        Throws(() => original.Where(platform.Aggregate("SUM").Compare(">", new DatabaseValue(1L))).ValidateRead(), "Aggregate in Where.");
        Throws(() => original.Having(filter).ValidateRead(), "Having without group or aggregate.");
        Throws(() => grouped.OrderBy("platforms").ValidateRead(), "Ungrouped order column.");

        var outer = original.Alias("s");
        var child = new DatabaseQuery("operators").Alias("o")
            .Where(DatabaseExpression.Column("o.code").Compare("=", DatabaseExpression.Column("S.operator_id").Outer()))
            .Project(["o.id"]);
        var correlated = outer.Where(DatabaseExpression.Scalar(child).Exists());
        correlated.ValidateRead();
        Check(correlated.HasWriteIncompatibleShape, "Subqueries cannot filter portable writes.");
        var tables = new List<string>();
        var resolved = correlated.Resolve(table => table.ToUpperInvariant(), tables.Add, table => table switch
        {
            "STATIONS" => ["Operator_ID"],
            "OPERATORS" => ["Code", "Id"],
            _ => throw new InvalidOperationException("Unexpected table.")
        });
        resolved.ValidateRead();
        Check(tables.SequenceEqual(new[] { "STATIONS", "OPERATORS" }), "Nested tables verified and resolved.");
        var nested = (DatabaseExistsExpression)resolved.ExpressionFilters[0];
        var comparison = (DatabaseComparisonExpression)nested.Query.ExpressionFilters[0];
        Check(((DatabaseColumnExpression)comparison.Left).Column == "o.Code" && ((DatabaseColumnExpression)comparison.Right).Column == "s.Operator_ID", "Resolved outer and inner column names.");

        Throws(() => original.Where(DatabaseExpression.Column("s.id").Outer().IsNull()).ValidateRead(), "Outer scope required.");
        var shadowed = new DatabaseQuery("s").Where(DatabaseExpression.Column("s.id").Outer().IsNull());
        Throws(() => outer.Where(DatabaseExpression.Scalar(shadowed).Exists()).ValidateRead(), "Implied alias shadows outer scope.");
        Throws(() => original.Where(platform.In(new DatabaseQuery("operators"))).ValidateRead(), "In subquery projection required.");
        Throws(() => original.ProjectAs(DatabaseExpression.Scalar(new DatabaseQuery("operators").Project(["id"])), "OperatorId").ValidateRead(), "Scalar subquery cardinality required.");
        original.ProjectAs(DatabaseExpression.Scalar(new DatabaseQuery("operators").Project(["id"]).Limit(1)), "OperatorId").ValidateRead();
        original.ProjectAs(DatabaseExpression.Scalar(new DatabaseQuery("operators").Aggregate("COUNT", "*", "count")), "OperatorCount").ValidateRead();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Throws(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(message);
    }
}
