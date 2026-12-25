' URLEncode prepares text for one part of an address. The response keeps the address and its query values.
Sub ShowQuery(response As HttpResponse)
    Print response.Url
    For Each entry In response.QueryValues()
        Print entry.Key & " = " & Join(entry.Value, ", ")
    Next entry
End Sub

Print "Search for:"
Dim place = ReadLine()
Dim address = "https://example.com/search?place=" & place.URLEncode() & "&near=Bristol&near=Bath"
ShowQuery(HttpRequest("GET", address))

' Encode each name in a path separately, so that the slashes between the names remain.
Dim path = "Reports/June & July.docx"
Dim names = path.Split("/")
For index As Integer = 0 To names.Length - 1
    names[index] = names[index].URLEncode()
Next index
Dim encoded = names.Join("/")
Print encoded
Print encoded.URLDecode() = path
