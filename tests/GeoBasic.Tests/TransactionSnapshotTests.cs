using GeoBasic.Core;

internal static class TransactionSnapshotTests
{
    internal static void Run()
    {
        var span = new SourceSpan(1, 1);
        var syntax = Parser.Parse("""
            Class Node
                Public Number As Integer
                Public Link As Node
            End Class
            """);
        TypeChecker.Check(syntax);
        var layout = new Interpreter.ObjectLayout(syntax.Classes);
        var node = new Interpreter.ObjectInstance(layout, _ => null);
        var other = new Interpreter.ObjectInstance(layout, _ => null);
        var pairOnly = new Interpreter.ObjectInstance(layout, _ => null);
        node.AssignFieldVm(0, VmValue.FromInteger(42));
        node.AtSlot(1).Assign(node); // Self-cycle.
        other.AssignFieldVm(0, VmValue.FromInteger(17));
        pairOnly.AssignFieldVm(0, VmValue.FromInteger(23));
        var number = node.AtSlot(0);

        var integers = BasicArray.CreateDefaultVmArray("Integer", 2, _ => 0L, span);
        integers.WriteIntegerAt(0, long.MinValue);
        var integerAddress = integers.ElementAt(0, span);
        var strings = BasicArray.CreateDefaultVmArray("String", 1, _ => string.Empty, span);
        strings.AssignVmValueAt(0, VmValue.FromObject("original"));
        var stringAddress = strings.ElementAt(0, span);
        var objects = BasicArray.CreateObjectDefaultArray("Node", 1, span);
        objects.WriteObjectAt(0, node);
        var objectAddress = objects.ElementAt(0, span);

        var list = new BasicList("Node");
        list.Invoke("Add", [node], span);
        list.Invoke("Add", [other], span);
        var listAddress = list.ElementAt(0, span);
        var dictionary = new BasicDictionary("String", "Node");
        dictionary.Set("first", node, span);
        dictionary.Set("second", other, span);
        var dictionaryAddress = dictionary.ElementAt("first", span);
        var pair = new BasicKeyValuePair("String", "Node", "hidden", pairOnly);

        BasicRecord MakeRecord(long value, Interpreter.ObjectInstance item)
        {
            var record = new BasicRecord("Payload");
            record.Fields.Add("Count", new Cell("Integer", value));
            record.Fields.Add("Item", new Cell("Node", item));
            return record;
        }

        var recordCell = new Cell("Payload", MakeRecord(9, node));
        var originalRecord = (BasicRecord)recordCell.Value!;
        var recordField = originalRecord.Fields["Count"];
        var root = new Cell("Node", node);
        var snapshot = TransactionSnapshot.Capture([
            root, new Cell("Integer[]", integers), integerAddress,
            new Cell("String[]", strings), new Cell("Node[]", objects),
            new Cell("List(Of Node)", list), new Cell("Dictionary(Of String,Node)", dictionary),
            new Cell("KeyValuePair(Of String,Node)", pair), recordCell
        ]);

        root.Assign(other);
        node.WritePrimitiveFieldBits(0, 100);
        node.AtSlot(1).Assign(other);
        other.AtSlot(0).Assign(101L);
        pairOnly.AtSlot(0).Assign(102L);
        integers.AssignVmValueAt(0, VmValue.FromInteger(103));
        integerAddress.Assign(104L);
        strings.AssignVmValueAt(0, VmValue.FromObject("changed"));
        objects.WriteObjectAt(0, other);
        listAddress.Assign(other);
        list.Invoke("RemoveAt", [0L], span);
        list.Invoke("Clear", [], span);
        list.Invoke("Add", [other], span);
        dictionary.Set("first", other, span);
        dictionary.Invoke("Remove", ["first"], span);
        dictionary.Set("third", other, span);
        dictionary.Set("first", other, span);
        recordCell.Assign(MakeRecord(105, other));

        snapshot.Restore();

        Require(ReferenceEquals(root.Value, node) && ReferenceEquals(node.AtSlot(0), number) && Equals(number.Value, 42L),
            "Rollback lost an object or primitive field identity.");
        Require(ReferenceEquals(node.AtSlot(1).Value, node) && Equals(other.AtSlot(0).Value, 17L),
            "Rollback did not restore cyclic and shared references.");
        Require(Equals(pairOnly.AtSlot(0).Value, 23L), "Rollback missed an object reachable only through a key-value pair.");
        Require(ReferenceEquals(integerAddress, integers.ElementAt(0, span)) && Equals(integerAddress.Value, long.MinValue),
            "Rollback lost compact primitive array backing or its stable address.");
        Require(ReferenceEquals(stringAddress, strings.ElementAt(0, span)) && Equals(stringAddress.Value, "original"),
            "Rollback lost compact string array backing or its stable address.");
        Require(ReferenceEquals(objectAddress, objects.ElementAt(0, span)) && ReferenceEquals(objectAddress.Value, node),
            "Rollback lost compact object array backing or its stable address.");
        Require(list.Count == 2 && ReferenceEquals(list.ElementAt(0, span), listAddress) &&
            ReferenceEquals(listAddress.Value, node) && ReferenceEquals(list.ElementAt(1, span).Value, other),
            "Rollback lost list entry identity or order.");
        Require(dictionary.Count == 2 && dictionary.Entries.Select(entry => entry.Key).SequenceEqual(new object[] { "first", "second" }) &&
            ReferenceEquals(dictionary.ElementAt("first", span), dictionaryAddress) && ReferenceEquals(dictionaryAddress.Value, node),
            "Rollback lost dictionary entry identity or insertion order.");
        Require(ReferenceEquals(recordCell.Value, originalRecord) && ReferenceEquals(originalRecord.Fields["Count"], recordField) &&
            Equals(recordField.Value, 9L) && ReferenceEquals(originalRecord.Fields["Item"].Value, node),
            "Rollback lost the original record or its field storage.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
