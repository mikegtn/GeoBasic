' Compile only on desktop. The browser must refuse each operation at its call site.
Import Map
Import Data
Import Inference
Import Credentials

Sub CheckHost(service As String)
    Try
        If service = "File" Then
            Dim fileContents = ReadText("missing-host-test.txt")
        ElseIf service = "Compile" Then
            CompileFile("missing-host-test.bas", "missing-host-test.blc")
        ElseIf service = "CSV" Then
            Dim payments = Data.ReadCsv("missing-host-test.csv")
        ElseIf service = "Environment" Then
            Dim setting = Environment("GEOBASIC_BROWSER_TEST")
        ElseIf service = "Binary" Then
            Dim binary = RandomBytes(8)
        ElseIf service = "HTTP" Then
            Dim response = HttpGet("invalid-url")
        ElseIf service = "Database" Then
            Dim db = New Database("SQLite", "Data Source=:memory:")
        ElseIf service = "MCP" Then
            Dim server = New MCPServer("Browser test")
        ElseIf service = "Inference" Then
            Dim models = Inference.ModelsAt("none", "invalid-url", "")
        ElseIf service = "Credentials" Then
            Dim key = Credentials.Read("GeoBasic browser test fixture")
        ElseIf service = "Map" Then
            Dim view = Map.Create(10, 10)
        ElseIf service = "Window" Then
            Dim win = New UIWindow("Test", "Terminal")
        ElseIf service = "Markup" Then
            Dim headless = New UIWindow("Test", "Headless")
            headless.LoadFile("missing-host-test.xml")
        ElseIf service = "Canvas" Then
            Dim canvas = New UICanvas(10, 10)
        Else
            Throw "Unknown test case"
        End If
    Catch err As Exception
        If err.Message <> "Operation unavailable in the GeoBasic browser runtime." Then
            Throw service & " returned an unexpected error: " & err.Message
        End If
        Print service & " unavailable"
        Return
    End Try
    Throw service & " reached a desktop implementation"
End Sub

For Each name In Split("File,Compile,CSV,Environment,Binary,HTTP,Database,MCP,Inference,Credentials,Map,Window,Markup,Canvas", ",")
    CheckHost(name)
Next
