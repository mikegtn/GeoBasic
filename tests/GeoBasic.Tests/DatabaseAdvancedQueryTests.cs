using GeoBasic.Core;

internal static class DatabaseAdvancedQueryTests
{
    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-advanced-query-");
        try { Run("SQLite", Path.Combine(directory.FullName, "queries.sqlite")); }
        finally { directory.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-advanced-program-");
        try
        {
            string script = Path.Combine(directory.FullName, "queries.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string entry in new[] { script, compiled })
            {
                string prefix = "gb_query_" + Guid.NewGuid().ToString("N")[..16];
                string metrics = prefix + "_metrics", areas = prefix + "_areas";
                try
                {
                    using var input = new StringReader(string.Join("\n", driver, source, metrics, areas));
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    if (output.ToString().ReplaceLineEndings("\n") != "advanced queries conformant\n")
                        throw new InvalidOperationException($"{driver} {Path.GetExtension(entry)} advanced queries produced unexpected output: {output}");
                }
                finally
                {
                    using var cleanup = DatabaseDrivers.Open(driver, source);
                    foreach (string table in new[] { metrics, areas })
                        cleanup.ExecuteSql($"DROP TABLE IF EXISTS {table}", new Dictionary<string, DatabaseValue>());
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private const string Program = """
        Type StationMetrics
            Region As String
            Rows As Integer
            Known As Integer
            Categories As Integer
            Total As Integer?
            Mean As Double
            Minimum As Integer?
            Maximum As Integer?
        End Type
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Sub AddMetric(db As Database, table As String, id As Integer, region As String, platforms As Integer?, category As String, name As String?)
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("id", New DBValue(id))
            row.Add("region", New DBValue(region))
            row.Add("platforms", New DBValue(platforms))
            row.Add("category", New DBValue(category))
            row.Add("name", New DBValue(name))
            db.Insert(table, row)
        End Sub
        Sub AddArea(db As Database, table As String, region As String, active As Boolean)
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("region", New DBValue(region))
            row.Add("active", New DBValue(active))
            db.Insert(table, row)
        End Sub
        Dim db = New Database(ReadLine(), ReadLine())
        Dim metrics = ReadLine()
        Dim areas = ReadLine()
        db.Open()
        Check(db.SupportsAdvancedQueries, "advanced query capability")
        db.CreateTable(New DBTable(areas).Column("region", "String").Column("active", "Boolean").PrimaryKey("region"))
        db.CreateTable(New DBTable(metrics).Column("id", "Integer").Column("region", "String").Column("platforms", "Integer?").Column("category", "String").Column("name", "String?").PrimaryKey("id").ForeignKey("region", areas, "region"))
        AddArea(db, areas, "West", True)
        AddArea(db, areas, "East", False)
        AddArea(db, areas, "North", True)
        AddMetric(db, metrics, 1, "West", 2, "Urban", "Bath")
        AddMetric(db, metrics, 2, "West", 5, "Urban", "Bristol")
        AddMetric(db, metrics, 3, "West", Nothing, "Rural", Nothing)
        AddMetric(db, metrics, 4, "East", 8, "Urban", "London")
        AddMetric(db, metrics, 5, "East", 6, "Rural", "Cambridge")
        AddMetric(db, metrics, 6, "North", Nothing, "Rural", "York")
        Dim query = New DBQuery(metrics)
        Dim metric = New DBExpr("platforms")
        Dim group = query.GroupBy("region").ProjectAs("region", "Region").Aggregate("COUNT", "*", "Rows").Aggregate("COUNT", "platforms", "Known").Aggregate("COUNT", "category", "Categories", True).Aggregate("SUM", "platforms", "Total").Aggregate("AVG", "platforms", "Mean").Aggregate("MIN", "platforms", "Minimum").Aggregate("MAX", "platforms", "Maximum").Having(metric.Aggregate("COUNT").Compare(">", New DBValue(0))).OrderBy(metric.Aggregate("SUM"), True)
        Dim totals = db.Select(Of StationMetrics[])(group)
        Check(totals.Len() = 2 And totals[0].Region = "East" And totals[1].Region = "West", "aggregate group order")
        Check(totals[1].Rows = 3 And totals[1].Known = 2 And totals[1].Categories = 2, "count rows, non-null, distinct")
        Check(totals[1].Total = 7 And totals[1].Mean = 3.5 And totals[1].Minimum = 2 And totals[1].Maximum = 5, "sum average min max")
        Check(db.Count(group) = 2 And db.Count(group.Limit(1)) = 1 And Not db.Exists(group.Limit(0)), "group row count and limit")
        Check(db.SelectOne(Of Double)(query.Where("region", "=", New DBValue("West")).Aggregate("AVG", "platforms", "Mean", True)) = 3.5, "distinct average")
        Dim groupColumns = New String[2]
        groupColumns[0] = "region"
        groupColumns[1] = "category"
        Check(db.Count(query.GroupBy(groupColumns)) = 5, "multiple grouping columns without explicit projection")
        Dim joined = New DBQuery(metrics).Alias("m").InnerJoin(areas, "a", "m.region", "a.region").GroupBy("a.active").ProjectAs("a.active", "Active").Aggregate("COUNT", "*", "Rows").Having(New DBExpr("*").Aggregate("COUNT").Compare(">", New DBValue(2)))
        Dim active = db.SelectOne(Of Dictionary(Of String,DBValue))(joined)
        Check(active["Active"].ToBool() And active["Rows"].ToInt() = 4, "joined grouping")
        Dim empty = query.Where("id", "<", New DBValue(0)).Aggregate("COUNT", "*", "Total")
        Check(db.Count(empty) = 1 And db.Exists(empty) And db.SelectOne(Of Integer)(empty) = 0, "empty aggregate cardinality")
        Dim emptySum = query.Where("id", "<", New DBValue(0)).Aggregate("SUM", "platforms", "Total")
        Check(db.SelectOne(Of Integer?)(emptySum) = Nothing, "empty sum is null")
        Check(Not db.Exists(empty.Having(New DBExpr("*").Aggregate("COUNT").Compare(">", New DBValue(0)))), "having removes empty aggregate row")
        Dim locations = New DBValue[2]
        locations[0] = New DBValue("West")
        locations[1] = New DBValue("East")
        Dim region = New DBExpr("region")
        Dim inside = region.In(locations).And(metric.Between(New DBValue(2), New DBValue(5)).Or(metric.IsNull()))
        Check(db.Count(query.Where(inside)) = 3, "nested filter precedence")
        Check(db.Count(query.Where(inside.And(New DBExpr("category").Compare("=", New DBValue("Rural")).Not()))) = 2, "not and comparison")
        Check(db.Count(query.Where(metric.Compare(">", New DBExpr("id")))) = 4, "column comparison")
        Check(db.Count(query.Where(New DBExpr("name").Compare("=", New DBValue(Nothing)))) = 1, "explicit null comparison")
        Check(db.Count(query.Where(metric.IsNotNull())) = 4, "not null test")
        Check(db.Count(query.Where(region.NotIn(locations))) = 1, "not in values")
        Check(db.Count(query.Where(New DBExpr("name").Compare("LIKE", New DBValue("B%")))) = 2, "like predicate")
        Dim nullableList = New DBValue[2]
        nullableList[0] = New DBValue("West")
        nullableList[1] = New DBValue(Nothing)
        Check(db.Count(query.Where(region.NotIn(nullableList))) = 0, "SQL null membership semantics")
        Dim none = New DBValue[0]
        Check(db.Count(query.Where(region.In(none))) = 0 And db.Count(query.Where(region.NotIn(none))) = 6, "empty in semantics")
        Check(Not db.Exists(query.Where(region.Compare("=", New DBValue("West' OR 1=1 --")))), "parameterised string comparison")

        Dim regionColumn = New String[1]
        regionColumn[0] = "region"
        Dim activeAreas = New DBQuery(areas).Project(regionColumn).Where("active", "=", New DBValue(True))
        Check(db.Count(query.Where(region.In(activeAreas))) = 4 And db.Count(query.Where(region.NotIn(activeAreas))) = 2, "in subquery")
        Check(db.Count(query.Where(region.In(activeAreas.OrderBy("region").Limit(1)))) = 1, "limited in subquery")
        Dim correlated = New DBQuery(areas).Alias("a").Where(New DBExpr("a.region").Compare("=", New DBExpr("m.region").Outer())).Where("a.active", "=", New DBValue(True))
        Dim correlatedFilter = New DBExpr(correlated).Exists()
        Check(db.Count(query.Alias("m").Where(correlatedFilter)) = 4 And db.Count(query.Alias("m").Where(correlatedFilter.Not())) = 2, "correlated exists")
        Dim correlatedIn = correlated.ProjectAs("a.region", "Region").Limit(1)
        Check(db.Count(query.Alias("m").Where(New DBExpr("m.region").In(correlatedIn))) = 4, "limited correlated in subquery")
        Dim maxQuery = query.Aggregate("MAX", "platforms", "Maximum")
        Dim idColumn = New String[1]
        idColumn[0] = "id"
        Check(db.SelectOne(Of Integer)(query.Where(metric.Compare("=", New DBExpr(maxQuery))).Project(idColumn)) = 4, "scalar aggregate subquery")
        Dim westMax = query.Where("region", "=", New DBValue("West")).Aggregate("MAX", "platforms", "Maximum")
        Dim scalar = query.Where("id", "=", New DBValue(4)).ProjectAs(New DBExpr(westMax), "Largest")
        Check(db.SelectOne(Of Integer)(scalar) = 5, "scalar projection and parameters")
        Dim westSum = query.Where("region", "=", New DBValue("West")).Aggregate("SUM", "platforms", "Total")
        Check(db.SelectOne(Of Integer)(query.Where("id", "=", New DBValue(4)).ProjectAs(New DBExpr(westSum), "Total")) = 7, "nested integer sum mapping")
        Dim firstId = query.Project(idColumn).OrderBy("id").Limit(1)
        Check(db.Count(query.Where(New DBExpr("id").Compare("=", New DBExpr(firstId)))) = 1, "limited scalar subquery")

        Dim rejected = False
        Try
            db.Count(query.Where(New DBExpr("id").Compare("=", New DBExpr(query.Project(idColumn)))))
        Catch error
            rejected = True
        End Try
        Check(rejected, "unbounded scalar query rejected")
        rejected = False
        Try
            Dim missing = New DBQuery(areas).Where("id", "=", New DBValue(1))
            db.Count(query.Alias("m").Where(New DBExpr(missing).Exists()))
        Catch error
            rejected = True
        End Try
        Check(rejected, "missing inner column cannot implicitly correlate to outer row")
        rejected = False
        Try
            db.Select(query.ProjectAs("region", "Region").Aggregate("SUM", "platforms", "Total"))
        Catch error
            rejected = True
        End Try
        Check(rejected, "ungrouped projected column rejected")
        rejected = False
        Try
            db.Count(query.Where(metric.Aggregate("SUM").Compare(">", New DBValue(0))))
        Catch error
            rejected = True
        End Try
        Check(rejected, "aggregate where rejected")
        Dim change = New Dictionary(Of String,DBValue)()
        change.Add("name", New DBValue("Updated"))
        Try
            Transaction
                Dim filter = region.Compare("=", New DBValue("West")).And(metric.Compare(">=", New DBValue(5)))
                Check(db.Update(query.Where(filter), change) = 1, "advanced update filter")
                Check(db.Count(query.Where(New DBExpr("name").Compare("=", New DBValue("Updated")))) = 1, "updated row visible")
                Check(db.Delete(query.Where(New DBExpr("id").Compare("=", New DBValue(4)).Or(New DBExpr("id").Compare("=", New DBValue(5))))) = 2, "advanced delete filter")
                Throw "discard writes"
            End Transaction
        Catch error
            Check(error.Message = "discard writes", "transaction reached rollback")
        End Try
        Check(db.Count(query) = 6 And Not db.Exists(query.Where(New DBExpr("name").Compare("=", New DBValue("Updated")))), "advanced writes rolled back")
        rejected = False
        Try
            db.Delete(query.Where(region.In(activeAreas)))
        Catch error
            rejected = True
        End Try
        Check(rejected And db.Count(query) = 6, "subquery writes rejected")
        db.Close()
        Print "advanced queries conformant"
        """;
}
