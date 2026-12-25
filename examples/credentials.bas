' Keeps a key in Windows Credential Manager or the Linux Secret Service.
' Save it first, so that it never appears in a program:
'
'     geobasic save-credential "GeoBasic example"
Import Credentials

Dim name = "GeoBasic example"
Try
    Dim key = Credentials.Read(name)
    If key = Nothing Then
        Print "No key is saved. Run: geobasic save-credential """ & name & """"
    Else
        ' Use the key here. Never print it.
        Print "Read a key with " & ToStr(Len(ToStr(key))) & " characters"
    End If
Catch problem
    ' The store may be locked, or missing on a server.
    Print problem.Message
End Try
