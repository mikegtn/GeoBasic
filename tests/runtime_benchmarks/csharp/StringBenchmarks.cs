using System.Globalization;

internal static partial class Benchmarks
{
    public static long StringOperations()
    {
        long checksum = 0;
        for (long i = 1; i <= 1500; i++)
        {
            string id = i.ToString(CultureInfo.InvariantCulture);
            string region = (i % 97).ToString(CultureInfo.InvariantCulture);
            string text = "item-" + id;
            text = text + "/";
            text = text + region;
            text = text + "/active";
            int marker = text.IndexOf("/", StringComparison.Ordinal) + 1;
            string extracted = text.Substring(5, marker - 6);
            string detail = text.Substring(marker, (int)(i % 3) + 1);
            string tail = text[^7..];
            int detailPosition = text.IndexOf(detail, StringComparison.Ordinal) + 1;
            checksum = checksum + text.Length + extracted.Length + detailPosition + detail.Length;
            if (string.Equals(extracted, id, StringComparison.Ordinal))
                checksum = checksum + marker;
            else
                checksum = checksum - marker;
            if (string.Equals(detail, region, StringComparison.Ordinal))
                checksum = checksum + tail.Length;
            else
                checksum = checksum - tail.Length;
        }
        return checksum;
    }

    public static long StringSplitJoin()
    {
        long checksum = 0;
        for (long i = 1; i <= 1500; i++)
        {
            string number = (i % 101).ToString(CultureInfo.InvariantCulture);
            string alternate = (i % 17).ToString(CultureInfo.InvariantCulture);
            string text = "  North-" + number;
            text = text + ",,SOUTH-";
            text = text + alternate;
            text = text + ",east-";
            text = text + number;
            text = text + ",  ";
            string trimmed = text.Trim();
            string[] parts = trimmed.Split(",", StringSplitOptions.None);
            string joined = string.Join("|", parts);
            string upper = joined.ToUpperInvariant();
            string replaced = upper.Replace("SOUTH", "S", StringComparison.Ordinal);
            string lower = replaced.ToLowerInvariant();
            int eastPosition = lower.IndexOf("|east-", StringComparison.Ordinal) + 1;
            checksum = checksum + trimmed.Length + parts.Length + joined.Length + lower.Length + eastPosition;
            if (string.Equals(parts[1], "", StringComparison.Ordinal) && string.Equals(parts[4], "", StringComparison.Ordinal))
                checksum = checksum + 1;
        }
        return checksum;
    }
}
