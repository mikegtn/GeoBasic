' Enter the HTTP or HTTPS endpoint of an MCP server you intend to use.
Sub Completed(result As String)
    Print result
End Sub

Print "MCP endpoint:"
Dim server = New MCPServer(ReadLine())

Try
    For Each tool In server.ListTools()
        Print tool.Name & " - " & tool.Description
        Print JsonText(tool.InputSchema)
    Next tool
    Print "Tool name (blank to finish):"
    Dim name = ReadLine()
    If name <> "" Then
        Print "Arguments as a JSON object:"
        Dim arguments = ParseJson(ReadLine())
        Wait(server.CallText(name, arguments) As String, Completed, Seconds(30))
    End If
Finally
    server.Close()
End Try
