' Find a service code and platform, reorganise references, then filter a filename.
Dim found = RegexMatch("Next service AB12 at platform 4", "(?<service>[A-Z]{2}[0-9]+) at platform (?<platform>[0-9]+)")
If found <> Nothing Then
    Print ValueOr(found.Group("service"), "") & " uses platform " & ValueOr(found.Group("platform"), "")
End If

Print RegexReplace("AB12:4, CD34:7", "([A-Z]{2}[0-9]+):([0-9]+)", "$1 at platform $2")
Print GlobMatch("March-timetable.CSV", "*-timetable.csv", True)
