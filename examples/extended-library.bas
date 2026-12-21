' Run from the BasicLang project directory.

Dim timetable As CsvTable = ReadCsv("examples/data/service-times.csv")
Dim intervals = New Double[0]

For i As Integer = 1 To CsvRows(timetable) - 1
    Dim departure As DateTime = ParseDateTime(CsvCell(timetable, i, 1))
    Dim arrival As DateTime = ParseDateTime(CsvCell(timetable, i, 2))
    Dim elapsed As Duration = arrival - departure
    Dim minutes = TotalMinutes(elapsed)
    intervals = ArrayAppend(intervals, minutes)
    Print CsvCell(timetable, i, 0) & ": " & ToStr(minutes) & " minutes"
Next i

Print "Total minutes: " & ToStr(Sum(intervals))
Print "Average minutes: " & ToStr(Average(intervals))

Dim report As JsonValue = JsonObject()
report = JsonSet(report, "services", JsonFromInt(intervals.Length))
report = JsonSet(report, "averageMinutes", JsonFromDbl(Average(intervals)))
Print JsonText(report)
