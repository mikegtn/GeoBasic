using GeoBasic.Core;

internal static class DatabaseAnalyticModelTests
{
    internal static void Run()
    {
        WindowShapes();
        CommonTableScopes();
        CompoundShapes();
    }

    private static void WindowShapes()
    {
        var columns = new[] { "region" };
        var empty = new DatabaseWindow();
        var window = empty.PartitionBy(columns).OrderBy("passengers", true).RowsBetween(null, 0);
        columns[0] = "changed";
        Check(empty.PartitionColumns.Count == 0 && empty.Orders.Count == 0 && !empty.HasFrame,
            "Window definitions are immutable.");
        Check(window.PartitionColumns.SequenceEqual(new[] { "region" }) && window.HasFrame && window.Start is null && window.End == 0,
            "Window partitions and frame endpoints copy input values.");
        Throws(() => window.RowsBetween(2, -1), "Invalid window boundary order.");
        Throws(() => window.RowsBetween(long.MinValue, 0), "Invalid window boundary range.");

        var passenger = DatabaseExpression.Column("passengers");
        var running = (DatabaseWindowExpression)passenger.Aggregate("SUM").Over(window);
        Check(running.Function == "SUM" && running.Kind == "Window", "A window aggregate is a scalar expression.");
        Throws(() => passenger.Aggregate("COUNT", true).Over(window), "Distinct window aggregates are unsupported.");
        Throws(() => passenger.Window("DANGER", window), "Invalid window function name.");
        Throws(() => DatabaseExpression.Column("*").Window("RANK", window), "Ranking cannot specify a ROWS frame.");
        Throws(() => DatabaseExpression.Column("*").Window("ROW_NUMBER", empty), "Ranking needs ordering.");
        Throws(() => passenger.Window("LAG", empty.OrderBy("id"), 0), "Offset functions need a positive offset.");
        var lag = (DatabaseWindowExpression)passenger.Window("LAG", empty.OrderBy("id"), defaultValue: new DatabaseValue(0L));
        Check(lag.Offset == 1 && (long)lag.DefaultValue!.Value! == 0, "Offset default is one and default value is retained.");
        Throws(() => passenger.Window("SUM", window, defaultValue: new DatabaseValue(0L)), "Only offset functions accept defaults.");

        var original = new DatabaseQuery("stations").Project(["region"]);
        var ranked = original.ProjectAs(running, "RunningTotal").OrderBy(DatabaseExpression.Column("*").Window("ROW_NUMBER", empty.OrderBy("id")));
        ranked.ValidateRead();
        Check(!original.RequiresAnalyticQuerySupport && ranked.RequiresAnalyticQuerySupport && ranked.HasWriteIncompatibleShape,
            "Window projections require analytic support and are read-only.");
        Check(ranked.OutputColumns.SequenceEqual(new[] { "region", "RunningTotal" }), "Window output labels are explicit.");
        Throws(() => original.Where(running.Compare(">", new DatabaseValue(1L))).ValidateRead(), "Windows cannot be evaluated in Where.");
        Throws(() => original.GroupBy("region").ProjectAs(running, "Total").ValidateRead(), "Windows over grouped queries require a separate query.");
        Throws(() => running.Aggregate("SUM"), "A nested aggregate cannot contain a window.");
        var scalar = new DatabaseQuery("stations").ProjectAs(running, "RunningTotal").Limit(1);
        Check(original.ProjectAs(DatabaseExpression.Scalar(scalar), "Nested").RequiresAnalyticQuerySupport,
            "Nested windows trigger the analytic driver capability.");
        var sharedPredicate = passenger.Compare(">", new DatabaseValue(0L));
        for (int level = 0; level < 40; level++)
            sharedPredicate = sharedPredicate.And(sharedPredicate);
        Check(!original.Where(sharedPredicate).RequiresAnalyticQuerySupport,
            "Capability scanning visits shared expression nodes once.");

        var resolved = ranked.Resolve(table => table.ToUpperInvariant(), _ => { }, _ => ["Region", "Passengers", "Id"]);
        resolved.ValidateRead();
        var resolvedWindow = ((DatabaseWindowExpression)resolved.Projections[1].Expression!).Window;
        Check(resolvedWindow.PartitionColumns.SequenceEqual(new[] { "Region" }) && resolvedWindow.Orders[0].Column == "Passengers",
            "Window partition and order columns resolve physical names.");
        var windowAlias = original.ProjectAs(running, "RunningTotal").OrderBy("runningtotal", true);
        var resolvedAlias = windowAlias.Resolve(table => table, _ => { }, _ => ["Region", "Passengers", "Id"]);
        resolvedAlias.ValidateRead();
        Check(resolvedAlias.Orders[0].Column == "RunningTotal" && resolvedAlias.WindowOrderProjection("RunningTotal") is not null,
            "Window output labels are available in OrderBy without requiring a physical column of that name.");
        var aggregateAlias = original.GroupBy("region").Aggregate("SUM", "passengers", "Total").OrderBy("Total");
        Throws(() => aggregateAlias.ValidateRead(), "Aggregate projection aliases retain existing physical ordering semantics.");
    }

    private static void CommonTableScopes()
    {
        var physical = new DatabaseQuery("stations").ProjectAs("id", "Key").ProjectAs("region", "Region");
        var first = new DatabaseQuery("recent").Project(["KEY", "REGION"]);
        var second = new DatabaseQuery("season").Alias("s").InnerJoin("recent", "r", "s.Key", "r.Key")
            .ProjectAs("s.Region", "Region").ProjectAs("r.Key", "StationId")
            .With("recent", physical).With("season", first);
        second.ValidateRead();
        Check(second.RequiresAnalyticQuerySupport && second.HasWriteIncompatibleShape, "CTEs are analytic read-only query definitions.");

        var verified = new List<string>();
        var resolved = second.Resolve(table => table.ToUpperInvariant(), verified.Add, table => table == "STATIONS"
            ? new[] { "Id", "Region" } : throw new InvalidOperationException("Unexpected metadata lookup."));
        resolved.ValidateRead();
        Check(verified.SequenceEqual(new[] { "STATIONS" }), "Only physical tables are verified while resolving chained CTEs and joins.");
        Check(resolved.CommonTables[1].Query.Table == "recent" && resolved.Table == "season" && resolved.Joins[0].Table == "recent",
            "CTE references use the declared names.");
        Check(resolved.CommonTables[1].Query.OutputColumns.SequenceEqual(new[] { "Key", "Region" }), "CTE output labels resolve case-insensitively.");
        var withoutMetadata = second.Resolve(table => table, _ => { }, null);
        Check(withoutMetadata.CommonTables[1].Query.OutputColumns.SequenceEqual(new[] { "Key", "Region" }),
            "CTE output metadata is known even without physical metadata resolution.");
        Throws(() => second.With("RECENT", physical), "Duplicate CTE name.");
        Throws(() => new DatabaseQuery("recent").With("recent", new DatabaseQuery("recent").Project(["id"])).ValidateRead(), "Self CTE reference.");
        Throws(() => new DatabaseQuery("recent").With("recent", new DatabaseQuery("future").Project(["id"]))
            .With("future", physical).ValidateRead(), "Forward CTE reference.");
        Throws(() => new DatabaseQuery("recent").With("recent", new DatabaseQuery("stations")).ValidateRead(), "CTEs require explicit labels.");
        Throws(() => new DatabaseQuery("recent").With("recent", physical)
            .Where(DatabaseExpression.Scalar(new DatabaseQuery("nested").With("nested", physical)).Exists()).ValidateRead(), "Nested CTE scope.");

        var missing = new DatabaseQuery("recent").Project(["unknown"]).With("recent", physical);
        Throws(() => missing.Resolve(table => table, _ => { }, null), "Unknown CTE output column.");
        var inherited = new DatabaseQuery("recent").Project(["Key"]).With("recent", physical)
            .Where(DatabaseExpression.Column("Key").In(new DatabaseQuery("recent").Project(["Key"])));
        inherited.ValidateRead();
        inherited.Resolve(table => table, _ => { }, null).ValidateRead();
    }

    private static void CompoundShapes()
    {
        var left = new DatabaseQuery("stations").Alias("s").ProjectAs("s.id", "Identifier");
        var right = new DatabaseQuery("operators").Project(["operator_id"]).OrderBy("operator_id").Limit(5);
        var compound = left.UnionAll(right).Intersect(left).Except(right).OrderBy("identifier").Limit(3, 1);
        compound.ValidateRead();
        Check(compound.SetOperations.Select(operation => operation.Kind).SequenceEqual(new[] { DatabaseSetKind.UnionAll, DatabaseSetKind.Intersect, DatabaseSetKind.Except }),
            "Set operations preserve left-associative declaration order.");
        Check(compound.WithoutGlobalClauses().SetOperations.Count == 0 && compound.WithoutGlobalClauses().Orders.Count == 0 &&
            compound.WithoutGlobalClauses().LimitCount is null && compound.SetOperations[0].Query.LimitCount == 5,
            "Global ordering and limit do not overwrite branch limits.");
        var resolved = compound.Resolve(table => table, _ => { }, table => table == "stations" ? ["Id"] : ["Operator_Id"]);
        Check(resolved.Orders[0].Column == "Identifier", "Compound ordering uses first branch output labels.");
        Throws(() => left.Union(new DatabaseQuery("operators")).ValidateRead(), "Every set branch requires explicit projection.");
        Throws(() => left.Union(right.Project(["operator_id", "name"])).ValidateRead(), "Set branch arity mismatch.");
        Throws(() => compound.OrderBy("operator_id").ValidateRead(), "Set order column must be an output label of first branch.");
        Throws(() => compound.OrderBy(DatabaseExpression.Column("Identifier")).ValidateRead(), "Set ordering only accepts an output name.");
        Throws(() => left.Union(right.With("unused", left)).ValidateRead(), "With declaration in an operand.");
        Throws(() => left.ProjectAs(DatabaseExpression.Scalar(left.Union(right)), "Scalar").ValidateRead(), "Compound scalar must have an explicit single-row limit.");
        var correlated = new DatabaseQuery("operators").Project(["operator_id"])
            .Where(DatabaseExpression.Column("operator_id").Compare("=", DatabaseExpression.Column("s.id").Outer())).Union(right);
        Throws(() => left.Where(DatabaseExpression.Scalar(correlated).Exists()).ValidateRead(), "Direct outer references in a compound branch are unsupported.");
        Check(new DatabaseQuery("stations").OutputColumns.Count == 0, "Implicit projection has no explicit output labels.");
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
