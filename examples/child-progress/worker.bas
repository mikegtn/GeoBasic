Class ProgressWorker
    Private messages As String
    Private receipts As String
    Private sentLast As Boolean

    Public Sub New(work As String)
        Me.messages = work.JoinPath("messages")
        Me.receipts = work.JoinPath("receipts")
    End Sub

    Public Sub Start()
        SetExitCode(1)
        Watch(Me.receipts, Me.Received, Seconds(8))
        ' Send sequence 2 before 1 and replay it under a different file name.
        Me.Publish("a-second.json", 2, "Reading the sample")
        Me.Publish("b-replay.json", 2, "Reading the sample")
        Me.Publish("c-first.json", 1, "Starting the work")
    End Sub

    Public Sub Received(path As String)
        If Not FileExists(path) Then
            Return
        End If
        If path.FileName() = "2.ack" And Not Me.sentLast Then
            Me.Publish("d-last.json", 3, "Finishing the work")
            Me.sentLast = True
        ElseIf path.FileName() = "3.ack" And Me.sentLast Then
            StopWatching(Me.receipts)
            SetExitCode(0)
        End If
    End Sub

    Private Sub Publish(name As String, sequence As Integer, message As String)
        Dim frame = JsonSet(JsonObject(), "sequence", JsonFromInt(sequence))
        frame = JsonSet(frame, "message", JsonFromString(message))
        Dim draft = CreateTempFile(Me.messages)
        WriteJson(draft, frame)
        ' A same-directory rename publishes one complete, immutable frame.
        RenameFile(draft, name)
    End Sub
End Class

Dim words = Arguments()
If words.Length <> 1 Then
    Throw "The parent must supply its temporary directory."
End If
Dim worker = New ProgressWorker(words[0])
worker.Start()
