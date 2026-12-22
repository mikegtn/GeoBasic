using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;

using var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();
if (args is ["--version"])
{
    using var version = connection.CreateCommand();
    version.CommandText = "SELECT sqlite_version()";
    Console.WriteLine($".NET {Environment.Version}; Microsoft.Data.Sqlite {typeof(SqliteConnection).Assembly.GetName().Version}; SQLite {version.ExecuteScalar()}");
    return;
}

if (args.Length != 3 || !int.TryParse(args[1], out int warmups) || !int.TryParse(args[2], out int repetitions) ||
    warmups < 1 || repetitions < 1)
    throw new ArgumentException("Usage: DatabaseBenchmarks <case> <warmups> <repetitions>.");

Execute("CREATE TABLE observations (id INTEGER PRIMARY KEY, code TEXT, amount INTEGER)");
Func<long> work;
if (args[0] == "batch_insert")
{
    var inputs = Enumerable.Range(1, 1024)
        .Select(i => (Code: "station-" + i.ToString(CultureInfo.InvariantCulture), Amount: (long)i * 3)).ToArray();
    work = () =>
    {
        long inserted = 0;
        using (var transaction = connection.BeginTransaction())
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO observations (code, amount) VALUES ($code, $amount)";
            var code = command.Parameters.Add("$code", SqliteType.Text);
            var amount = command.Parameters.Add("$amount", SqliteType.Integer);
            command.Prepare();
            foreach (var row in inputs)
            {
                code.Value = row.Code;
                amount.Value = row.Amount;
                inserted = checked(inserted + command.ExecuteNonQuery());
            }
            transaction.Commit();
        }
        using var summary = connection.CreateCommand();
        summary.CommandText = "SELECT SUM(amount) FROM observations";
        long sum = (long)summary.ExecuteScalar()!;
        Execute("DELETE FROM observations");
        return checked(inserted + sum);
    };
}
else
{
    Execute("WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 2048) INSERT INTO observations SELECT n, 'station-' || n, n * 3 FROM numbers");
    work = args[0] switch
    {
        "class_projection" => () =>
        {
            using var command = Query();
            using var reader = command.ExecuteReader();
            var rows = new List<ObservationClass>();
            while (reader.Read())
                rows.Add(new ObservationClass(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
            var projected = rows.ToArray();
            return ProjectionChecksum(projected.Length, projected[0].Id, projected[0].Code,
                projected[^1].Code, projected[^1].Amount);
        },
        "record_projection" => () =>
        {
            using var command = Query();
            using var reader = command.ExecuteReader();
            var rows = new List<ObservationRecord>();
            while (reader.Read())
                rows.Add(new ObservationRecord(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
            var projected = rows.ToArray();
            return ProjectionChecksum(projected.Length, projected[0].Id, projected[0].Code,
                projected[^1].Code, projected[^1].Amount);
        },
        _ => throw new ArgumentException("Unknown database benchmark.")
    };
}

for (int i = 0; i < warmups; i++)
    work();
long checksum = 0;
var timer = Stopwatch.StartNew();
for (int i = 0; i < repetitions; i++)
    checksum = checked(checksum + work());
timer.Stop();
Console.WriteLine(checksum.ToString(CultureInfo.InvariantCulture));
Console.WriteLine((timer.Elapsed.TotalMilliseconds / repetitions).ToString("R", CultureInfo.InvariantCulture));

void Execute(string sql)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
}

SqliteCommand Query()
{
    var command = connection.CreateCommand();
    command.CommandText = "SELECT * FROM observations ORDER BY id";
    return command;
}

static long ProjectionChecksum(int count, long firstId, string firstCode, string lastCode, long lastAmount)
{
    if (firstCode != "station-1" || lastCode != "station-2048")
        throw new InvalidOperationException("Projection returned unexpected row order or values.");
    return checked(count + firstId + lastAmount + firstCode.Length);
}

internal sealed class ObservationClass(long id, string code, long amount)
{
    public long Id = id;
    public string Code = code;
    public long Amount = amount;
}

internal record struct ObservationRecord(long Id, string Code, long Amount);
