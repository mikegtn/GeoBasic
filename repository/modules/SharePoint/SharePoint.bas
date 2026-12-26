' Reads and writes files and lists on SharePoint Online sites through Microsoft Graph.
' Setup and examples: https://github.com/mikegtn/GeoBasic/blob/main/docs/sharepoint.md
Module SharePoint

Enum Access
    Read
    Write
End Enum

' A file or folder in a document library.
Type LibraryItem
    Id As String
    Name As String
    Path As String
    IsFolder As Boolean
    Size As Integer
    Modified As DateTime
    WebAddress As String
End Type

' Signs in to one organisation and sends requests to its sites.
Class Client
    Public Property SignInAddress As String
    Public Property GraphAddress As String
    Private tenant As String
    Private clientId As String
    Private scope As String
    Private deviceCode As String
    Private secret As String
    Private accessToken As String
    Private refreshToken As String
    Private expires As DateTime
    Private canRenew As Boolean

    ' The organisation is a domain, such as contoso.onmicrosoft.com, or a directory (tenant) ID.
    Public Sub New(organisation As String, applicationId As String)
        If organisation = "" Or InStrNotAny(organisation, UrlSafe(), 1) > 0 Then
            Throw "The organisation must be a domain or a directory (tenant) ID."
        End If
        Me.tenant = organisation
        Me.clientId = applicationId
        Me.SignInAddress = "https://login.microsoftonline.com"
        Me.GraphAddress = "https://graph.microsoft.com/v1.0"
    End Sub

    ' Signs in a person. Prints a code to enter in a browser, then waits for Enter.
    Public Sub SignIn(level As Access)
        Print Me.BeginSignIn(level)
        Dim finished = False
        While Not finished
            Print "Press Enter here when you have signed in."
            ReadLine()
            finished = Me.CompleteSignIn()
        End While
    End Sub

    ' Returns instructions to show to the person who is signing in. Call CompleteSignIn afterwards.
    Public Function BeginSignIn(level As Access) As String
        Me.scope = Me.GraphOrigin() & "/Sites.Read.All offline_access"
        If level = Access.Write Then
            Me.scope = Me.GraphOrigin() & "/Sites.ReadWrite.All offline_access"
        End If
        Dim form = "client_id=" & EncodeText(Me.clientId) & "&scope=" & EncodeText(Me.scope)
        Dim response = Me.PostForm("devicecode", form)
        If Not response.IsSuccess Then
            Throw SignInFailure(response)
        End If
        Dim answer = ParseJson(response.Body)
        Me.deviceCode = TextMember(answer, "device_code")
        Return TextMember(answer, "message")
    End Function

    ' Returns False while the person has not finished signing in.
    Public Function CompleteSignIn() As Boolean
        If Me.deviceCode = "" Then
            Throw "Call BeginSignIn before CompleteSignIn."
        End If
        Dim grant = EncodeText("urn:ietf:params:oauth:grant-type:device_code")
        Dim form = "grant_type=" & grant & "&client_id=" & EncodeText(Me.clientId) & "&device_code=" & EncodeText(Me.deviceCode)
        Dim response = Me.PostForm("token", form)
        If Not response.IsSuccess Then
            Dim reason = TextMember(ReadAnswer(response), "error")
            If reason = "authorization_pending" Or reason = "slow_down" Then
                Return False
            End If
            Throw SignInFailure(response)
        End If
        Me.deviceCode = ""
        Me.secret = ""
        Me.StoreToken(ParseJson(response.Body))
        Return True
    End Function

    ' Signs in as the registered application itself, for programs that run unattended.
    Public Sub SignInAsApplication(clientSecret As String)
        Me.secret = clientSecret
        Me.refreshToken = ""
        Me.RenewToken()
    End Sub

    ' Uses a Microsoft Graph access token from another program. It cannot be renewed.
    Public Sub UseToken(token As String)
        Me.accessToken = token
        Me.canRenew = False
    End Sub

    ' Opens a site from its web address, such as https://contoso.sharepoint.com/sites/Planning.
    Public Function OpenSite(address As String) As Site
        Dim place = SitePlace(address)
        Dim found = Me.Fetch("open the site " & address, "/sites/" & place & "?$select=id,displayName,webUrl")
        Return New Site(Me, TextMember(found, "id"), TextMember(found, "displayName"), TextMember(found, "webUrl"))
    End Function

    ' Reads JSON from a Microsoft Graph path. The task completes the sentence "Could not ...".
    Public Function Fetch(task As String, path As String) As JsonValue
        Return ParseJson(Me.Send(task, "GET", path, Nothing, "").Body)
    End Function

    ' Reads JSON from a Microsoft Graph path, or returns Nothing if there is nothing there.
    Public Function Find(task As String, path As String) As JsonValue
        Dim response = HttpRequest("GET", Me.GraphAddress & path, Me.Headers())
        If response.StatusCode = 404 Then
            Return Nothing
        End If
        Return ParseJson(Expect(task, response).Body)
    End Function

    ' Reads every page of a Microsoft Graph collection.
    Public Function FetchAll(task As String, path As String) As List(Of JsonValue)
        Dim results = New List(Of JsonValue)()
        Dim nextPath = path
        While nextPath <> ""
            Dim page = Me.Fetch(task, nextPath)
            Dim values = JsonGet(page, "value")
            For index As Integer = 0 To JsonLength(values) - 1
                results.Add(JsonAt(values, index))
            Next index
            nextPath = TextMember(page, "@odata.nextLink")
            If nextPath <> "" Then
                ' The access token goes with this request, so it must stay with the same service.
                If Left(nextPath, Len(Me.GraphAddress) + 1) <> Me.GraphAddress & "/" Then
                    Throw "Could not " & task & ". The next page has an unexpected address."
                End If
                nextPath = Mid(nextPath, Len(Me.GraphAddress) + 1, Len(nextPath))
            End If
        End While
        Return results
    End Function

    ' Sends a request to a Microsoft Graph path and throws a clear error if it fails.
    ' Body can be Nothing. A version from an earlier read makes the request fail if the item has changed since.
    Public Function Send(task As String, method As String, path As String, body As JsonValue, version As String) As HttpResponse
        Dim headers = Me.Headers()
        If version <> "" Then
            headers["If-Match"] = version
        End If
        Dim response As HttpResponse
        If body = Nothing Then
            response = HttpRequest(method, Me.GraphAddress & path, headers)
        Else
            response = HttpRequest(method, Me.GraphAddress & path, JsonText(body), "application/json", headers)
        End If
        Return Expect(task, response)
    End Function

    ' Sends file contents to a Microsoft Graph path.
    Public Function SendData(task As String, path As String, data As BinaryData) As HttpResponse
        Return Expect(task, HttpRequest("PUT", Me.GraphAddress & path, data, data.MimeType, Me.Headers()))
    End Function

    Private Function Headers() As Dictionary(Of String,String)
        If Me.accessToken = "" Then
            Throw "Sign in before you open a site."
        End If
        CheckAddress(Me.GraphAddress)
        If Me.canRenew And UtcNow() >= Me.expires Then
            Me.RenewToken()
        End If
        Dim result = New Dictionary(Of String,String)()
        result["Authorization"] = HttpBearerAuth(Me.accessToken)
        Return result
    End Function

    Private Sub RenewToken()
        Dim form = "client_id=" & EncodeText(Me.clientId)
        If Me.secret <> "" Then
            form = form & "&grant_type=client_credentials&client_secret=" & EncodeText(Me.secret)
            form = form & "&scope=" & EncodeText(Me.GraphOrigin() & "/.default")
        Else
            form = form & "&grant_type=refresh_token&refresh_token=" & EncodeText(Me.refreshToken)
            form = form & "&scope=" & EncodeText(Me.scope)
        End If
        Dim response = Me.PostForm("token", form)
        If Not response.IsSuccess Then
            Throw SignInFailure(response)
        End If
        Me.StoreToken(ParseJson(response.Body))
    End Sub

    Private Sub StoreToken(answer As JsonValue)
        Me.accessToken = TextMember(answer, "access_token")
        If TextMember(answer, "refresh_token") <> "" Then
            Me.refreshToken = TextMember(answer, "refresh_token")
        End If
        Me.canRenew = Me.secret <> "" Or Me.refreshToken <> ""
        ' Renew five minutes early, so that a token does not expire during a request.
        Me.expires = UtcNow() + Seconds(JsonInt(JsonGet(answer, "expires_in")) - 300)
    End Sub

    Private Function PostForm(operation As String, form As String) As HttpResponse
        CheckAddress(Me.SignInAddress)
        Dim address = Me.SignInAddress & "/" & Me.tenant & "/oauth2/v2.0/" & operation
        Return HttpRequest("POST", address, form, "application/x-www-form-urlencoded")
    End Function

    Private Function GraphOrigin() As String
        CheckAddress(Me.GraphAddress)
        Dim parts = Split(Me.GraphAddress, "/")
        Return parts[0] & "//" & parts[2]
    End Function
End Class

' A SharePoint site, with its document libraries and lists.
Class Site
    Private client As Client
    Private id As String
    Private title As String
    Private address As String

    Public Sub New(owner As Client, siteId As String, name As String, webAddress As String)
        Me.client = owner
        Me.id = siteId
        Me.title = name
        Me.address = webAddress
    End Sub

    Public ReadOnly Property Name As String
        Get
            Return Me.title
        End Get
    End Property

    Public ReadOnly Property WebAddress As String
        Get
            Return Me.address
        End Get
    End Property

    ' Opens the site's main document library, which SharePoint calls Documents.
    Public Function Documents() As Library
        Dim found = Me.client.Fetch("open the main document library", "/sites/" & Me.id & "/drive?$select=id,name")
        Return New Library(Me.client, TextMember(found, "id"), TextMember(found, "name"))
    End Function

    Public Function LibraryNames() As String[]
        Return NamesOf(Me.Drives(), "name")
    End Function

    Public Function OpenLibrary(name As String) As Library
        Dim drives = Me.Drives()
        Dim found = FindByName(drives, name, "name", "document library")
        Return New Library(Me.client, TextMember(found, "id"), TextMember(found, "name"))
    End Function

    Public Function ListNames() As String[]
        Return NamesOf(Me.Lists(), "displayName")
    End Function

    Public Function OpenList(name As String) As SiteList
        Dim lists = Me.Lists()
        Dim found = FindByName(lists, name, "displayName", "list")
        Dim path = "/sites/" & Me.id & "/lists/" & TextMember(found, "id")
        Return New SiteList(Me.client, path, TextMember(found, "displayName"))
    End Function

    Private Function Drives() As List(Of JsonValue)
        Return Me.client.FetchAll("list the document libraries", "/sites/" & Me.id & "/drives?$select=id,name")
    End Function

    Private Function Lists() As List(Of JsonValue)
        Dim results = New List(Of JsonValue)()
        For Each entry In Me.client.FetchAll("list the site's lists", "/sites/" & Me.id & "/lists?$select=id,displayName,list")
            Dim details = JsonGet(entry, "list")
            If TextMember(details, "template") <> "documentLibrary" And Not FlagMember(details, "hidden") Then
                results.Add(entry)
            End If
        Next entry
        Return results
    End Function
End Class

' A document library. Paths use forward slashes and start at the library, such as "Reports/June.docx".
Class Library
    Private client As Client
    Private drive As String
    Private title As String

    Public Sub New(owner As Client, id As String, name As String)
        Me.client = owner
        Me.drive = "/drives/" & id
        Me.title = name
    End Sub

    Public ReadOnly Property Name As String
        Get
            Return Me.title
        End Get
    End Property

    ' Lists the files and folders in a folder. Use "" for the library itself.
    Public Function Items(folder As String) As List(Of LibraryItem)
        Dim results = New List(Of LibraryItem)()
        Dim path = Me.Place(folder, "children") & "?$select=id,name,size,folder,lastModifiedDateTime,webUrl"
        For Each entry In Me.client.FetchAll("list " & Described(folder), path)
            results.Add(MakeItem(entry, folder))
        Next entry
        Return results
    End Function

    Public Function Exists(path As String) As Boolean
        Return Me.client.Find("look for " & Described(path), Me.Place(RequireFile(path), "") & "?$select=id") <> Nothing
    End Function

    ' Reads a file of up to 256 MiB.
    Public Function Read(path As String) As BinaryData
        Dim task = "read " & Described(path)
        ' Do not add $select. Microsoft Graph can then leave out the download address, even if $select names it.
        Dim found = Me.client.Fetch(task, Me.Place(RequireFile(path), ""))
        Dim address = TextMember(found, "@microsoft.graph.downloadUrl")
        If address = "" Then
            Throw "Could not " & task & ". It is a folder, or a file that cannot be downloaded."
        End If
        Return DownloadParts(task, address)
    End Function

    Public Function ReadText(path As String) As String
        Dim text = BinaryUtf8Text(Me.Read(path))
        ' Some programs start text files with a byte-order mark, which is not part of the text.
        If Left(text, 1) = CharFromCode(65279) Then
            Return Mid(text, 2, Len(text))
        End If
        Return text
    End Function

    ' Copies a file from the library to this computer.
    Public Sub Download(path As String, localPath As String)
        Me.Read(path).Save(localPath)
    End Sub

    ' Adds a new file. Fails if the library already has a file with this path.
    Public Function Create(path As String, data As BinaryData) As LibraryItem
        Return Me.Store(path, data, "fail")
    End Function

    ' Adds a file, or replaces the one that has this path.
    Public Function Write(path As String, data As BinaryData) As LibraryItem
        Return Me.Store(path, data, "replace")
    End Function

    Public Function WriteText(path As String, text As String) As LibraryItem
        Return Me.Write(path, New BinaryData(BinaryUtf8(text).Base64, "text/plain"))
    End Function

    ' Copies a file from this computer to the library, replacing any file that has the same path.
    Public Function Upload(localPath As String, path As String) As LibraryItem
        Return Me.Write(path, ReadBinary(localPath))
    End Function

    ' Creates a folder, and any folders above it that do not exist.
    Public Sub CreateFolder(path As String)
        Dim parent = ""
        For Each name In Split(RequireFile(path), "/")
            Dim current = JoinPath(parent, name)
            If Not Me.Exists(current) Then
                Dim folder = JsonSet(JsonSet(JsonObject(), "name", JsonFromString(name)), "folder", JsonObject())
                folder = JsonSet(folder, "@microsoft.graph.conflictBehavior", JsonFromString("fail"))
                Me.client.Send("create the folder '" & current & "'", "POST", Me.Place(parent, "children"), folder, "")
            End If
            parent = current
        Next name
    End Sub

    ' Moves a file or folder, with everything in it, to the site's recycle bin.
    Public Sub Delete(path As String)
        Me.client.Send("delete " & Described(path), "DELETE", Me.Place(RequireFile(path), ""), Nothing, "")
    End Sub

    Private Function Store(path As String, data As BinaryData, conflict As String) As LibraryItem
        Dim task = "write " & Described(path)
        If data = Nothing Then
            Throw "Could not " & task & ". There is no data."
        End If
        Dim choice = "?@microsoft.graph.conflictBehavior=" & conflict
        Dim response As HttpResponse
        If data.Length <= PartSize() Then
            response = Me.client.SendData(task, Me.Place(RequireFile(path), "content") & choice, data)
        Else
            Dim details = JsonSet(JsonObject(), "@microsoft.graph.conflictBehavior", JsonFromString(conflict))
            Dim session = Me.client.Send(task, "POST", Me.Place(RequireFile(path), "createUploadSession"), JsonSet(JsonObject(), "item", details), "")
            response = UploadParts(task, TextMember(ParseJson(session.Body), "uploadUrl"), data)
        End If
        Return MakeItem(ParseJson(response.Body), ParentOf(path))
    End Function

    ' Returns the Microsoft Graph path for an item, or for an action on it.
    Private Function Place(path As String, action As String) As String
        Dim suffix = ""
        If action <> "" Then
            suffix = "/" & action
        End If
        If path = "" Then
            Return Me.drive & "/root" & suffix
        End If
        If suffix <> "" Then
            suffix = ":" & suffix
        End If
        Return Me.drive & "/root:/" & EncodePath(path) & suffix
    End Function
End Class

' One row of a SharePoint list.
Class ListRow
    Private rowId As String
    Private rowVersion As String
    Private rowModified As DateTime
    Private values As JsonValue
    Private columns As Dictionary(Of String,String)

    Public Sub New(source As JsonValue, columnNames As Dictionary(Of String,String))
        Me.rowId = TextMember(source, "id")
        Me.rowVersion = TextMember(source, "eTag")
        Me.rowModified = ParseDateTime(TextMember(source, "lastModifiedDateTime"))
        Me.values = JsonGet(source, "fields")
        Me.columns = columnNames
    End Sub

    Public ReadOnly Property Id As String
        Get
            Return Me.rowId
        End Get
    End Property

    ' Identifies this version of the row, so that an update cannot replace someone else's change.
    Public ReadOnly Property Version As String
        Get
            Return Me.rowVersion
        End Get
    End Property

    Public ReadOnly Property Modified As DateTime
        Get
            Return Me.rowModified
        End Get
    End Property

    ' Returns Nothing for an empty column, because SharePoint leaves empty columns out.
    Public Function Value(column As String) As JsonValue
        Return Member(Me.values, InternalName(Me.columns, column))
    End Function

    ' Returns a column as text, and "" for an empty column.
    Public Function Text(column As String) As String
        Dim found = Me.Value(column)
        If found = Nothing Then
            Return ""
        End If
        If JsonKind(found) = "String" Then
            Return JsonString(found)
        End If
        If JsonKind(found) = "Null" Then
            Return ""
        End If
        Return JsonText(found)
    End Function
End Class

' A SharePoint list. Columns can be named as people see them or by SharePoint's internal names.
Class SiteList
    Private client As Client
    Private path As String
    Private title As String
    Private columns As Dictionary(Of String,String)

    Public Sub New(owner As Client, listPath As String, name As String)
        Me.client = owner
        Me.path = listPath
        Me.title = name
        Me.columns = New Dictionary(Of String,String)()
        Dim entries = owner.FetchAll("read the columns of '" & name & "'", listPath & "/columns?$select=name,displayName,readOnly,hidden")
        For Each entry In entries
            Me.columns[LCase(TextMember(entry, "name"))] = TextMember(entry, "name")
        Next entry
        ' SharePoint gives some read-only columns the displayed name of the column that they copy, so writable ones come first.
        Me.AddDisplayedNames(entries, False)
        Me.AddDisplayedNames(entries, True)
    End Sub

    Public ReadOnly Property Name As String
        Get
            Return Me.title
        End Get
    End Property

    Public Function Rows() As List(Of ListRow)
        Dim results = New List(Of ListRow)()
        For Each entry In Me.client.FetchAll("read the list '" & Me.title & "'", Me.path & "/items?$expand=fields&$top=500")
            results.Add(New ListRow(entry, Me.columns))
        Next entry
        Return results
    End Function

    Public Function Row(id As String) As ListRow
        Return New ListRow(Me.client.Fetch("read row " & id & " of '" & Me.title & "'", Me.RowPath(id) & "?$expand=fields"), Me.columns)
    End Function

    ' Adds a row from a JSON object with a member for each column.
    Public Function Add(values As JsonValue) As ListRow
        Dim body = JsonSet(JsonObject(), "fields", Me.Fields(values))
        Dim response = Me.client.Send("add a row to '" & Me.title & "'", "POST", Me.path & "/items", body, "")
        Return Me.Row(TextMember(ParseJson(response.Body), "id"))
    End Function

    ' Changes the columns in a JSON object and leaves the others as they are.
    ' Fails if someone else has changed the row since it was read.
    Public Function Update(row As ListRow, values As JsonValue) As ListRow
        Dim path = Me.RowPath(row.Id) & "/fields"
        Me.client.Send("update row " & row.Id & " of '" & Me.title & "'", "PATCH", path, Me.Fields(values), row.Version)
        Return Me.Row(row.Id)
    End Function

    Public Sub Delete(row As ListRow)
        Me.client.Send("delete row " & row.Id & " of '" & Me.title & "'", "DELETE", Me.RowPath(row.Id), Nothing, row.Version)
    End Sub

    ' An empty internal name marks a displayed name that several columns share.
    Private Sub AddDisplayedNames(entries As List(Of JsonValue), forReadOnly As Boolean)
        Dim found = New Dictionary(Of String,String)()
        For Each entry In entries
            If FlagMember(entry, "readOnly") = forReadOnly Then
                Dim key = LCase(TextMember(entry, "displayName"))
                If found.ContainsKey(key) Then
                    found[key] = ""
                Else
                    found[key] = TextMember(entry, "name")
                End If
            End If
        Next entry
        For Each pair In found
            If Not Me.columns.ContainsKey(pair.Key) Then
                Me.columns[pair.Key] = pair.Value
            End If
        Next pair
    End Sub

    Private Function RowPath(id As String) As String
        If id = "" Or InStrNotAny(id, "0123456789", 1) > 0 Then
            Throw "'" & id & "' is not a row ID."
        End If
        Return Me.path & "/items/" & id
    End Function

    Private Function Fields(values As JsonValue) As JsonValue
        Dim result = JsonObject()
        For Each key In JsonKeys(values)
            result = JsonSet(result, InternalName(Me.columns, key), JsonGet(values, key))
        Next key
        Return result
    End Function
End Class

' Transfers ---------------------------------------------------------------------------------------------------------

' Microsoft asks for parts of 5 to 10 MiB in multiples of 320 KiB. The smaller size suits slower connections.
Function PartSize() As Integer
    Return 5242880
End Function

' Download and upload addresses already carry permission, so these requests must not include the access token.
Function DownloadParts(task As String, address As String) As BinaryData
    Dim parts = New List(Of BinaryData)()
    Dim received = 0
    Dim total = 1
    Dim version = ""
    While received < total
        Dim headers = New Dictionary(Of String,String)()
        headers["Range"] = "bytes=" & ToStr(received) & "-" & ToStr(received + PartSize() - 1)
        Dim response = HttpRequest("GET", address, headers)
        If response.StatusCode = 416 And received = 0 Then
            ' An empty file has no first byte to ask for.
            Return BinaryUtf8("")
        End If
        Dim part = Expect(task, response).Data
        If response.StatusCode <> 206 Then
            ' The server sent the whole file.
            If received > 0 Then
                Throw "Could not " & task & ". The download was interrupted. Try again."
            End If
            total = part.Length
        Else
            Dim range = Split(FirstHeader(response, "Content-Range"), "/")
            If range[0] <> "bytes " & ToStr(received) & "-" & ToStr(received + part.Length - 1) Or range.Length <> 2 Then
                Throw "Could not " & task & ". The server sent the wrong part of the file. Try again."
            End If
            If received > 0 And (ToInt(range[1]) <> total Or FirstHeader(response, "ETag") <> version) Then
                Throw "Could not " & task & ". It changed during the download. Try again."
            End If
            total = ToInt(range[1])
            version = FirstHeader(response, "ETag")
        End If
        parts.Add(part)
        received = received + part.Length
    End While
    Return BinaryConcat(parts.ToArray())
End Function

Function UploadParts(task As String, address As String, data As BinaryData) As HttpResponse
    Dim response As HttpResponse
    Dim sent = 0
    Try
        While sent < data.Length
            Dim size = Min(PartSize(), data.Length - sent)
            Dim headers = New Dictionary(Of String,String)()
            headers["Content-Range"] = "bytes " & ToStr(sent) & "-" & ToStr(sent + size - 1) & "/" & ToStr(data.Length)
            response = Expect(task, HttpRequest("PUT", address, BinarySlice(data, sent, size), "application/octet-stream", headers))
            sent = sent + size
        End While
    Catch problem
        ' Remove the parts that arrived. SharePoint also removes them itself when the upload expires.
        Try
            HttpRequest("DELETE", address)
        Catch
        End Try
        Throw problem
    End Try
    Return response
End Function

' Errors ------------------------------------------------------------------------------------------------------------

Function Expect(task As String, response As HttpResponse) As HttpResponse
    If response.IsSuccess Then
        Return response
    End If
    Dim details = Member(ReadAnswer(response), "error")
    Dim message = "Could not " & task & ". " & Advice(response)
    If details <> Nothing Then
        message = message & TextMember(details, "message") & " "
    End If
    Throw message & "(" & Trim(TextMember(details, "code") & " HTTP " & ToStr(response.StatusCode)) & ")"
End Function

Function Advice(response As HttpResponse) As String
    Select Case response.StatusCode
        Case 401
            Return "Sign in again. "
        Case 403
            Return "Check that this account, and the registered application, can use the site. "
        Case 409
            Return "The name may already be in use. "
        Case 412
            Return "Someone else has changed it. Read it again, then repeat your change. "
        Case 423
            Return "Someone has it open or checked out. "
        Case 429, 503
            Dim delay = FirstHeader(response, "Retry-After")
            If delay <> "" Then
                Return "SharePoint is busy. Try again in " & delay & " seconds. "
            End If
            Return "SharePoint is busy. Try again in a few minutes. "
    End Select
    Return ""
End Function

Function SignInFailure(response As HttpResponse) As String
    Dim answer = ReadAnswer(response)
    ' Microsoft adds its own trace numbers after the explanation.
    Dim description = Trim(Split(TextMember(answer, "error_description"), "Trace ID:")[0])
    If description = "" Then
        description = TextMember(answer, "error")
    End If
    Return "Could not sign in to Microsoft. " & description & " (HTTP " & ToStr(response.StatusCode) & ")"
End Function

' Returns an empty object for an answer that is not a JSON object, such as a proxy's error page.
Function ReadAnswer(response As HttpResponse) As JsonValue
    Try
        Dim answer = ParseJson(response.Body)
        If JsonKind(answer) = "Object" Then
            Return answer
        End If
    Catch
    End Try
    Return JsonObject()
End Function

Function FirstHeader(response As HttpResponse, name As String) As String
    Dim values = response.HeaderValues(name)
    If values.Length = 0 Then
        Return ""
    End If
    Return values[0]
End Function

' JSON --------------------------------------------------------------------------------------------------------------

' Returns Nothing if the member is missing.
Function Member(source As JsonValue, name As String) As JsonValue
    If source <> Nothing Then
        If JsonKind(source) = "Object" Then
            If ArrayContains(JsonKeys(source), name) Then
                Return JsonGet(source, name)
            End If
        End If
    End If
    Return Nothing
End Function

Function TextMember(source As JsonValue, name As String) As String
    Dim found = Member(source, name)
    If found <> Nothing Then
        If JsonKind(found) = "String" Then
            Return JsonString(found)
        End If
    End If
    Return ""
End Function

Function FlagMember(source As JsonValue, name As String) As Boolean
    Dim found = Member(source, name)
    If found = Nothing Then
        Return False
    End If
    Return JsonKind(found) = "True"
End Function

Function MakeItem(source As JsonValue, folder As String) As LibraryItem
    Dim result As LibraryItem
    result.Id = TextMember(source, "id")
    result.Name = TextMember(source, "name")
    result.Path = JoinPath(folder, result.Name)
    result.IsFolder = Member(source, "folder") <> Nothing
    result.Size = JsonInt(JsonGet(source, "size"))
    result.Modified = ParseDateTime(TextMember(source, "lastModifiedDateTime"))
    result.WebAddress = TextMember(source, "webUrl")
    Return result
End Function

Function NamesOf(entries As List(Of JsonValue), member As String) As String[]
    Dim names = New List(Of String)()
    For Each entry In entries
        names.Add(TextMember(entry, member))
    Next entry
    Return ArraySort(names.ToArray())
End Function

Function FindByName(entries As List(Of JsonValue), name As String, member As String, kind As String) As JsonValue
    For Each entry In entries
        If LCase(TextMember(entry, member)) = LCase(name) Then
            Return entry
        End If
    Next entry
    Throw "The site has no " & kind & " named '" & name & "'. It has: " & Join(NamesOf(entries, member), ", ")
End Function

Function InternalName(columns As Dictionary(Of String,String), column As String) As String
    Dim key = LCase(column)
    If Right(key, 8) = "lookupid" And Not columns.ContainsKey(key) Then
        ' SharePoint gives a person or a lookup as the number of a row elsewhere.
        Return InternalName(columns, Left(column, Len(column) - 8)) & "LookupId"
    End If
    If Not columns.ContainsKey(key) Then
        Throw "The list has no column named '" & column & "'."
    End If
    If columns[key] = "" Then
        Throw "More than one column is named '" & column & "'. Use the column's internal name."
    End If
    Return columns[key]
End Function

' Addresses ---------------------------------------------------------------------------------------------------------

' Passwords and tokens go to these addresses, so they must be encrypted unless they stay on this computer.
Sub CheckAddress(address As String)
    Dim localAddress = Left(address, 17) = "http://localhost:" Or Left(address, 17) = "http://127.0.0.1:"
    If Left(address, 8) <> "https://" And Not localAddress Then
        Throw "Microsoft addresses must start with https://."
    End If
End Sub

' Turns a site's web address into the form that Microsoft Graph uses, such as contoso.sharepoint.com:/sites/Planning.
Function SitePlace(address As String) As String
    Dim parts = Split(Split(Split(Trim(address), "#")[0], "?")[0], "/")
    If parts.Length < 3 Then
        Throw "Use the site's full address, such as https://contoso.sharepoint.com/sites/Planning."
    End If
    If LCase(parts[0]) <> "https:" Or parts[2] = "" Or InStrNotAny(parts[2], UrlSafe(), 1) > 0 Then
        Throw "Use the site's full address, such as https://contoso.sharepoint.com/sites/Planning."
    End If
    Dim path = ""
    For index As Integer = 3 To parts.Length - 1
        ' A browser shows the home page's address, which continues after the site's own address.
        If LCase(parts[index]) = "sitepages" Or LCase(parts[index]) = "_layouts" Then
            Return SiteAddress(parts[2], path)
        End If
        If parts[index] = "." Or parts[index] = ".." Or InStrNotAny(parts[index], UrlSafe() & "%", 1) > 0 Then
            Throw "'" & address & "' is not a site address."
        End If
        If parts[index] <> "" Then
            path = path & "/" & parts[index]
        End If
    Next index
    Return SiteAddress(parts[2], path)
End Function

Function SiteAddress(host As String, path As String) As String
    If path = "" Then
        Return host
    End If
    Return host & ":" & path
End Function

Function JoinPath(folder As String, name As String) As String
    If folder = "" Then
        Return name
    End If
    Return folder & "/" & name
End Function

Function ParentOf(path As String) As String
    Dim parts = Split(path, "/")
    Return Join(ArraySlice(parts, 0, parts.Length - 1), "/")
End Function

Function Described(path As String) As String
    If path = "" Then
        Return "the library"
    End If
    Return "'" & path & "'"
End Function

Function RequireFile(path As String) As String
    If path = "" Then
        Throw "A file or folder path is required."
    End If
    Return path
End Function

Function EncodePath(path As String) As String
    Dim parts = Split(path, "/")
    For index As Integer = 0 To parts.Length - 1
        Dim name = parts[index]
        ' SharePoint does not allow these names. "." and ".." would also change which address is requested.
        If name = "" Or name = "." Or name = ".." Or InStrAny(name, "\*<>?:|" & CharFromCode(34), 1) > 0 Then
            Throw "'" & path & "' is not a valid path. Use names separated by forward slashes, such as Reports/June.docx."
        End If
        parts[index] = EncodeText(name)
    Next index
    Return Join(parts, "/")
End Function

Function UrlSafe() As String
    Return "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~"
End Function

' Percent-encodes text for one part of a path or form.
Function EncodeText(text As String) As String
    If text = "" Then
        Return ""
    End If
    Dim bytes = BinaryUtf8(text)
    Dim safe = UrlSafe()
    Dim digits = "0123456789ABCDEF"
    Dim parts = New String[bytes.Length]
    For index As Integer = 0 To bytes.Length - 1
        Dim code = BinaryByteAt(bytes, index)
        Dim character = CharFromCode(code)
        If code < 128 And InStr(safe, character) > 0 Then
            parts[index] = character
        Else
            parts[index] = "%" & Mid(digits, code \ 16 + 1, 1) & Mid(digits, code Mod 16 + 1, 1)
        End If
    Next index
    Return Join(parts, "")
End Function
End Module
