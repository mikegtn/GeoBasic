using GeoBasic.Core;

internal static class DatabaseAnalyticQueryTests
{
    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-analytic-query-");
        try { Run("SQLite", Path.Combine(directory.FullName, "queries.sqlite")); }
        finally { directory.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-analytic-program-");
        try
        {
            string script = Path.Combine(directory.FullName, "analytic.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string entry in new[] { script, compiled })
            {
                string table = "gb_analytic_" + Guid.NewGuid().ToString("N")[..16];
                string areas = table + "_areas";
                try
                {
                    using var input = new StringReader(string.Join("\n", driver, source, table, areas));
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    if (output.ToString().ReplaceLineEndings("\n") != "analytic queries conformant\n")
                        throw new InvalidOperationException($"{driver} {Path.GetExtension(entry)} analytic queries produced unexpected output: {output}");
                }
                finally
                {
                    using var cleanup = DatabaseDrivers.Open(driver, source);
                    foreach (string name in new[] { table, areas })
                        cleanup.ExecuteSql($"DROP TABLE IF EXISTS {name}", new Dictionary<string, DatabaseValue>());
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private const string Program = """
        Type RankedRow
            Id As Integer
            Region As String
            Sequence As Integer
            Place As Integer
            DensePlace As Integer
            Previous As Integer?
            Following As Integer?
            RunningSum As Integer?
            RunningMean As Double
            KnownCount As Integer
            FirstValue As Integer?
            LastValue As Integer?
        End Type
        Type RegionRank
            Region As String
            Total As Integer?
            Place As Integer
        End Type
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Sub AddMetric(db As Database, table As String, id As Integer, region As String, platforms As Integer?)
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("id", New DBValue(id))
            row.Add("region", New DBValue(region))
            row.Add("platforms", New DBValue(platforms))
            db.Insert(table, row)
        End Sub
        Sub AddArea(db As Database, table As String, region As String, description As String)
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("region", New DBValue(region))
            row.Add("description", New DBValue(description))
            db.Insert(table, row)
        End Sub
        Dim db = New Database(ReadLine(), ReadLine())
        Dim table = ReadLine()
        Dim areas = ReadLine()
        db.Open()
        Check(db.SupportsAnalyticQueries, "analytic capability")
        db.CreateTable(New DBTable(areas).Column("region", "String").Column("description", "String").PrimaryKey("region"))
        db.CreateTable(New DBTable(table).Column("id", "Integer").Column("region", "String").Column("platforms", "Integer?").PrimaryKey("id").ForeignKey("region", areas, "region"))
        AddArea(db, areas, "West", "Western")
        AddArea(db, areas, "East", "Eastern")
        AddArea(db, areas, "North", "Northern")
        AddMetric(db, table, 1, "West", 2)
        AddMetric(db, table, 2, "West", 5)
        AddMetric(db, table, 3, "West", 5)
        AddMetric(db, table, 4, "East", 8)
        AddMetric(db, table, 5, "East", 6)
        AddMetric(db, table, 6, "North", Nothing)
        Dim query = New DBQuery(table)
        Dim ordered = New DBWindow().PartitionBy("region").OrderBy("id")
        Dim rankings = New DBWindow().PartitionBy("region").OrderBy("platforms", True)
        Dim running = ordered.RowsBetween(Nothing, 0)
        Dim full = ordered.RowsBetween(Nothing, Nothing)
        Check(Not ordered.HasFrame And running.HasFrame And running.FrameStart = Nothing And running.FrameEnd = 0, "immutable window frame")
        Dim ranked = query.Where(New DBExpr("platforms").IsNotNull()).ProjectAs("id", "Id").ProjectAs("region", "Region").Window("ROW_NUMBER", "*", "Sequence", ordered).Window("RANK", "*", "Place", rankings).Window("DENSE_RANK", "*", "DensePlace", rankings).Window("LAG", "platforms", "Previous", ordered).Window("LEAD", "platforms", "Following", ordered, 1, New DBValue(-1)).Window("SUM", "platforms", "RunningSum", running).Window("AVG", "platforms", "RunningMean", running).ProjectAs(New DBExpr("platforms").Aggregate("COUNT").Over(running), "KnownCount").Window("FIRST_VALUE", "platforms", "FirstValue", running).Window("LAST_VALUE", "platforms", "LastValue", full).OrderBy("id")
        Dim rows = db.Select(Of RankedRow[])(ranked)
        Check(rows.Len() = 5 And rows[0].Sequence = 1 And rows[1].Sequence = 2 And rows[3].Sequence = 1, "partition row numbers")
        Check(rows[0].Place = 3 And rows[0].DensePlace = 2 And rows[1].Place = 1 And rows[2].Place = 1, "rank ties")
        Check(rows[0].Previous = Nothing And rows[1].Previous = 2 And rows[2].Following = -1, "lag and lead")
        Check(rows[1].RunningSum = 7 And rows[1].RunningMean = 3.5 And rows[2].RunningSum = 12 And rows[2].KnownCount = 3, "running aggregates")
        Check(rows[0].FirstValue = 2 And rows[0].LastValue = 5, "first and last values")
        Check(db.Count(ranked) = 5 And db.Exists(ranked.Limit(1)) And Not db.Exists(ranked.Limit(0)), "window result cardinality")
        Dim byPosition = query.Window("ROW_NUMBER", "*", "Position", New DBWindow().OrderBy("id")).OrderBy("position", True).Limit(1)
        Check(db.SelectOne(Of Integer)(byPosition) = 6 And db.Count(byPosition) = 1 And db.Exists(byPosition), "window alias pagination")
        Dim rolling = query.Where("region", "=", New DBValue("West")).Window("SUM", "platforms", "Rolling", ordered.RowsBetween(-1, 0)).OrderBy("id")
        Dim sums = db.Select(Of Integer[])(rolling)
        Check(sums[2] = 10, "bounded window frame")
        Dim totals = query.Where("id", ">", New DBValue(0)).GroupBy("region").ProjectAs("region", "Region").Aggregate("SUM", "platforms", "Total").Having(New DBExpr("platforms").Aggregate("COUNT").Compare(">", New DBValue(0)))
        Dim sorted = New DBQuery("totals").Where("Total", ">", New DBValue(3)).ProjectAs("Region", "Area").ProjectAs("Total", "Total").Window("RANK", "*", "Place", New DBWindow().OrderBy("Total", True))
        Dim composed = New DBQuery("ranked").With("totals", totals).With("ranked", sorted).ProjectAs("Area", "Region").ProjectAs("Total", "Total").ProjectAs("Place", "Place").OrderBy("Place")
        Dim regions = db.Select(Of RegionRank[])(composed)
        Check(regions.Len() = 2 And regions[0].Region = "East" And regions[0].Total = 14 And regions[1].Total = 12 And regions[1].Place = 2, "CTE chain and window mapping")
        Check(db.Count(composed) = 2 And db.Exists(composed.Where("Place", "=", New DBValue(1))) And db.Count(composed.Limit(1)) = 1, "CTE count and predicates")
        Dim joinedCte = New DBQuery("totals").With("totals", totals).Alias("t").InnerJoin(areas, "a", "t.Region", "a.region").ProjectAs("a.description", "Description").ProjectAs("t.Total", "Total").Where("a.region", "=", New DBValue("East"))
        Dim cteRow = db.SelectOne(Of Dictionary(Of String,DBValue))(joinedCte)
        Check(cteRow["Description"].ToStr() = "Eastern" And cteRow["Total"].ToInt() = 14, "CTE joined to table")
        Dim picked = New DBQuery("totals").ProjectAs("Region", "Region").Where("Total", ">", New DBValue(12))
        Dim nested = query.With("totals", totals).Where(New DBExpr("region").In(picked))
        Check(db.Count(nested) = 2, "CTE inherited by subquery")
        Dim fromWindow = New DBQuery("windowed").With("windowed", rolling).ProjectAs("Rolling", "Rolling").Where("Rolling", "=", New DBValue(10))
        Check(db.SelectOne(Of Integer)(fromWindow) = 10, "window sum mapping through CTE")
        Dim western = query.Where("region", "=", New DBValue("West")).ProjectAs("platforms", "Value")
        Dim larger = query.Where("platforms", ">=", New DBValue(5)).ProjectAs("platforms", "Other")
        Dim onlyEight = query.Where("id", "=", New DBValue(4)).ProjectAs("platforms", "Value")
        Dim merged = western.Union(larger).OrderBy("Value", True)
        Dim distinct = db.Select(Of Integer[])(merged)
        Check(distinct.Len() = 4 And distinct[0] = 8 And distinct[1] = 6 And distinct[2] = 5 And distinct[3] = 2, "union distinct and global ordering")
        Check(db.Count(western.UnionAll(larger)) = 7, "union all preserves duplicates")
        Check(db.SelectOne(Of Integer)(western.Intersect(larger)) = 5, "intersect set")
        Check(db.SelectOne(Of Integer)(western.Except(larger)) = 2, "except set")
        Check(db.SelectOne(Of Integer)(western.Union(larger).Intersect(onlyEight)) = 8, "left associative compound precedence")
        Dim page = db.Select(Of Integer[])(merged.Limit(2, 1))
        Check(page.Len() = 2 And page[0] = 6 And page[1] = 5, "global compound pagination")
        Check(db.Count(merged.Limit(2, 1)) = 2 And Not db.Exists(merged.Limit(0)), "compound count and exists")
        Check(db.Count(western.UnionAll(larger.OrderBy("platforms", True).Limit(1))) = 4, "independent operand pagination")
        Dim shared = New DBQuery("totals").With("totals", totals).ProjectAs("Total", "Value").Where("Total", ">", New DBValue(12)).UnionAll(New DBQuery("totals").ProjectAs("Total", "Other").Where("Total", "<=", New DBValue(12))).OrderBy("Value")
        Dim sharedRows = db.Select(Of Integer[])(shared)
        Check(sharedRows.Len() = 2 And sharedRows[0] = 12 And sharedRows[1] = 14, "CTE used by compound operands")
        Dim rejected = False
        Try
            db.Select(western.Union(query.ProjectAs("id", "Id").ProjectAs("region", "Region")))
        Catch error
            rejected = True
        End Try
        Check(rejected, "compound arity validation")
        rejected = False
        Try
            db.Select(New DBQuery("selfReference").With("selfReference", New DBQuery("selfReference").ProjectAs("id", "Id")).ProjectAs("id", "Id"))
        Catch error
            rejected = True
        End Try
        Check(rejected, "recursive CTE rejected")
        rejected = False
        Try
            db.Count(query.Where(New DBExpr("*").Window("ROW_NUMBER", ordered).Compare("=", New DBValue(1))))
        Catch error
            rejected = True
        End Try
        Check(rejected, "window WHERE rejected")
        rejected = False
        Try
            db.Delete(western.Union(larger))
        Catch error
            rejected = True
        End Try
        Check(rejected And db.Count(query) = 6, "compound writes prohibited")
        Try
            Transaction
                AddMetric(db, table, 7, "West", 20)
                Check(db.Count(composed) = 2 And db.SelectOne(Of Integer)(New DBQuery("totals").With("totals", totals).ProjectAs("Total", "Total").Where("Region", "=", New DBValue("West"))) = 32, "CTE sees enlisted transaction")
                Throw "rollback analytic"
            End Transaction
        Catch error
            Check(error.Message = "rollback analytic", "analytic rollback reached")
        End Try
        Check(db.Count(query) = 6 And db.SelectOne(Of Integer)(New DBQuery("totals").With("totals", totals).ProjectAs("Total", "Total").Where("Region", "=", New DBValue("West"))) = 12, "rolled back analytical result")
        db.Close()
        Print "analytic queries conformant"
        """;
}
