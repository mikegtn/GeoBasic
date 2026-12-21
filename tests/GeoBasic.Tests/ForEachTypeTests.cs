using GeoBasic.Core;

internal static class ForEachTypeTests
{
    public static void StaticChecking()
    {
        const string valid = """
            Dim numbers = New Integer[2]
            For Each item As Double In numbers
                Print item
            Next item
            Dim names = New List(Of String)()
            For Each name In names
                Print name.Len()
            Next
            Dim lookup = New Dictionary(Of String,Integer)()
            For Each entry As KeyValuePair(Of String,Integer) In lookup
                Dim key As String = entry.Key
                Dim value As Integer = entry.Value
            Next entry
            Dim item As Integer = 42
            Print item
            """;
        BasicEngine.Check(valid);
        var invalid = new (string Source, string Error)[]
        {
            ("For Each item In 3\nPrint item\nNext", "For Each requires"),
            ("Dim values = New Integer[1]\nFor Each item As String In values\nNext", "For Each variable"),
            ("Dim values = New Integer[1]\nFor Each item In values\nNext other", "Expected Next item"),
            ("Dim values = New Integer[1]\nFor Each item In values\nNext\nPrint item", "Unknown variable"),
            ("Dim map = New Dictionary(Of String,Integer)()\nFor Each entry In map\nentry.Value = 3\nNext", "read-only"),
            ("Dim map = New Dictionary(Of String,Integer)()\nFor Each entry In map\nentry.Key = \"changed\"\nNext", "read-only"),
            ("Dim entry = New KeyValuePair(Of String,Integer)()", "cannot be constructed")
        };
        foreach (var item in invalid)
        {
            try
            {
                BasicEngine.Check(item.Source);
                throw new InvalidOperationException($"Expected For Each diagnostic: {item.Source}");
            }
            catch (BasicException error) when (error.Message.Contains(item.Error, StringComparison.OrdinalIgnoreCase)) { }
        }
    }
}
