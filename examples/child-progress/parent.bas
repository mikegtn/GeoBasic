Class ProgressInbox
    Private messages As String
    Private receipts As String
    Private pending As Dictionary(Of Integer, String)
    Private nextSequence As Integer

    Public Sub New(work As String)
        Me.messages = work.JoinPath("messages")
        Me.receipts = work.JoinPath("receipts")
        Me.pending = New Dictionary(Of Integer, String)()
        Me.nextSequence = 1
        CreateDirectory(Me.messages)
        CreateDirectory(Me.receipts)
    End Sub

    Public Sub Listen(executable As String, worker As String, work As String)
        Dim words = New String[3]
        words[0] = "run"
        words[1] = worker
        words[2] = work
        Watch(Me.messages, Me.Received, Seconds(12))
        Async(RunProgram(executable, words, Seconds(10)) As ProgramResult, Me.Finished)
    End Sub

    Public Sub Received(path As String)
        If path.FileExtension() <> ".json" Or Not FileExists(path) Then
            Return
        End If
        If FileSize(path) > 1024 Then
            Throw "Progress messages must fit in 1 KiB."
        End If
        Dim frame = ReadJson(path)
        Dim sequence = JsonInt(JsonGet(frame, "sequence"))
        If sequence < 1 Or sequence > 3 Then
            Throw "The worker sent a sequence outside the three-message example."
        End If
        If sequence < Me.nextSequence Or Me.pending.ContainsKey(sequence) Then
            Return
        End If
        Me.pending.Add(sequence, JsonString(JsonGet(frame, "message")))
        While Me.pending.ContainsKey(Me.nextSequence)
            Dim current = Me.nextSequence
            Print $"{current} {Me.pending[current]}"
            Me.pending.Remove(current)
            Me.nextSequence += 1
            If current = 2 Or current = 3 Then
                WriteText(Me.receipts.JoinPath($"{current}.ack"), "")
            End If
        End While
    End Sub

    Public Sub Finished(result As ProgramResult)
        StopWatching(Me.messages)
        If Me.nextSequence <> 4 Then
            Throw "The child exited before all progress was received."
        End If
        If result.ExitCode <> 0 Then
            Throw $"The child exited with code {result.ExitCode}."
        End If
    End Sub
End Class

Sub Joined(ignored As Integer?)
    Print "Worker confirmed receipt before exit."
End Sub

Dim words = Arguments()
If words.Length <> 2 Then
    Throw "Pass the path to a GeoBasic executable and the worker program."
End If
Dim executable = FullPath(words[0])
Dim worker = FullPath(words[1])
If Not FileExists(executable) Or Not FileExists(worker) Then
    Throw "The executable and worker program must exist."
End If

Dim work = CreateTempDirectory()
Try
    Dim inbox = New ProgressInbox(work)
    ' The coordinator drains its Watch and Async before this Wait completes.
    Wait(inbox.Listen(executable, worker, work) As Integer?, Joined, Seconds(15))
Finally
    DeleteDirectory(work, True)
End Try
