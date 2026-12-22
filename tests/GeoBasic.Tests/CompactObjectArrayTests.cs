using GeoBasic.Core;

internal static class CompactObjectArrayTests
{
    internal static void StorageIdentity()
    {
        var syntax = Parser.Parse("Class Item\nEnd Class\n");
        TypeChecker.Check(syntax);
        var layout = new Interpreter.ObjectLayout(syntax.Classes);
        var item = new Interpreter.ObjectInstance(layout, _ => null);
        var other = new Interpreter.ObjectInstance(layout, _ => null);
        var span = new SourceSpan(4, 7) { SourceName = "object-array.bas" };
        var array = BasicArray.CreateObjectDefaultArray("Item", 2, span);

        Require(array.Length == 2 && array.Values.All(value => value is null));
        var address = array.ElementAt(0, span);
        Require(ReferenceEquals(address, array.ElementAt(0, span)));
        array.WriteObjectAt(0, item);
        Require(ReferenceEquals(address.Value, item) && ReferenceEquals(array.ReadObjectAt(0), item));
        address.AssignVmValue(VmValue.FromObject(other));
        Require(ReferenceEquals(array.ReadObjectAt(0), other));
        var copy = BasicArray.FromValues("Item", array.Values.ToArray(), span);
        array.AssignVmValueAt(0, default);
        Require(address.Value is null && ReferenceEquals(copy.ReadObjectAt(0), other));

        try
        {
            array.CheckIndex(2, span);
            throw new InvalidOperationException("Expected object array bounds check.");
        }
        catch (BasicException error)
        {
            Require(error.Message == "Array index 2 is out of bounds for length 2." && error.Span == span);
        }
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Compact object array storage lost value or address identity.");
    }
}
