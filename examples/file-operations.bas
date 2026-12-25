' Work with files and folders in the same way on Windows and Linux.
Dim work = CreateTempDirectory()
Dim inbox = work.JoinPath("inbox")
Dim archive = work.JoinPath("archive").JoinPath("2026")
CreateDirectory(inbox)
CreateDirectory(archive)

WriteText(inbox.JoinPath("bristol.csv"), "station,platforms" & CharFromCode(10) & "Bristol Temple Meads,13")
WriteText(inbox.JoinPath("notes.txt"), "Check the platform count")

' Search by name, including subfolders.
For Each file In work.ListFiles("*.csv", True)
    Print file.FileName() & " is in " & file.ParentDirectory().FileName()
    CopyFile(file, archive.JoinPath(file.FileName()))
Next file

' Protect a file, then see that a deletion is refused until the protection is removed.
Dim kept = archive.JoinPath("bristol.csv")
kept.Writable(False)
Try
    DeleteFile(kept)
Catch problem
    Print "Still there: " & ToStr(kept.FileExists())
End Try
kept.Writable(True)

' Rename a file, and replace its contents in one step so a crash cannot leave half a file.
Dim report = RenameFile(inbox.JoinPath("notes.txt"), "report.txt")
Dim draft = CreateTempFile(inbox)
WriteText(draft, "Platform count confirmed")
draft.ReplaceFile(report)
Print ReadText(report)
Print "Changed today: " & ToStr(report.DateModified() > UtcNow() - Hours(24))

DeleteDirectory(work, True)
Print "Work folder left: " & ToStr(work.DirectoryExists())
