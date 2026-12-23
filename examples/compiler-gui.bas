' A native GeoBasic front end to the runtime's checker and bytecode compiler.

Class CompilerResult
    Public Status As String
    Public Lines As String[]
End Class

Function DefaultOutput(sourcePath As String) As String
    If LCase(Right(sourcePath, 4)) = ".bas" Then
        Return Left(sourcePath, Len(sourcePath) - 4) & ".blc"
    End If
    Return ""
End Function

Function CheckOrCompile(sourcePath As String, outputPath As String, compile As Boolean) As CompilerResult
    Dim result = New CompilerResult()
    Dim lines = New List(Of String)()
    Try
        If compile Then
            CompileFile(sourcePath, outputPath)
            result.Status = "Compilation succeeded"
            lines.Add("Source: " & sourcePath)
            lines.Add("Compiled bytecode: " & outputPath)
        Else
            CheckFile(sourcePath)
            result.Status = "Check passed"
            lines.Add("Source: " & sourcePath)
            lines.Add("Syntax, types and imports checked successfully.")
        End If
    Catch err As Exception
        If compile Then
            result.Status = "Compilation failed"
        Else
            result.Status = "Check failed"
        End If
        lines.Add(err.Message)
        If err.Source <> "" Then
            lines.Add("File: " & err.Source)
            lines.Add("Line " & ToStr(err.Line) & ", column " & ToStr(err.Column))
        End If
    End Try
    result.Lines = lines.ToArray()
    Return result
End Function

Class CompilerWindow
    Private Window As UIWindow
    Private Busy As Boolean

    Public Sub New()
        Me.Window = New UIWindow("GeoBasic Compiler", "Native")
        Dim layout = "<Window Title=""GeoBasic Compiler"" Width=""780"" Height=""500"">"
        layout = layout & "<StackPanel Spacing=""8"">"
        layout = layout & "<Label Text=""Source file (.bas)"" />"
        layout = layout & "<StackPanel Orientation=""Horizontal"" Height=""34"" Spacing=""8"">"
        layout = layout & "<TextBox Name=""source"" Height=""32"" />"
        layout = layout & "<Button Name=""browseSource"" Text=""Browse..."" Width=""110"" Height=""32"" />"
        layout = layout & "</StackPanel>"
        layout = layout & "<Label Text=""Bytecode output (.blc). Leave blank to use the source filename."" />"
        layout = layout & "<StackPanel Orientation=""Horizontal"" Height=""34"" Spacing=""8"">"
        layout = layout & "<TextBox Name=""output"" Height=""32"" />"
        layout = layout & "<Button Name=""browseOutput"" Text=""Save as..."" Width=""110"" Height=""32"" />"
        layout = layout & "</StackPanel>"
        layout = layout & "<StackPanel Orientation=""Horizontal"" Height=""40"" Spacing=""8"">"
        layout = layout & "<Button Name=""check"" Text=""Check source"" Width=""150"" Height=""36"" />"
        layout = layout & "<Button Name=""compile"" Text=""Compile to bytecode"" Width=""180"" Height=""36"" />"
        layout = layout & "</StackPanel>"
        layout = layout & "<Label Text=""Compiler output"" />"
        layout = layout & "<Label Name=""status"" Text=""Ready. Choose a source file."" />"
        layout = layout & "<ListBox Name=""diagnostics"" />"
        layout = layout & "<Button Name=""details"" Text=""View selected message"" Width=""190"" Height=""32"" />"
        layout = layout & "</StackPanel></Window>"
        Me.Window.LoadXml(layout)
        Me.Window.Find("details").Enabled = False
    End Sub

    Private Sub SetBusy(busy As Boolean)
        Me.Busy = busy
        Me.Window.Find("source").Enabled = Not busy
        Me.Window.Find("output").Enabled = Not busy
        Me.Window.Find("browseSource").Enabled = Not busy
        Me.Window.Find("browseOutput").Enabled = Not busy
        Me.Window.Find("check").Enabled = Not busy
        Me.Window.Find("compile").Enabled = Not busy
    End Sub

    Private Sub ReportError(message As String)
        Me.Window.Find("status").Text = "Choose valid file paths"
        Dim lines = New String[1]
        lines[0] = message
        Me.Window.Find("diagnostics").Items = lines
        Me.Window.Find("diagnostics").SelectedIndex = 0
        Me.Window.Find("details").Enabled = True
        Me.Window.Refresh()
    End Sub

    Private Sub Start(compile As Boolean)
        Dim sourcePath = Trim(Me.Window.Find("source").Text)
        If LCase(Right(sourcePath, 4)) <> ".bas" Then
            Me.ReportError("Choose a GeoBasic source file with a .bas extension.")
            Return
        End If
        If Not FileExists(sourcePath) Then
            Me.ReportError("Cannot find or read the selected source file: " & sourcePath)
            Return
        End If

        Dim outputPath = Trim(Me.Window.Find("output").Text)
        If compile Then
            If outputPath = "" Then
                outputPath = DefaultOutput(sourcePath)
            End If
            If LCase(Right(outputPath, 4)) <> ".blc" Then
                Me.ReportError("The compiled output filename must end in .blc.")
                Return
            End If
            If FileExists(outputPath) Then
                If Me.Window.ShowDialog("Confirm", "Replace bytecode?", "Replace " & outputPath & "?") <> "Yes" Then
                    Return
                End If
            End If
            Me.Window.Find("status").Text = "Compiling..."
        Else
            Me.Window.Find("status").Text = "Checking..."
        End If

        Me.SetBusy(True)
        Me.Window.Find("diagnostics").Items = New String[0]
        Me.Window.Find("details").Enabled = False
        Me.Window.Refresh()
        Async(CheckOrCompile(sourcePath, outputPath, compile) As CompilerResult, Me.Completed)
    End Sub

    Public Sub Completed(result As CompilerResult)
        If Me.Window.IsOpen Then
            Me.SetBusy(False)
            Me.Window.Find("status").Text = result.Status
            Me.Window.Find("diagnostics").Items = result.Lines
            Me.Window.Find("diagnostics").SelectedIndex = 0
            Me.Window.Find("details").Enabled = True
            Me.Window.Refresh()
        End If
    End Sub

    Private Sub BrowseSource()
        Dim path = Me.Window.ShowDialog("OpenFile", "Choose GeoBasic source", Me.Window.Find("source").Text)
        If path <> "" Then
            Me.Window.Find("source").Text = path
            Me.Window.Refresh()
        End If
    End Sub

    Private Sub BrowseOutput()
        Dim path = Me.Window.Find("output").Text
        If path = "" Then
            path = DefaultOutput(Trim(Me.Window.Find("source").Text))
        End If
        path = Me.Window.ShowDialog("SaveFile", "Choose bytecode output", path)
        If path <> "" Then
            If LCase(Right(path, 4)) <> ".blc" Then
                path = path & ".blc"
            End If
            Me.Window.Find("output").Text = path
            Me.Window.Refresh()
        End If
    End Sub

    Public Sub Run()
        Try
            Me.Window.Show()
            While Me.Window.IsOpen
                Dim event = Me.Window.NextEvent()
                If event <> Nothing Then
                    If event.Kind = "Click" And Not Me.Busy Then
                        If event.Name = "browseSource" Then
                            Me.BrowseSource()
                        End If
                        If event.Name = "browseOutput" Then
                            Me.BrowseOutput()
                        End If
                        If event.Name = "check" Then
                            Me.Start(False)
                        End If
                        If event.Name = "compile" Then
                            Me.Start(True)
                        End If
                        If event.Name = "details" Then
                            Me.Window.ShowDialog("Message", "Compiler output", Me.Window.Find("diagnostics").SelectedText)
                        End If
                    End If
                End If
            End While
        Finally
            Me.Window.Close()
        End Try
    End Sub
End Class

Dim application = New CompilerWindow()
application.Run()
