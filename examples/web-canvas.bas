' Run using Windows, GTK, Qt or Tk with its embedded browser engine installed.
' Enter a backend at the terminal prompt.
Dim window = New UIWindow("Web canvas", ReadLine())
window.LoadXml("<Window Width=""840"" Height=""560""><StackPanel Spacing=""6""><StackPanel Orientation=""Horizontal"" Spacing=""6""><Button Name=""html"" Text=""Inline HTML""/><TextBox Name=""address"" Text=""https://example.com/"" Width=""400""/><Button Name=""go"" Text=""Go""/><Button Name=""raster"" Text=""Drawing""/></StackPanel><Canvas Name=""browser"" Width=""800"" Height=""455""/><Label Name=""status"" Text=""Ready""/></StackPanel></Window>")
Dim canvas = New UICanvas(800, 455)
canvas.Clear("white")
canvas.DrawText("GeoBasic raster canvas", 40, 80, 24, "#265B64")
Dim html = "<!doctype html><html><body style=""font-family:system-ui;margin:2rem""><h1>GeoBasic web canvas</h1><p>An interactive page rendered by the native embedded browser.</p><button onclick=""this.textContent='Hello from JavaScript'"">Click me</button></body></html>"
canvas.LoadHtml(html)
window.Find("browser").Canvas = canvas
Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing And event.Kind = "Click" Then
            Try
                If event.Name = "html" Then
                    canvas.LoadHtml(html)
                End If
                If event.Name = "go" Then
                    canvas.LoadWebPage(window.Find("address").Text)
                End If
                If event.Name = "raster" Then
                    canvas.CloseWebPage()
                End If
                window.Find("status").Text = "Ready"
            Catch problem
                window.Find("status").Text = problem.Message
            End Try
            window.Refresh()
        End If
    End While
Finally
    window.Close()
End Try
