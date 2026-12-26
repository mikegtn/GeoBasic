using GeoBasic.Core;

/// <summary>File system routines and Watch on the running operating system, from source and bytecode.</summary>
internal static class FileOperationTests
{
    internal static void RunAll()
    {
        ListingAndSearching();
        MovingAndCopying();
        ReplacingFiles();
        Deleting();
        ProtectedFiles();
        TemporaryFiles();
        PathsAndLocations();
        DatesAndAccessRights();
        UnixModesAndLinks();
        Failures();
        Transactions();
        Watching();
        WatchBinding();
    }

    public static void ListingAndSearching() => Check("""
        CreateDirectory(root & "/b/deep")
        CreateDirectory(root & "/a")
        WriteText(root & "/one.CSV", "1")
        WriteText(root & "/one.txt", "1")
        WriteText(root & "/.hidden", "1")
        WriteText(root & "/b/two.csv", "2")
        WriteText(root & "/b/deep/three.csv", "3")
        Show(root.ListDirectories())
        Show(root.ListFiles())
        Show(root.ListFiles("*.csv"))
        Show(ListFiles(root, "*.csv", False))
        Show(ListFiles(root, "*.csv", True))
        Show(ListFiles(root, "t?o.*", True))
        Show(ListDirectories(root, "d*", True))
        Show(ListDirectories(root, "*", True))
        Show(ListFiles(root, "*.pdf", True))

        Sub Show(paths As String[])
            Dim text = ""
            For Each path In paths
                text = text & " " & Relative(path)
            Next path
            Print Trim(text)
        End Sub
        """, "/a /b\n/.hidden /one.CSV /one.txt\n/one.CSV\n/one.CSV\n/b/deep/three.csv /b/two.csv /one.CSV\n/b/two.csv\n/b/deep\n/a /b /b/deep\n");

    public static void MovingAndCopying() => Check("""
        CreateDirectory(root & "/b")
        CreateDirectory(root & "/a/inner")
        WriteText(root & "/one.txt", "1")
        MoveFile(root & "/one.txt", root & "/a/two.txt")
        Print FileExists(root & "/one.txt")
        Print ReadText(root & "/a/two.txt")

        Dim renamed = RenameFile(root & "/a/two.txt", "three.txt")
        Print Relative(renamed)
        Print renamed = FullPath(root & "/a/three.txt")
        Print Relative(renamed.RenameFile("Three.TXT"))
        Print Relative(ListFiles(root & "/a")[0])

        WriteText(root & "/new.txt", "new")
        MoveFile(root & "/new.txt", root & "/a/Three.TXT", True)
        Print ReadText(root & "/a/Three.TXT")
        Print FileExists(root & "/new.txt")

        MoveDirectory(root & "/a", root & "/b/moved")
        Print DirectoryExists(root & "/a")
        Print DirectoryExists(root & "/b/moved/inner")
        Print Relative(RenameDirectory(root & "/b/moved/", "Final"))
        Print Relative(RenameDirectory(root & "/b/Final", "final"))

        CopyFile(root & "/b/final/Three.TXT", root & "/copy.txt")
        WriteText(root & "/copy.txt", "changed")
        Print ReadText(root & "/b/final/Three.TXT")
        CopyFile(root & "/copy.txt", root & "/b/final/Three.TXT", True)
        CopyDirectory(root & "/b", root & "/c")
        Print ReadText(root & "/c/final/Three.TXT")
        Print DirectoryExists(root & "/c/final/inner")
        Print ReadText(root & "/b/final/Three.TXT")
        """,
        "False\n1\n/a/three.txt\nTrue\n/a/Three.TXT\n/a/Three.TXT\nnew\nFalse\nFalse\nTrue\n/b/Final\n/b/final\nnew\nchanged\nTrue\nchanged");

    public static void ReplacingFiles()
    {
        const string program = """
            Dim report = root & "/report.txt"
            Dim draft = CreateTempFile(root)
            WriteText(draft, "new")
            draft.ReplaceFile(report)
            Print ReadText(report)
            Print ListFiles(root).Length
            """;
        Check(program, "new\n1");
        Check("WriteText(root & \"/report.txt\", \"old and longer\")\n" + program, "new\n1");
        if (!OperatingSystem.IsWindows())
            InDirectory(root =>
            {
                var report = Path.Combine(root, "report.txt");
                File.WriteAllText(report, "old");
                SetMode(report, "664");
                Run(root, program);
                RequireMode(report, "664");
            });
    }

    public static void Deleting() => Check("""
        WriteText(root & "/one.txt", "1")
        DeleteFile(root & "/one.txt")
        Print FileExists(root & "/one.txt")
        CreateDirectory(root & "/empty")
        root.ListDirectories()[0].DeleteDirectory()
        Print DirectoryExists(root & "/empty")

        CreateDirectory(root & "/full/inner")
        WriteText(root & "/full/inner/file.txt", "kept")
        Try
            DeleteDirectory(root & "/full")
        Catch problem
            Print InStr(problem.Message, "is not empty") > 0
        End Try
        Print ReadText(root & "/full/inner/file.txt")
        DeleteDirectory(root & "/full", True)
        Print DirectoryExists(root & "/full")
        """, "False\nFalse\nTrue\nkept\nFalse");

    // A file that is not Writable must be made Writable before it is deleted or replaced.
    public static void ProtectedFiles() => Check("""
        CreateDirectory(root & "/folder/inner")
        Dim first = root & "/folder/a.txt"
        Dim kept = root & "/folder/inner/kept.txt"
        Dim fresh = root & "/folder/inner/new.txt"
        WriteText(first, "first")
        WriteText(kept, "kept")
        WriteText(fresh, "new")
        kept.Writable(False)
        Try
            DeleteFile(kept)
        Catch problem
            Print InStr(problem.Message, "Writable(True)") > 0
        End Try
        Try
            MoveFile(fresh, kept, True)
        Catch problem
            Print InStr(problem.Message, "Writable(True)") > 0
        End Try
        Try
            CopyFile(fresh, kept, True)
        Catch problem
            Print InStr(problem.Message, "Writable(True)") > 0
        End Try
        Try
            ReplaceFile(fresh, kept)
        Catch problem
            Print InStr(problem.Message, "Writable(True)") > 0
        End Try
        Try
            DeleteDirectory(root & "/folder", True)
        Catch problem
            Print InStr(problem.Message, "kept.txt") > 0
        End Try
        Print ReadText(first) & " " & ReadText(kept) & " " & ReadText(fresh)

        ' Moving and copying keep the protection with the file.
        Dim renamed = RenameFile(kept, "moved.txt")
        Print renamed.Writable()
        CopyFile(renamed, kept)
        Print kept.Writable()
        kept.Writable(True)
        renamed.Writable(True)
        MoveFile(fresh, renamed, True)
        Print ReadText(renamed)
        DeleteDirectory(root & "/folder", True)
        Print DirectoryExists(root & "/folder")
        """, "True\nTrue\nTrue\nTrue\nTrue\nfirst kept new\nFalse\nFalse\nnew\nFalse");

    public static void TemporaryFiles()
    {
        Check("""
            Dim file = CreateTempFile()
            Dim folder = CreateTempDirectory()
            Print FileSize(file)
            Print file = FullPath(file)
            Print ParentDirectory(file) = TempDirectory()
            Print ListFiles(folder).Length
            Print file <> CreateTempFile(folder)
            Print ListFiles(folder).Length
            Print DirectoryExists(CreateTempDirectory(folder))
            Print folder.ListDirectories().Length
            Print file.Readable() And file.Writable() And folder.Writable()
            DeleteFile(file)
            DeleteDirectory(folder, True)
            """, "0\nTrue\nTrue\n0\nTrue\n1\nTrue\n1\nTrue");
        InDirectory(root =>
        {
            Run(root, "CreateTempFile(root)\nCreateTempDirectory(root)");
            RequireMode(Directory.GetFiles(root)[0], "600");
            RequireMode(Directory.GetDirectories(root)[0], "700");
        });
    }

    public static void PathsAndLocations()
    {
        Check("""
            Transaction
                Dim path = JoinPath("data", "north").JoinPath("report.final.csv")
                Print Replace(path, CharFromCode(92), "/")
                Print path.FileName() & " " & path.FileExtension()
                Print Replace(path.ParentDirectory(), CharFromCode(92), "/")
                Print FileName("data/north/") & " " & ParentDirectory("data/")
                Print "[" & ParentDirectory("report.csv") & FileExtension("README") & JoinPath("", "x") & "]"
                Print "[" & ParentDirectory(FullPath("/")) & "]"
                Print JoinPath("data", "/report.csv").FileName()
                Print CurrentDirectory() = FullPath(".")
                Print FullPath(HomeDirectory()) = HomeDirectory() And FullPath(TempDirectory()) = TempDirectory()
                Print FullPath(DocumentsDirectory()) = DocumentsDirectory() And FullPath(AppDataDirectory()) = AppDataDirectory()
            End Transaction
            """, "data/north/report.final.csv\nreport.final.csv .csv\ndata/north\nnorth \n[x]\n[]\nreport.csv\nTrue\nTrue\nTrue");
    }

    public static void DatesAndAccessRights()
    {
        Check("""
            Dim started = UtcNow() - Seconds(5)
            Dim file = root & "/file.txt"
            WriteText(file, "text")
            Print file.DateModified() > started And file.DateModified() < UtcNow() + Seconds(5)
            Print file.DateCreated() > started And root.DateCreated() < UtcNow() + Seconds(5)
            Print root.DateModified() > started

            Print file.Readable() And file.Writable() And root.Readable() And root.Writable()
            file.Readable(True)
            root.Writable(True)
            file.Writable(False)
            Print file.Writable()
            Print file.Readable()
            Writable(file, True)
            Print Writable(file)
            Print Readable(root & "/missing") Or Writable(root & "/missing") Or Readable("")
            """, "True\nTrue\nTrue\nTrue\nFalse\nTrue\nTrue\nFalse");
        InDirectory(root =>
        {
            var file = Path.Combine(root, "file.txt");
            File.WriteAllText(file, "text");
            File.SetLastWriteTimeUtc(file, new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc));
            Require(Run(root, "Print FormatDateTime((root & \"/file.txt\").DateModified(), \"yyyy-MM-dd HH:mm:ss\")") == "2020-02-03 04:05:06",
                "DateModified did not return the file's date in UTC.");
            if (!OperatingSystem.IsWindows())
                return;
            Run(root, "Writable(root & \"/file.txt\", False)");
            Require(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly), "The read-only setting was not used.");
            ExpectError(() => Run(root, "Readable(root & \"/file.txt\", False)"), "Windows", "Readable(False)");
            ExpectError(() => Run(root, "Writable(root, False)"), "Windows", "Writable(False) on a directory");
            Run(root, "Writable(root & \"/file.txt\", True)");
            Require(!File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly), "The read-only setting was not removed.");
        });
    }

    public static void UnixModesAndLinks()
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsJunctionsAndDirectoryAttributes();
            return;
        }

        // Taking a right away takes it from everyone. Giving it back does not open a private file to others.
        foreach (var (before, change, after) in new[]
        {
            ("644", "Writable(file, False)", "444"),
            ("664", "Writable(file, False)", "444"),
            ("444", "Writable(file, True)", "644"),
            ("666", "Readable(file, False)", "222"),
            ("044", "Readable(file, False)", "000"),
            ("000", "Readable(file, True)", "400"),
            ("600", "Readable(file, True)", "600")
        })
            InDirectory(root =>
            {
                var file = Path.Combine(root, "file.txt");
                File.WriteAllText(file, "text");
                SetMode(file, before);
                Run(root, "Dim file = root & \"/file.txt\"\n" + change);
                RequireMode(file, after);
            });

        InDirectory(root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "outside"));
            Directory.CreateDirectory(Path.Combine(root, "folder"));
            var target = Path.Combine(root, "outside", "target.txt");
            File.WriteAllText(target, "text");
            SetMode(target, "444");
            SetMode(Path.Combine(root, "folder"), "750");
            // This link leads back to the directory that holds it.
            Directory.CreateSymbolicLink(Path.Combine(root, "folder", "loop"), Path.Combine(root, "folder"));
            Directory.CreateSymbolicLink(Path.Combine(root, "folder", "directory"), Path.Combine(root, "outside"));
            File.CreateSymbolicLink(Path.Combine(root, "folder", "file"), target);
            File.CreateSymbolicLink(Path.Combine(root, "folder", "broken"), Path.Combine(root, "absent"));
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), Path.Combine(root, "outside"));
            File.CreateSymbolicLink(Path.Combine(root, "fileLink"), target);
            Require(Run(root, """
                Print ListDirectories(root & "/folder", "*", True).Length
                Print ListFiles(root & "/folder", "*", True).Length
                CopyDirectory(root & "/folder", root & "/copy")
                Print ReadText(root & "/copy/file")
                """) == "2\n2\ntext", "Links were followed while searching or copying.");
            RequireMode(Path.Combine(root, "copy"), "750");
            Require(new DirectoryInfo(Path.Combine(root, "copy", "directory")).LinkTarget is not null, "A link was copied as a directory.");
            Run(root, """
                DeleteFile(root & "/folder/broken")
                DeleteDirectory(root & "/link")
                DeleteDirectory(root & "/folder", True)
                DeleteDirectory(root & "/copy", True)
                Writable(root & "/fileLink", True)
                DeleteFile(root & "/fileLink")
                """);
            Require(File.ReadAllText(target) == "text", "Deleting links changed their target.");
            RequireMode(target, "644");
            Require(Directory.GetFileSystemEntries(root).Length == 1, "The links were not all deleted.");
        });
    }

    // Windows needs a privilege to create symbolic links, but not junctions.
    private static void WindowsJunctionsAndDirectoryAttributes() => InDirectory(root =>
    {
        var target = Path.Combine(root, "outside", "target.txt");
        Directory.CreateDirectory(Path.Combine(root, "outside"));
        Directory.CreateDirectory(Path.Combine(root, "folder", "marked"));
        File.WriteAllText(target, "text");
        File.SetAttributes(Path.Combine(root, "folder", "marked"), FileAttributes.Directory | FileAttributes.ReadOnly);
        foreach (var link in new[] { "junction", @"folder\junction" })
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                ["/c", "mklink", "/J", Path.Combine(root, link), Path.Combine(root, "outside")]) { RedirectStandardOutput = true })!;
            process.WaitForExit();
            Require(process.ExitCode == 0, "Windows did not create a junction for the test.");
        }
        Require(Run(root, """
            Print ListDirectories(root & "/folder", "*", True).Length
            Print ListFiles(root & "/folder", "*", True).Length
            Print Writable(root & "/folder/marked")
            DeleteDirectory(root & "/junction")
            DeleteDirectory(root & "/folder", True)
            """) == "2\n0\nTrue", "A junction was followed.");
        Require(File.ReadAllText(target) == "text" && Directory.GetFileSystemEntries(root).Length == 1, "Deleting junctions changed their target.");
    });

    public static void Failures()
    {
        foreach (var (call, expected) in new[]
        {
            ("DeleteFile(root & \"/missing.txt\")", "missing.txt"),
            ("DeleteFile(root & \"/folder\")", "is a directory"),
            ("DeleteFile(\"\")", "empty"),
            ("DeleteDirectory(root & \"/file.txt\")", "is a file"),
            ("DeleteDirectory(root & \"/missing\")", "missing"),
            // Both guards apply before the contents are considered, so these calls leave the contents out.
            ("DeleteDirectory(\".\")", "current directory"),
            ("DeleteDirectory(FullPath(\"/\"))", "root directory"),
            ("ListDirectories(root & \"/missing\")", "missing"),
            ("ListFiles(root, \"folder/*\")", "pattern"),
            ("ListFiles(root, \"\")", "pattern"),
            ("CopyFile(root & \"/missing.txt\", root & \"/new.txt\")", "missing.txt"),
            ("CopyFile(root & \"/file.txt\", root & \"/other.txt\")", "already exists"),
            ("CopyFile(root & \"/file.txt\", root & \"/file.txt\", True)", "itself"),
            ("CopyDirectory(root & \"/folder\", root & \"/second\")", "already exists"),
            ("CopyDirectory(root & \"/folder\", root & \"/folder/inside\")", "itself"),
            ("MoveFile(root & \"/missing.txt\", root & \"/new.txt\")", "missing.txt"),
            ("MoveFile(root & \"/file.txt\", root & \"/other.txt\")", "already exists"),
            ("MoveFile(root & \"/file.txt\", root & \"/other.txt\", False)", "already exists"),
            ("MoveFile(root & \"/file.txt\", root & \"/folder\", True)", "is a directory"),
            ("MoveFile(root & \"/folder\", root & \"/new\")", "is a directory"),
            ("MoveFile(root & \"/file.txt\", root & \"/absent/file.txt\")", "MoveFile"),
            ("MoveDirectory(root & \"/file.txt\", root & \"/new\")", "is a file"),
            ("MoveDirectory(root & \"/folder\", root & \"/second\")", "already exists"),
            ("MoveDirectory(root & \"/folder\", root & \"/file.txt\")", "already exists"),
            ("MoveDirectory(root & \"/folder\", root & \"/folder/inside\")", "itself"),
            ("RenameFile(root & \"/file.txt\", \"other.txt\")", "already exists"),
            ("RenameFile(root & \"/file.txt\", \"file.txt\")", "already exists"),
            ("RenameFile(root & \"/file.txt\", \"folder/file.txt\")", "plain name"),
            ("RenameFile(root & \"/file.txt\", \"folder\\file.txt\")", "plain name"),
            ("RenameFile(root & \"/file.txt\", \"..\")", "plain name"),
            ("RenameFile(root & \"/file.txt\", \"\")", "plain name"),
            ("RenameDirectory(root & \"/file.txt\", \"new\")", "is a file"),
            ("RenameDirectory(root & \"/folder\", \"second\")", "already exists"),
            ("ReplaceFile(root & \"/file.txt\", root & \"/folder/file.txt\")", "same directory"),
            ("ReplaceFile(root & \"/file.txt\", root & \"/file.txt\")", "another file"),
            ("CreateTempFile(root & \"/missing\")", "missing"),
            ("CreateTempDirectory(root & \"/missing\")", "missing"),
            ("Print ToStr(DateModified(root & \"/missing.txt\"))", "missing.txt"),
            ("Print ToStr(DateCreated(root & \"/missing.txt\"))", "missing.txt"),
            ("Readable(root & \"/missing.txt\", True)", "missing.txt"),
            ("Writable(root & \"/missing.txt\", False)", "missing.txt"),
            ("StopWatching(\"\")", "StopWatching")
        })
            ExpectUnchanged(call, expected);

        // Windows drops dots and spaces at the end of a name, which would reach a different file.
        if (OperatingSystem.IsWindows())
            foreach (var call in new[] { "DeleteFile(root & \"/file.txt.\")", "RenameFile(root & \"/file.txt\", \"new. \")",
                "Writable(root & \"/file.txt \", False)", "MoveFile(root & \"/file.txt\", root & \"/new./x.txt\")" })
                ExpectUnchanged(call, "dot or space");

        foreach (var call in new[]
        {
            "ListDirectories()", "ListFiles(\"a\", True)", "MoveFile(\"a\")", "MoveFile(\"a\", \"b\", 1)", "RenameFile(\"a\", True)",
            "DeleteFile(\"a\", True)", "DeleteDirectory(\"a\", \"b\")", "CreateTempFile(1)", "Readable(1)", "HomeDirectory(1)",
            "Writable(\"a\", \"b\")", "Print Writable(\"a\", True)", "Print DeleteFile(\"a\")", "Dim text As String = Readable(\"a\")"
        })
            ExpectError(() => BasicEngine.Check(call), "", call);

        static void ExpectUnchanged(string call, string expected) => InDirectory(root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "folder"));
            Directory.CreateDirectory(Path.Combine(root, "second"));
            File.WriteAllText(Path.Combine(root, "file.txt"), "file");
            File.WriteAllText(Path.Combine(root, "other.txt"), "other");
            ExpectError(() => Run(root, call), expected, call);
            Require(Directory.GetFileSystemEntries(root).Length == 4 &&
                File.ReadAllText(Path.Combine(root, "file.txt")) == "file" &&
                File.ReadAllText(Path.Combine(root, "other.txt")) == "other", $"{call} changed files before failing.");
        });
    }

    public static void Transactions()
    {
        foreach (var call in new[]
        {
            "ListFiles(root)", "ListDirectories(root)", "CopyFile(root, root)", "CopyDirectory(root, root)", "MoveFile(root, root, True)",
            "MoveDirectory(root, root)", "RenameFile(root, \"x\")", "RenameDirectory(root, \"x\")", "ReplaceFile(root, root)",
            "DeleteFile(root)", "DeleteDirectory(root)", "CreateTempFile()", "CreateTempFile(root)", "CreateTempDirectory()",
            "CreateTempDirectory(root)", "root.DateCreated()", "root.DateModified()", "root.Readable()", "root.Readable(True)",
            "root.Writable()", "root.Writable(True)", "root.Watch(Relative)", "StopWatching(root)"
        })
            InDirectory(root =>
            {
                ExpectError(() => Run(root, $"Transaction\n{call}\nEnd Transaction"), "Transaction", call);
                Require(Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length == 0, $"{call} ran in a Transaction.");
            });
    }

    public static void Watching()
    {
        // Every kind of change reaches the handler, and one made while the program is busy is kept for it.
        Check("""
            Sub Changed(path As String)
                Print path.FileName() & " " & ToStr(path.FileExists())
            End Sub
            WriteText(root & "/changed.txt", "1")
            WriteText(root & "/deleted.txt", "1")
            WriteText(root & "/same.txt", "1")
            root.Watch(Changed, 0.5)
            WriteText(root & "/changed.txt", "22")
            WriteText(root & "/created.txt", "1")
            DeleteFile(root & "/deleted.txt")
            Transaction
                Print "main"
            End Transaction
            """, "main\nchanged.txt True\ncreated.txt True\ndeleted.txt False");

        // A file need not exist yet. The handler can stop a watch that has no timeout, and change the files it is told about.
        Check("""
            Class Inbox
                Public Seen As Integer
                Public Sub Arrived(path As String)
                    Me.Seen = Me.Seen + 1
                    If path.FileExists() Then
                        Print ReadText(path)
                        DeleteFile(path)
                        Return
                    End If
                    Print Me.Seen
                    StopWatching(path)
                End Sub
            End Class
            Dim inbox = New Inbox()
            Watch(root & "/later.txt", inbox.Arrived)
            WriteText(root & "/later.txt", "arrived")
            """, "arrived\n2");

        // Entries inside subdirectories are only watched on request. Those of a subdirectory that arrives are reported too.
        const string tree = """
            Sub Changed(path As String)
                Print path.ParentDirectory().FileName() & "/" & path.FileName() & " " & ToStr(path.FileExists())
            End Sub
            Sub Edit(root As String)
                WriteText(root & "/old/deep/changed.txt", "22")
                CreateDirectory(root & "/top")
                CreateDirectory(root & "/top/new")
                WriteText(root & "/top/new/created.txt", "1")
                DeleteFile(root & "/old/deleted.txt")
            End Sub
            CreateDirectory(root & "/old/deep")
            WriteText(root & "/old/deep/changed.txt", "1")
            WriteText(root & "/old/deleted.txt", "1")

            """;
        const string everything = "deep/changed.txt True\nold/deleted.txt False\n{0}/top False\ntop/new False\nnew/created.txt True";
        foreach (string options in new[] { "0.5, True", "Seconds(0.5), 1 = 1" })
            InDirectory(root => Require(Run(root, tree + $"root.Watch(Changed, {options})\nEdit(root)") ==
                string.Format(everything, Path.GetFileName(root)), options));
        foreach (string options in new[] { "0.5", "0.5, False" })
            InDirectory(root => Require(Run(root, tree + $"Watch(root, Changed, {options})\nEdit(root)") ==
                $"{Path.GetFileName(root)}/top False", options));
        // Without a timeout, the option takes its place.
        InDirectory(root => Require(Run(root, tree.Replace("    Print path", "    StopWatching(path.ParentDirectory().ParentDirectory().ParentDirectory())\n    Print path") +
            "Watch(root, Changed, True)\nWriteText(root & \"/old/deep/changed.txt\", \"22\")") == "deep/changed.txt True", "no timeout"));
        // A link to a directory is an entry like any other. Following one could go round in a circle.
        if (!OperatingSystem.IsWindows())
            InDirectory(root =>
            {
                var inside = Directory.CreateDirectory(Path.Combine(root, "inside"));
                Directory.CreateSymbolicLink(Path.Combine(inside.FullName, "round"), root);
                Require(Run(root, "Sub Changed(path As String)\nPrint path.FileName()\nEnd Sub\nroot.Watch(Changed, 0.5, True)\n" +
                    "WriteText(root & \"/inside/a.txt\", \"1\")") == "a.txt", "link");
            });

        // It ends quietly when nothing happens, and a failing handler ends it at once.
        Check("""
            Sub Changed(path As String)
                Throw "handler failed"
            End Sub
            Watch(root, Changed, Seconds(0.2))
            Print "started"
            """, "started");
        InDirectory(root => ExpectError(() => Run(root, """
            Sub Changed(path As String)
                Throw "handler failed"
            End Sub
            Watch(root, Changed)
            WriteText(root & "/file.txt", "1")
            """), "handler failed", "Watch"));
        foreach (var (call, expected) in new[]
        {
            ("Watch(root & \"/absent/file.txt\", Changed)", "absent"), ("Watch(root, Changed, 0)", "Watch timeout"),
            ("Watch(root, Changed, -1.5)", "Watch timeout"), ("Watch(\"\", Changed)", "empty")
        })
            InDirectory(root => ExpectError(() => Run(root, $"Sub Changed(path As String)\nEnd Sub\n{call}"), expected, call));
    }

    public static void WatchBinding()
    {
        // The handler can belong to a module, and a program's own Watch keeps its meaning.
        InDirectory(root =>
        {
            var folder = root.Replace('\\', '/');
            File.WriteAllText(Path.Combine(root, "Folders.bas"), """
                Module Folders
                Sub Seen(path As String)
                    Print "module " & path.FileName()
                End Sub
                Sub Begin(folder As String)
                    folder.Watch(Seen, 0.5)
                    Watch(folder, Folders.Seen, 0.5)
                End Sub
                End Module
                """.Replace("Folders.Seen", "Seen"));
            var program = Path.Combine(root, "program.bas");
            Directory.CreateDirectory(Path.Combine(root, "inbox"));
            File.WriteAllText(program, $"""
                Import Folders
                Folders.Begin("{folder}/inbox")
                Watch("{folder}/inbox", Folders.Seen, 0.5)
                WriteText("{folder}/inbox/" & ToStr(ListFiles("{folder}/inbox").Length) & ".txt", "1")
                """);
            BasicEngine.CompileFile(program, Path.ChangeExtension(program, ".blc"));
            foreach (var (path, name) in new[] { (program, "0"), (Path.ChangeExtension(program, ".blc"), "1") })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                var expected = string.Concat(Enumerable.Repeat($"module {name}.txt\n", 3));
                var actual = output.ToString().Replace("\r\n", "\n");
                Require(actual == expected, $"Expected '{expected}', received '{actual}'.");
            }
        });
        Check("""
            Class Train
                Public Sub Watch(text As String)
                    Print "method " & text
                End Sub
            End Class
            Sub Watch(first As String, second As String)
                Print first & " " & second
            End Sub
            Dim value = "b"
            Dim train = New Train()
            train.Watch(value)
            Watch("a", value)
            "c".Watch(value)
            """, "method b\na b\nc b");
        foreach (var call in new[]
        {
            "Watch(\"a\")", "\"a\".Watch()", "Watch()", "Watch(\"a\", Missing)", "Watch(\"a\", Number)", "Watch(\"a\", NoPath)",
            "Watch(1, Changed)", "Watch(\"a\", Changed, \"1\")", "Watch(\"a\", Changed, 1, 2)", "Watch(\"a\", Changed, True, 1)",
            "Watch(\"a\", Changed, True, True)", "Watch(\"a\", Changed, 1, True, True)", "Print Watch(\"a\", 1)",
            "Watch(\"a\", \"Changed\")", "Watch(\"a\", Changed(\"b\"))", "Dim x = \"a\".Watch(1)", "Watch(Of String)(\"a\", Changed)"
        })
            ExpectError(() => BasicEngine.Check("""
                Sub Changed(path As String)
                End Sub
                Sub Number(path As Integer)
                End Sub
                Sub NoPath()
                End Sub

                """ + call), "", call);
    }

    /// <summary>Runs a program as source and as bytecode, each in a new directory held in 'root'.</summary>
    private static void Check(string program, string expected)
    {
        foreach (var compiled in new[] { false, true })
            InDirectory(root =>
            {
                var actual = Run(root, program, compiled);
                Require(actual == expected, $"Expected '{expected}', received '{actual}' ({(compiled ? "bytecode" : "source")}).");
            });
    }

    private static string Run(string root, string program, bool compiled = false)
    {
        var source = $"""
            Dim root = "{root.Replace('\\', '/')}"
            Function Relative(path As String) As String
                Return Replace(Mid(path, Len("{root.Replace('\\', '/')}") + 1, Len(path)), CharFromCode(92), "/")
            End Function
            {program}
            """;
        using var output = new StringWriter();
        if (compiled)
            InDirectory(build =>
            {
                var path = Path.Combine(build, "program.bas");
                File.WriteAllText(path, source);
                BasicEngine.CompileFile(path, Path.ChangeExtension(path, ".blc"));
                BasicEngine.RunFile(Path.ChangeExtension(path, ".blc"), output);
            });
        else
            BasicEngine.Run(source, output);
        var text = output.ToString().Replace("\r\n", "\n");
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    private static void InDirectory(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-files-").FullName;
        try
        {
            action(directory);
        }
        finally
        {
            // A failed test can leave protected files behind, which Windows would not delete.
            if (OperatingSystem.IsWindows())
                foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void ExpectError(Action action, string fragment, string call)
    {
        try
        {
            action();
        }
        catch (BasicException error) when (error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        catch (BasicException error)
        {
            throw new InvalidOperationException($"{call} reported '{error.Message}' instead of '{fragment}'.");
        }
        throw new InvalidOperationException($"{call} did not fail.");
    }

    private static void SetMode(string path, string octal)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, (UnixFileMode)Convert.ToInt32(octal, 8));
    }

    private static void RequireMode(string path, string octal)
    {
        if (OperatingSystem.IsWindows())
            return;
        var actual = Convert.ToString((int)File.GetUnixFileMode(path), 8).PadLeft(3, '0');
        Require(actual == octal, $"'{Path.GetFileName(path)}' has mode {actual} instead of {octal}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
