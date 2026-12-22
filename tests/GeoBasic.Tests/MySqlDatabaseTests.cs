using GeoBasic.Core;
using MySqlConnector;

internal static class MySqlDatabaseTests
{
    private static readonly IReadOnlyDictionary<string, DatabaseValue> NoParameters = new Dictionary<string, DatabaseValue>();

    internal static void Run(string source)
    {
        string prefix = "geobasic_mysql_" + Guid.NewGuid().ToString("N")[..12];
        string ordinary = prefix + "_ordinary";
        string nonTransactional = prefix + "_myisam";
        string deadlock = prefix + "_deadlock";
        using var setup = DatabaseDrivers.Open("MySQL", source);
        try
        {
            Check(setup.SupportsTransactions && setup.SupportsSavepoints && !setup.SupportsReturning,
                "MySQL transaction and returning capabilities");
            Check(setup.QuerySql("SELECT @@session.time_zone", NoParameters)[0].Values[0].Value as string == "+00:00",
                "MySQL timestamps use UTC across connections");
            setup.ExecuteSql($"CREATE TABLE `{ordinary}` (id BIGINT PRIMARY KEY) ENGINE=InnoDB", NoParameters);
            TestTemporaryShadow(source, ordinary);
            TestLimitedMembership(source, ordinary);
            if (SupportsMyIsam(setup))
            {
                setup.ExecuteSql($"CREATE TABLE `{nonTransactional}` (id BIGINT PRIMARY KEY) ENGINE=MyISAM", NoParameters);
                TestNonTransactionalTable(source, nonTransactional);
                TestNonTransactionalSubquery(source, ordinary, nonTransactional);
                TestNonTransactionalAnalyticQueries(source, ordinary, nonTransactional);
            }
            if (Convert.ToBoolean(setup.QuerySql("SELECT @@global.innodb_deadlock_detect", NoParameters)[0].Values[0].Value))
            {
                setup.ExecuteSql($"CREATE TABLE `{deadlock}` (id BIGINT PRIMARY KEY, n BIGINT NOT NULL) ENGINE=InnoDB", NoParameters);
                setup.Insert(deadlock, NumberedRow(1, 0));
                setup.Insert(deadlock, NumberedRow(2, 0));
                TestDeadlock(source, deadlock);
            }
        }
        finally
        {
            foreach (string table in new[] { ordinary, nonTransactional, deadlock })
                setup.ExecuteSql($"DROP TABLE IF EXISTS `{table}`", NoParameters);
        }
    }

    private static bool SupportsMyIsam(IDatabaseConnection db) => db.QuerySql("SHOW ENGINES", NoParameters).Any(row =>
        row.Values[0].Value is string engine && engine.Equals("MyISAM", StringComparison.OrdinalIgnoreCase) &&
        row.Values[1].Value is string support && support is "YES" or "DEFAULT");

    private static void TestNonTransactionalTable(string source, string table)
    {
        using var db = DatabaseDrivers.Open("MySQL", source);
        RejectManagedTable(() => ((IDatabaseUiEditConnection)db).EditablePrimaryKey(table));
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Binding a MyISAM editable table fails before starting a transaction");
        db.BeginTransaction();
        RejectManagedTable(() => db.Insert(table, IdRow(1)));
        Check(db.TransactionState == DatabaseTransactionState.Active, "Rejecting a MyISAM table preserves the native transaction");
        db.RollbackTransaction();
        Check(db.Count(new DatabaseQuery(table)) == 0, "Rejected nontransactional writes cannot leak rows");
    }

    private static void TestNonTransactionalSubquery(string source, string ordinary, string nonTransactional)
    {
        using var db = DatabaseDrivers.Open("MySQL", source);
        db.BeginTransaction();
        var inner = new DatabaseQuery(nonTransactional).Project(["id"]);
        var query = new DatabaseQuery(ordinary).Where(DatabaseExpression.Column("id").In(inner));
        RejectManagedTable(() => db.Select(query));
        Check(db.TransactionState == DatabaseTransactionState.Active,
            "Rejecting a MyISAM subquery table preserves the native transaction");
        db.RollbackTransaction();
    }

    private static void TestNonTransactionalAnalyticQueries(string source, string ordinary, string nonTransactional)
    {
        using var db = DatabaseDrivers.Open("MySQL", source);
        db.BeginTransaction();
        var nonTransactionalRows = new DatabaseQuery(nonTransactional).Project(["id"]);
        var commonTable = new DatabaseQuery("cte_rows").With("cte_rows", nonTransactionalRows).Project(["id"]);
        RejectManagedTable(() => db.Select(commonTable));
        var compound = new DatabaseQuery(ordinary).Project(["id"]).UnionAll(nonTransactionalRows);
        RejectManagedTable(() => db.Select(compound));
        Check(db.TransactionState == DatabaseTransactionState.Active,
            "Rejecting a MyISAM table in a CTE or a set operand preserves the native transaction");
        db.RollbackTransaction();
    }

    private static void TestLimitedMembership(string source, string table)
    {
        using var db = DatabaseDrivers.Open("MySQL", source);
        db.Insert(table, IdRow(1));
        db.Insert(table, IdRow(2));
        try
        {
            var inner = new DatabaseQuery(table).Alias("inner_row").Project(["inner_row.id"])
                .OrderBy("inner_row.id").Limit(1);
            var outer = new DatabaseQuery(table).Alias("outer_row");
            var membership = DatabaseExpression.Column("outer_row.id");
            Check(db.Count(outer.Where(membership.In(inner))) == 1, "MySQL supports an ordered, limited IN subquery");
            var correlated = inner.Where(DatabaseExpression.Column("inner_row.id")
                .Compare("=", membership.Outer()));
            Check(db.Count(outer.Where(membership.In(correlated))) == 2, "MySQL supports a correlated limited IN subquery");
        }
        finally { db.Delete(new DatabaseQuery(table).AllRows()); }
    }

    private static void TestTemporaryShadow(string source, string table)
    {
        using var db = DatabaseDrivers.Open("MySQL", source);
        db.ExecuteSql($"CREATE TEMPORARY TABLE `{table}` (id BIGINT PRIMARY KEY) ENGINE=InnoDB", NoParameters);
        RejectManagedTable(() => ((IDatabaseUiEditConnection)db).EditablePrimaryKey(table));
        db.BeginTransaction();
        RejectManagedTable(() => db.Insert(table, IdRow(1)));
        db.RollbackTransaction();
        Check(db.Count(new DatabaseQuery(table)) == 0, "Temporary table shadow is rejected before writes");
        db.ExecuteSql($"DROP TEMPORARY TABLE `{table}`", NoParameters);
        Check(db.Count(new DatabaseQuery(table)) == 0, "Permanent shadowed table remains unchanged");
    }

    private static void TestDeadlock(string source, string table)
    {
        // Bound this test in case a test server has an unusual lock policy.
        var options = new MySqlConnectionStringBuilder(source) { DefaultCommandTimeout = 15 };
        using var first = DatabaseDrivers.Open("MySQL", options.ConnectionString);
        using var second = DatabaseDrivers.Open("MySQL", options.ConnectionString);
        first.BeginTransaction();
        second.BeginTransaction();
        first.Update(Query(table, 1), Number(1));
        second.Update(Query(table, 2), Number(2));

        // Opposite updates produce a genuine InnoDB row-lock deadlock.
        var attempts = new[]
        {
            Task.Run(() => WasDeadlocked(first, Query(table, 2))),
            Task.Run(() => WasDeadlocked(second, Query(table, 1)))
        };
        var outcomes = Task.WhenAll(attempts).GetAwaiter().GetResult();
        Check(outcomes.Count(deadlocked => deadlocked) == 1, "Exactly one MySQL transaction is the deadlock victim");
        var victim = outcomes[0] ? first : second;
        var survivor = outcomes[0] ? second : first;
        Check(victim.TransactionState == DatabaseTransactionState.Inactive, "Deadlock victim reports native automatic rollback");
        Check(survivor.TransactionState == DatabaseTransactionState.Active, "Deadlock survivor retains its native transaction");
        survivor.RollbackTransaction();
        victim.RollbackTransaction();
        var rows = victim.Select(new DatabaseQuery(table).OrderBy("id"));
        Check(rows.Count == 2 && rows.All(row => (long)row.Values[1].Value! == 0), "Automatic and explicit rollback restore both rows");

        victim.BeginTransaction();
        victim.Insert(table, NumberedRow(3, 0));
        victim.CommitTransaction();
        Check(victim.TransactionState == DatabaseTransactionState.Inactive && victim.Count(new DatabaseQuery(table)) == 3,
            "MySQL connection recovers after automatic rollback");
    }

    private static bool WasDeadlocked(IDatabaseConnection db, DatabaseQuery query)
    {
        try { db.Update(query, Number(3)); return false; }
        catch (MySqlException error) when (error.Number == 1213) { return true; }
    }

    private static DatabaseQuery Query(string table, long id) => new DatabaseQuery(table).Where("id", "=", new(id));

    private static Dictionary<string, DatabaseValue> IdRow(long id) => new() { ["id"] = new(id) };

    private static Dictionary<string, DatabaseValue> Number(long number) => new() { ["n"] = new(number) };

    private static Dictionary<string, DatabaseValue> NumberedRow(long id, long number) => new() { ["id"] = new(id), ["n"] = new(number) };

    private static void RejectManagedTable(Action action)
    {
        try { action(); }
        catch (InvalidOperationException error) when (error.Message.Contains("InnoDB", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("MySQL managed transaction must reject this table.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
