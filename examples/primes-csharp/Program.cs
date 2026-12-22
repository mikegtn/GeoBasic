using System.Diagnostics;
using System.Globalization;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 1)
        {
            switch (args[0])
            {
                case "--benchmark":
                    Benchmark();
                    return;
                case "--benchmark64":
                    Benchmark64();
                    return;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var workload = Stopwatch.StartNew();
        using var window = new Form
        {
            Text = "C# - First 500 primes",
            ClientSize = new Size(1080, 660),
            StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.None
        };

        var heading = new Label
        {
            Text = "Calculating the first 500 prime numbers...",
            Bounds = new Rectangle(12, 12, 1040, 22)
        };
        window.Controls.Add(heading);

        var rows = new Label[20];
        for (int row = 0; row < rows.Length; row++)
        {
            rows[row] = new Label
            {
                Bounds = new Rectangle(12, 42 + row * 28, 1040, 22)
            };
            window.Controls.Add(rows[row]);
        }

        using var closeTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        closeTimer.Tick += (_, _) =>
        {
            closeTimer.Stop();
            window.Close();
        };

        window.Shown += (_, _) =>
        {
            window.Refresh();

            var calculation = Stopwatch.StartNew();
            var primes = CalculatePrimes();
            calculation.Stop();

            for (int row = 0; row < rows.Length; row++)
            {
                string line = "";
                for (int column = 0; column < 25; column++)
                {
                    line += primes[row * 25 + column].ToString(CultureInfo.InvariantCulture).PadLeft(4) + "  ";
                }
                rows[row].Text = line;
                Console.WriteLine(line);
            }

            heading.Text = $"500 prime numbers | First: 2 | Last: {primes[499]}";
            window.Refresh();
            Console.Out.Flush();
            workload.Stop();

            Console.WriteLine($"Calculation (ms): {calculation.Elapsed.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)}");
            Console.WriteLine($"Open, calculate and display (ms): {workload.Elapsed.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)}");
            closeTimer.Start();
        };

        Application.Run(window);
    }

    private static int[] CalculatePrimes()
    {
        var primes = new int[500];
        int count = 0;
        int candidate = 2;
        while (count < primes.Length)
        {
            if (IsPrime(candidate))
            {
                primes[count] = candidate;
                count++;
            }
            candidate++;
        }
        return primes;
    }

    private static void Benchmark()
    {
        for (int i = 0; i < 10; i++)
            CalculatePrimes();

        var timer = Stopwatch.StartNew();
        int checksum = 0;
        for (int i = 0; i < 300; i++)
            checksum += CalculatePrimes()[499];
        timer.Stop();

        ReportBenchmark(checksum, timer.Elapsed.TotalMilliseconds / 300);
    }

    private static long[] CalculatePrimes64()
    {
        var primes = new long[500];
        long count = 0;
        long candidate = 2;
        checked
        {
            while (count < primes.LongLength)
            {
                if (IsPrime64(candidate))
                {
                    primes[count] = candidate;
                    count++;
                }
                candidate++;
            }
        }
        return primes;
    }

    private static void Benchmark64()
    {
        for (int i = 0; i < 10; i++)
            CalculatePrimes64();

        var timer = Stopwatch.StartNew();
        long checksum = 0;
        checked
        {
            for (long i = 0; i < 300; i++)
                checksum += CalculatePrimes64()[499];
        }
        timer.Stop();

        ReportBenchmark(checksum, timer.Elapsed.TotalMilliseconds / 300);
    }

    private static void ReportBenchmark(long checksum, double meanMilliseconds)
    {
        Console.WriteLine(checksum.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine(meanMilliseconds.ToString(CultureInfo.InvariantCulture));
    }

    private static bool IsPrime64(long candidate)
    {
        if (candidate < 2)
        {
            return false;
        }

        long divisor = 2;
        checked
        {
            while (divisor * divisor <= candidate)
            {
                if (candidate % divisor == 0)
                {
                    return false;
                }
                divisor++;
            }
        }
        return true;
    }

    private static bool IsPrime(int candidate)
    {
        if (candidate < 2)
        {
            return false;
        }

        int divisor = 2;
        while (divisor * divisor <= candidate)
        {
            if (candidate % divisor == 0)
            {
                return false;
            }
            divisor++;
        }
        return true;
    }
}
