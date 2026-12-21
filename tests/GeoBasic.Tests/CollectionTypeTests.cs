using GeoBasic.Core;

internal static class CollectionTypeTests
{
    public static void StaticChecking()
    {
        string valid = """
            Enum Kind
                One
            End Enum
            Dim numbers As List(Of Double) = New List(Of Double)()
            numbers.Add(2)
            numbers.Insert(0, 1)
            numbers[0] = 3
            Dim found As Boolean = numbers.Contains(2)
            Dim index As Integer = numbers.IndexOf(2)
            Dim removed As Boolean = numbers.Remove(2)
            Dim array As Double[] = numbers.ToArray()
            Dim size As Integer = numbers.Count
            Dim map As Dictionary(Of Kind,List(Of Double)) = New Dictionary(Of Kind,List(Of Double))()
            map.Add(Kind.One, numbers)
            map[Kind.One] = numbers
            Dim keys As Kind[] = map.Keys()
            Dim values As List(Of Double)[] = map.Values()
            Dim present As Boolean = map.ContainsKey(Kind.One)
            Dim length As Integer? = ArrayLen(array)
            Dim absent As Integer? = ArrayLen(Nothing)
            Dim same As Boolean = absent = Nothing
            Dim propertyLength As Integer? = array.Len
            Dim strictLength As Integer = array.Len()
            Print ToInt(length)
            """;
        BasicEngine.Check(valid);

        var invalid = new (string Source, string Error)[]
        {
            ("Dim x As List", "type argument"),
            ("Dim x As Dictionary(Of String)", "type argument"),
            ("Dim x As Dictionary(Of Integer[],String)", "key type"),
            ("Dim x As List(Of Integer) = New List(Of String)()", "expects List"),
            ("Dim x = New List(Of Integer)(1)", "zero-argument"),
            ("Dim x = New List(Of Integer)()\nx.Add(\"bad\")", "expects Integer"),
            ("Dim x = New List(Of Integer)()\nx[\"bad\"] = 1", "index"),
            ("Dim x = New List(Of Integer)()\nx.Count = 1", "read-only"),
            ("Dim x = New List(Of Integer)()\nPrint x.Count()", "not a method"),
            ("Dim x = New Dictionary(Of String,Integer)()\nx[1] = 2", "key"),
            ("Dim x = New Dictionary(Of String,Integer)()\nx.Add(\"key\", \"bad\")", "expects Integer"),
            ("Print ArrayLen(3)", "array"),
            ("Dim x As Integer = ArrayLen(Nothing)", "expects Integer"),
            ("Dim x As Integer? = 4\nPrint x + 2", "does not accept"),
            ("Dim x As Integer[]\nx.Len = 2", "read-only")
        };
        foreach (var test in invalid)
        {
            try
            {
                BasicEngine.Check(test.Source);
                throw new InvalidOperationException($"Expected a type error for: {test.Source}");
            }
            catch (BasicException ex) when (ex.Message.Contains(test.Error, StringComparison.OrdinalIgnoreCase)) { }
        }
    }
}
