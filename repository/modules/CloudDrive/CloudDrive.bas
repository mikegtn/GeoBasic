' Reads and writes files on cloud drives. The same methods work with every backend.
' Setup and examples: https://github.com/mikegtn/GeoBasic/blob/main/docs/cloud-drive.md
Module CloudDrive

Enum Access
    Read
    Write
End Enum

Enum ItemKind
    Missing
    File
    Folder
End Enum

' A file or folder on a drive.
Type DriveItem
    Name As String
    Path As String
    IsFolder As Boolean
    Size As Integer
    ' False if the drive does not say when the item last changed.
    HasModified As Boolean
    Modified As DateTime
End Type

' Opens a drive. The source is the application ID for OneDrive, the app key for Dropbox,
' and the folder on this computer for iCloud and Folder.
Function Open(backend As String, source As String) As Drive
    Select Case LCase(backend)
        Case "onedrive"
            Return New OneDrive(source)
        Case "dropbox"
            Return New Dropbox(source)
        Case "icloud"
            Return New FolderDrive("iCloud", source)
        Case "folder"
            Return New FolderDrive("Folder", source)
    End Select
    Throw "There is no '" & backend & "' backend. Use OneDrive, Dropbox, iCloud or Folder."
End Function

' What every drive can do. To add a backend, inherit this class and supply its abstract members.
' Paths use forward slashes and start at the top of the drive, such as "Reports/June.docx".
Abstract Class Drive
    Private backendName As String

    Protected Sub New(name As String)
        Me.backendName = name
    End Sub

    Public ReadOnly Property Backend As String
        Get
            Return Me.backendName
        End Get
    End Property

    ' True if the person brings a code back from the browser, to pass to CompleteSignIn.
    Public Overridable ReadOnly Property SignInNeedsCode As Boolean
        Get
            Return False
        End Get
    End Property

    ' False if Items leaves out folders.
    Public Overridable ReadOnly Property SupportsFolderListing As Boolean
        Get
            Return True
        End Get
    End Property

    Public Overridable ReadOnly Property SupportsDelete As Boolean
        Get
            Return True
        End Get
    End Property

    ' Signs in a person, with instructions and answers in the console. Does nothing if the drive needs no sign-in.
    Public Sub SignIn(level As Access)
        Dim instructions = Me.BeginSignIn(level)
        If instructions = "" Then
            Return
        End If
        Print instructions
        Dim prompt = "Press Enter here when you have signed in."
        If Me.SignInNeedsCode Then
            prompt = "Paste the code here and press Enter."
        End If
        Dim finished = False
        While Not finished
            Print prompt
            finished = Me.CompleteSignIn(ReadLine())
        End While
    End Sub

    ' Returns instructions to show to the person who is signing in, or "" if the drive needs no sign-in.
    Public Overridable Function BeginSignIn(level As Access) As String
        Return ""
    End Function

    ' Returns False while the person has not finished signing in.
    Public Overridable Function CompleteSignIn(code As String) As Boolean
        Return True
    End Function

    ' Returns text that signs in again later without the person. Anyone who has it can use the drive.
    Public Overridable Function SavedSignIn() As String
        Return ""
    End Function

    Public Overridable Sub ResumeSignIn(saved As String)
    End Sub

    ' Uses an access token from another program. It cannot be renewed.
    Public Overridable Sub UseToken(token As String)
    End Sub

    ' Lists the files and folders in a folder. Use "" for the top of the drive.
    Public Function Items(folder As String) As List(Of DriveItem)
        If folder <> "" Then
            Me.CheckPath(folder)
        End If
        Return Me.ListFolder(folder)
    End Function

    Public Function Exists(path As String) As Boolean
        Me.CheckPath(path)
        Return Me.FindKind(path) <> ItemKind.Missing
    End Function

    ' Reads a file of up to 256 MiB.
    Public Function Read(path As String) As BinaryData
        Me.CheckPath(path)
        Return Me.ReadFile(path)
    End Function

    Public Function ReadText(path As String) As String
        Dim text = BinaryUtf8Text(Me.Read(path))
        ' Some programs start text files with a byte-order mark, which is not part of the text.
        If Left(text, 1) = CharFromCode(65279) Then
            Return Mid(text, 2, Len(text))
        End If
        Return text
    End Function

    ' Copies a file from the drive to this computer.
    Public Sub Download(path As String, localPath As String)
        Me.Read(path).Save(localPath)
    End Sub

    ' Adds a new file. Fails if the drive already has a file with this path.
    Public Function Create(path As String, data As BinaryData) As DriveItem
        Return Me.Store(path, data, False)
    End Function

    ' Adds a file, or replaces the one that has this path.
    Public Function Write(path As String, data As BinaryData) As DriveItem
        Return Me.Store(path, data, True)
    End Function

    Public Function WriteText(path As String, text As String) As DriveItem
        Return Me.Write(path, BinaryUtf8(text))
    End Function

    ' Copies a file from this computer to the drive, replacing any file that has the same path.
    Public Function Upload(localPath As String, path As String) As DriveItem
        Return Me.Write(path, ReadBinary(localPath))
    End Function

    ' Creates a folder, and any folders above it that do not exist.
    Public Sub CreateFolder(path As String)
        Me.CheckPath(path)
        Dim current = ""
        For Each name In Split(path, "/")
            current = JoinPath(current, name)
            Select Case Me.FindKind(current)
                Case ItemKind.Missing
                    Me.AddFolder(current)
                Case ItemKind.File
                    Throw "Could not create the folder '" & path & "'. '" & current & "' is a file."
            End Select
        Next name
    End Sub

    ' Deletes a file, or a folder and everything in it.
    Public Sub Delete(path As String)
        Me.CheckPath(path)
        If Not Me.SupportsDelete Then
            Throw "Could not delete '" & path & "'. The " & Me.backendName & " backend cannot delete files."
        End If
        Me.Remove(path)
    End Sub

    ' Each backend supplies these. Paths have been checked, and are only empty for ListFolder.
    Protected Abstract Function ListFolder(folder As String) As List(Of DriveItem)
    Protected Abstract Function FindKind(path As String) As ItemKind
    Protected Abstract Function ReadFile(path As String) As BinaryData
    Protected Abstract Function WriteFile(path As String, data As BinaryData, canReplace As Boolean) As DriveItem
    Protected Abstract Sub AddFolder(path As String)
    Protected Abstract Sub Remove(path As String)

    ' Characters that names on this drive cannot have.
    Protected Overridable Function ForbiddenCharacters() As String
        Return ""
    End Function

    Private Function Store(path As String, data As BinaryData, canReplace As Boolean) As DriveItem
        Me.CheckPath(path)
        If data = Nothing Then
            Throw "Could not write '" & path & "'. There is no data."
        End If
        Return Me.WriteFile(path, data, canReplace)
    End Function

    Private Sub CheckPath(path As String)
        If path = "" Then
            Throw "A file or folder path is required."
        End If
        For Each name In Split(path, "/")
            ' "." and ".." would reach other folders.
            If name = "" Or name = "." Or name = ".." Or InStrAny(name, Me.ForbiddenCharacters(), 1) > 0 Then
                Throw InvalidPath(path)
            End If
        Next name
    End Sub
End Class

' A drive that a web service provides. Holds the sign-in and renews it.
Abstract Class WebDrive Inherits Drive
    Private clientId As String
    Private accessToken As String
    Private refreshToken As String
    Private expires As DateTime

    Protected Sub New(name As String, applicationId As String)
        MyBase.New(name)
        Me.clientId = applicationId
    End Sub

    Public Overrides Function SavedSignIn() As String
        Return Me.refreshToken
    End Function

    Public Overrides Sub ResumeSignIn(saved As String)
        If saved = "" Then
            Throw "There is no saved sign-in to resume."
        End If
        Me.refreshToken = saved
        Me.RenewToken()
    End Sub

    Public Overrides Sub UseToken(token As String)
        Me.accessToken = token
        Me.refreshToken = ""
    End Sub

    Protected Abstract Function TokenAddress() As String

    ' Requests a range of bytes. The source is whatever the backend passed to ReadParts.
    Protected Abstract Function RequestPart(source As String, range As String) As HttpResponse

    ' Throws a clear error if the request failed. The task completes the sentence "Could not ...".
    Protected Abstract Function Expect(task As String, response As HttpResponse) As HttpResponse

    Protected Function EncodedClientId() As String
        Return EncodeText(Me.clientId)
    End Function

    Protected Function Headers() As Dictionary(Of String,String)
        If Me.accessToken = "" Then
            Throw "Sign in to " & Me.Backend & " first."
        End If
        If Me.refreshToken <> "" And UtcNow() >= Me.expires Then
            Me.RenewToken()
        End If
        Dim result = New Dictionary(Of String,String)()
        result["Authorization"] = HttpBearerAuth(Me.accessToken)
        Return result
    End Function

    Protected Function RequestToken(form As String) As HttpResponse
        Return PostForm(Me.TokenAddress(), "client_id=" & Me.EncodedClientId() & "&" & form)
    End Function

    Protected Sub AcceptToken(response As HttpResponse)
        If Not response.IsSuccess Then
            Throw SignInFailure(Me.Backend, response)
        End If
        Dim answer = ParseJson(response.Body)
        Me.accessToken = TextMember(answer, "access_token")
        ' Dropbox keeps the same refresh token, and Microsoft usually sends a new one.
        If TextMember(answer, "refresh_token") <> "" Then
            Me.refreshToken = TextMember(answer, "refresh_token")
        End If
        ' Renew five minutes early, so that a token does not expire during a request.
        Me.expires = UtcNow() + Seconds(JsonInt(JsonGet(answer, "expires_in")) - 300)
    End Sub

    Protected Function ReadParts(task As String, source As String) As BinaryData
        Dim parts = New List(Of BinaryData)()
        Dim received = 0
        Dim total = 1
        Dim version = ""
        While received < total
            Dim response = Me.RequestPart(source, "bytes=" & ToStr(received) & "-" & ToStr(received + PartSize() - 1))
            If response.StatusCode = 416 And received = 0 Then
                ' An empty file has no first byte to ask for.
                Return BinaryUtf8("")
            End If
            Dim part = Me.Expect(task, response).Data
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

    Private Sub RenewToken()
        Me.AcceptToken(Me.RequestToken("grant_type=refresh_token&refresh_token=" & EncodeText(Me.refreshToken)))
    End Sub
End Class

' OneDrive for a personal, work or school account, through Microsoft Graph.
Class OneDrive Inherits WebDrive
    ' The organisation's domain or directory (tenant) ID, for an application that only one organisation can use.
    Public Property Organisation As String
    Public Property SignInAddress As String
    Public Property GraphAddress As String
    Private deviceCode As String

    Public Sub New(applicationId As String)
        MyBase.New("OneDrive", applicationId)
        Me.Organisation = "common"
        Me.SignInAddress = "https://login.microsoftonline.com"
        Me.GraphAddress = "https://graph.microsoft.com/v1.0"
    End Sub

    Public Overrides Function BeginSignIn(level As Access) As String
        Dim scope = "Files.Read offline_access"
        If level = Access.Write Then
            scope = "Files.ReadWrite offline_access"
        End If
        Dim form = "client_id=" & Me.EncodedClientId() & "&scope=" & EncodeText(scope)
        Dim response = PostForm(Me.AccountAddress("devicecode"), form)
        If Not response.IsSuccess Then
            Throw SignInFailure(Me.Backend, response)
        End If
        Dim answer = ParseJson(response.Body)
        Me.deviceCode = TextMember(answer, "device_code")
        Return TextMember(answer, "message")
    End Function

    ' The person types the code in the browser, so there is none to pass here.
    Public Overrides Function CompleteSignIn(code As String) As Boolean
        If Me.deviceCode = "" Then
            Throw "Call BeginSignIn before CompleteSignIn."
        End If
        Dim grant = EncodeText("urn:ietf:params:oauth:grant-type:device_code")
        Dim response = Me.RequestToken("grant_type=" & grant & "&device_code=" & EncodeText(Me.deviceCode))
        Dim reason = TextMember(ReadAnswer(response), "error")
        If reason = "authorization_pending" Or reason = "slow_down" Then
            Return False
        End If
        Me.AcceptToken(response)
        Me.deviceCode = ""
        Return True
    End Function

    Protected Overrides Function TokenAddress() As String
        Return Me.AccountAddress("token")
    End Function

    Protected Overrides Function ForbiddenCharacters() As String
        Return "\*<>?:|" & CharFromCode(34)
    End Function

    Protected Overrides Function ListFolder(folder As String) As List(Of DriveItem)
        Dim results = New List(Of DriveItem)()
        Dim task = "list " & Described(folder)
        Dim address = Me.Place(folder, "children") & "?$select=id,name,size,folder,lastModifiedDateTime"
        While address <> ""
            ' The access token goes with this request, so it must stay with the same service.
            If Left(address, Len(Me.GraphAddress) + 1) <> Me.GraphAddress & "/" Then
                Throw "Could not " & task & ". The next page has an unexpected address."
            End If
            Dim page = ParseJson(Me.Send(task, "GET", address, Nothing).Body)
            Dim entries = JsonGet(page, "value")
            For index As Integer = 0 To JsonLength(entries) - 1
                results.Add(Me.ReadItem(JsonAt(entries, index), folder))
            Next index
            address = TextMember(page, "@odata.nextLink")
        End While
        Return results
    End Function

    Protected Overrides Function FindKind(path As String) As ItemKind
        Dim response = HttpRequest("GET", Me.Place(path, "") & "?$select=id,folder", Me.Headers())
        If response.StatusCode = 404 Then
            Return ItemKind.Missing
        End If
        If Member(ParseJson(Me.Expect("look for '" & path & "'", response).Body), "folder") <> Nothing Then
            Return ItemKind.Folder
        End If
        Return ItemKind.File
    End Function

    Protected Overrides Function ReadFile(path As String) As BinaryData
        Dim task = "read '" & path & "'"
        Dim found = ParseJson(Me.Send(task, "GET", Me.Place(path, "") & "?$select=id,@microsoft.graph.downloadUrl", Nothing).Body)
        Dim address = TextMember(found, "@microsoft.graph.downloadUrl")
        If address = "" Then
            Throw NotDownloadable(task)
        End If
        Return Me.ReadParts(task, address)
    End Function

    ' Download and upload addresses already carry permission, so these requests must not include the access token.
    Protected Overrides Function RequestPart(source As String, range As String) As HttpResponse
        Dim headers = New Dictionary(Of String,String)()
        headers["Range"] = range
        Return HttpRequest("GET", source, headers)
    End Function

    Protected Overrides Function WriteFile(path As String, data As BinaryData, canReplace As Boolean) As DriveItem
        Dim task = "write '" & path & "'"
        Dim conflict = "fail"
        If canReplace Then
            conflict = "replace"
        End If
        Dim response As HttpResponse
        If data.Length <= PartSize() Then
            Dim address = Me.Place(path, "content") & "?@microsoft.graph.conflictBehavior=" & conflict
            response = Me.Expect(task, HttpRequest("PUT", address, data, "application/octet-stream", Me.Headers()))
        Else
            Dim details = JsonSet(JsonObject(), "@microsoft.graph.conflictBehavior", JsonFromString(conflict))
            Dim session = Me.Send(task, "POST", Me.Place(path, "createUploadSession"), JsonSet(JsonObject(), "item", details))
            response = Me.WriteParts(task, TextMember(ParseJson(session.Body), "uploadUrl"), data)
        End If
        Return Me.ReadItem(ParseJson(response.Body), ParentOf(path))
    End Function

    Protected Overrides Sub AddFolder(path As String)
        Dim folder = JsonSet(JsonSet(JsonObject(), "name", JsonFromString(NameOf(path))), "folder", JsonObject())
        folder = JsonSet(folder, "@microsoft.graph.conflictBehavior", JsonFromString("fail"))
        Me.Send("create the folder '" & path & "'", "POST", Me.Place(ParentOf(path), "children"), folder)
    End Sub

    Protected Overrides Sub Remove(path As String)
        Me.Send("delete '" & path & "'", "DELETE", Me.Place(path, ""), Nothing)
    End Sub

    Protected Overrides Function Expect(task As String, response As HttpResponse) As HttpResponse
        If response.IsSuccess Then
            Return response
        End If
        Dim details = Member(ReadAnswer(response), "error")
        Dim advice = ""
        Select Case response.StatusCode
            Case 401
                advice = "Sign in again."
            Case 403
                advice = "Check that you signed in with the access that this needs."
            Case 409
                advice = "The name may already be in use."
            Case 423
                advice = "Someone has it open or checked out."
            Case 429, 503
                advice = BusyAdvice(Me.Backend, response)
        End Select
        Throw Failure(task, advice, TextMember(details, "message"), TextMember(details, "code"), response)
    End Function

    Private Function Send(task As String, method As String, address As String, body As JsonValue) As HttpResponse
        If body = Nothing Then
            Return Me.Expect(task, HttpRequest(method, address, Me.Headers()))
        End If
        Return Me.Expect(task, HttpRequest(method, address, JsonText(body), "application/json", Me.Headers()))
    End Function

    Private Function WriteParts(task As String, address As String, data As BinaryData) As HttpResponse
        Dim response As HttpResponse
        Dim sent = 0
        Try
            While sent < data.Length
                Dim size = Min(PartSize(), data.Length - sent)
                Dim headers = New Dictionary(Of String,String)()
                headers["Content-Range"] = "bytes " & ToStr(sent) & "-" & ToStr(sent + size - 1) & "/" & ToStr(data.Length)
                response = Me.Expect(task, HttpRequest("PUT", address, BinarySlice(data, sent, size), "application/octet-stream", headers))
                sent = sent + size
            End While
        Catch problem
            ' Remove the parts that arrived. OneDrive also removes them itself when the upload expires.
            Try
                HttpRequest("DELETE", address)
            Catch
            End Try
            Throw problem
        End Try
        Return response
    End Function

    ' Returns the address of an item, or of an action on it.
    Private Function Place(path As String, action As String) As String
        CheckAddress(Me.GraphAddress)
        Dim address = Me.GraphAddress & "/me/drive/root"
        If path <> "" Then
            address = address & ":/" & EncodePath(path)
        End If
        If action = "" Then
            Return address
        End If
        If path <> "" Then
            address = address & ":"
        End If
        Return address & "/" & action
    End Function

    Private Function AccountAddress(operation As String) As String
        If Me.Organisation = "" Or InStrNotAny(Me.Organisation, UrlSafe(), 1) > 0 Then
            Throw "The organisation must be a domain or a directory (tenant) ID."
        End If
        Return Me.SignInAddress & "/" & Me.Organisation & "/oauth2/v2.0/" & operation
    End Function

    Private Function ReadItem(source As JsonValue, folder As String) As DriveItem
        Dim isFolder = Member(source, "folder") <> Nothing
        Dim size = JsonInt(JsonGet(source, "size"))
        Return MakeItem(folder, TextMember(source, "name"), isFolder, size, TextMember(source, "lastModifiedDateTime"))
    End Function
End Class

Class Dropbox Inherits WebDrive
    Public Property SignInAddress As String
    Public Property ApiAddress As String
    Public Property ContentAddress As String
    Private verifier As String

    Public Sub New(appKey As String)
        MyBase.New("Dropbox", appKey)
        Me.SignInAddress = "https://www.dropbox.com"
        Me.ApiAddress = "https://api.dropboxapi.com"
        Me.ContentAddress = "https://content.dropboxapi.com"
    End Sub

    Public Overrides ReadOnly Property SignInNeedsCode As Boolean
        Get
            Return True
        End Get
    End Property

    Public Overrides Function BeginSignIn(level As Access) As String
        Dim scope = "files.metadata.read files.content.read"
        If level = Access.Write Then
            scope = scope & " files.content.write"
        End If
        ' The verifier proves that the program which finishes the sign-in is the one that began it.
        Me.verifier = RandomText()
        Dim address = Me.SignInAddress & "/oauth2/authorize?client_id=" & Me.EncodedClientId() & "&response_type=code"
        address = address & "&token_access_type=offline&code_challenge_method=S256&code_challenge=" & Challenge(Me.verifier)
        address = address & "&scope=" & EncodeText(scope)
        Dim advice = "To sign in, open this page in a web browser and allow access. Dropbox then shows a code to copy."
        Return advice & CharFromCode(10) & address
    End Function

    Public Overrides Function CompleteSignIn(code As String) As Boolean
        If Me.verifier = "" Then
            Throw "Call BeginSignIn before CompleteSignIn."
        End If
        If Trim(code) = "" Then
            Return False
        End If
        Me.AcceptToken(Me.RequestToken("grant_type=authorization_code&code=" & EncodeText(Trim(code)) & "&code_verifier=" & Me.verifier))
        Me.verifier = ""
        Return True
    End Function

    Protected Overrides Function TokenAddress() As String
        Return Me.ApiAddress & "/oauth2/token"
    End Function

    Protected Overrides Function ListFolder(folder As String) As List(Of DriveItem)
        Dim results = New List(Of DriveItem)()
        Dim task = "list " & Described(folder)
        Dim page = Me.Ask(task, "list_folder", Me.PathArgument(folder))
        Dim more = True
        While more
            Dim entries = JsonGet(page, "entries")
            For index As Integer = 0 To JsonLength(entries) - 1
                results.Add(Me.ReadItem(JsonAt(entries, index), folder))
            Next index
            more = JsonBool(JsonGet(page, "has_more"))
            If more Then
                page = Me.Ask(task, "list_folder/continue", JsonSet(JsonObject(), "cursor", JsonGet(page, "cursor")))
            End If
        End While
        Return results
    End Function

    Protected Overrides Function FindKind(path As String) As ItemKind
        Dim response = Me.Post("get_metadata", Me.PathArgument(path))
        If response.StatusCode = 409 And InStr(TextMember(ReadAnswer(response), "error_summary"), "not_found") > 0 Then
            Return ItemKind.Missing
        End If
        If TextMember(ParseJson(Me.Expect("look for '" & path & "'", response).Body), ".tag") = "folder" Then
            Return ItemKind.Folder
        End If
        Return ItemKind.File
    End Function

    Protected Overrides Function ReadFile(path As String) As BinaryData
        Dim task = "read '" & path & "'"
        Dim found = Me.Ask(task, "get_metadata", Me.PathArgument(path))
        If TextMember(found, ".tag") <> "file" Or Not JsonBool(JsonGet(found, "is_downloadable")) Then
            Throw NotDownloadable(task)
        End If
        ' Asking for this revision keeps every part from the same version of the file.
        Return Me.ReadParts(task, "rev:" & TextMember(found, "rev"))
    End Function

    Protected Overrides Function RequestPart(source As String, range As String) As HttpResponse
        Dim headers = Me.ContentHeaders(JsonSet(JsonObject(), "path", JsonFromString(source)))
        headers["Range"] = range
        Return HttpRequest("POST", Me.ContentAddress & "/2/files/download", headers)
    End Function

    Protected Overrides Function WriteFile(path As String, data As BinaryData, canReplace As Boolean) As DriveItem
        Dim task = "write '" & path & "'"
        Dim commit = JsonSet(Me.PathArgument(path), "autorename", JsonFromBool(False))
        If canReplace Then
            commit = JsonSet(commit, "mode", JsonFromString("overwrite"))
        Else
            ' Without strict_conflict, Dropbox accepts a file that has the same contents as the one already there.
            commit = JsonSet(JsonSet(commit, "mode", JsonFromString("add")), "strict_conflict", JsonFromBool(True))
        End If
        Dim response As HttpResponse
        If data.Length <= PartSize() Then
            response = Me.SendData(task, "upload", commit, data)
        Else
            response = Me.WriteParts(task, commit, data)
        End If
        Return Me.ReadItem(ParseJson(response.Body), ParentOf(path))
    End Function

    Protected Overrides Sub AddFolder(path As String)
        Me.Ask("create the folder '" & path & "'", "create_folder_v2", Me.PathArgument(path))
    End Sub

    Protected Overrides Sub Remove(path As String)
        Me.Ask("delete '" & path & "'", "delete_v2", Me.PathArgument(path))
    End Sub

    Protected Overrides Function Expect(task As String, response As HttpResponse) As HttpResponse
        If response.IsSuccess Then
            Return response
        End If
        Dim answer = ReadAnswer(response)
        Dim summary = TextMember(answer, "error_summary")
        Dim message = TextMember(Member(answer, "user_message"), "text")
        If response.StatusCode = 400 And summary = "" Then
            ' Dropbox explains a request that it cannot accept in plain text.
            message = response.Body
        End If
        Throw Failure(task, Me.Advice(summary, response), message, Split(summary, "/.")[0], response)
    End Function

    ' A summary is a path of error names that ends with dots, such as path/not_found/...
    Private Function Advice(summary As String, response As HttpResponse) As String
        If InStr(summary, "not_found") > 0 Then
            Return "There is nothing with this path."
        End If
        If InStr(summary, "conflict") > 0 Then
            Return "The name is already in use."
        End If
        If InStr(summary, "insufficient_space") > 0 Then
            Return "The Dropbox is full."
        End If
        If InStr(summary, "missing_scope") > 0 Then
            Return "Sign in with the access that this needs, and check the app's permissions in the Dropbox App Console."
        End If
        Select Case response.StatusCode
            Case 401
                Return "Sign in again."
            Case 429, 503
                Return BusyAdvice(Me.Backend, response)
        End Select
        Return ""
    End Function

    Private Function Ask(task As String, operation As String, argument As JsonValue) As JsonValue
        Return ParseJson(Me.Expect(task, Me.Post(operation, argument)).Body)
    End Function

    Private Function Post(operation As String, argument As JsonValue) As HttpResponse
        CheckAddress(Me.ApiAddress)
        Return HttpRequest("POST", Me.ApiAddress & "/2/files/" & operation, JsonText(argument), "application/json", Me.Headers())
    End Function

    Private Function SendData(task As String, operation As String, argument As JsonValue, data As BinaryData) As HttpResponse
        Dim address = Me.ContentAddress & "/2/files/" & operation
        Return Me.Expect(task, HttpRequest("POST", address, data, "application/octet-stream", Me.ContentHeaders(argument)))
    End Function

    Private Function WriteParts(task As String, commit As JsonValue, data As BinaryData) As HttpResponse
        Dim started = Me.SendData(task, "upload_session/start", JsonObject(), BinarySlice(data, 0, PartSize()))
        Dim session = JsonGet(ParseJson(started.Body), "session_id")
        Dim sent = PartSize()
        While data.Length - sent > PartSize()
            Me.SendData(task, "upload_session/append_v2", Me.UploadPosition(session, sent), BinarySlice(data, sent, PartSize()))
            sent = sent + PartSize()
        End While
        Dim last = JsonSet(Me.UploadPosition(session, sent), "commit", commit)
        Return Me.SendData(task, "upload_session/finish", last, BinarySlice(data, sent, data.Length - sent))
    End Function

    Private Function UploadPosition(session As JsonValue, offset As Integer) As JsonValue
        Dim cursor = JsonSet(JsonSet(JsonObject(), "session_id", session), "offset", JsonFromInt(offset))
        Return JsonSet(JsonObject(), "cursor", cursor)
    End Function

    Private Function ContentHeaders(argument As JsonValue) As Dictionary(Of String,String)
        CheckAddress(Me.ContentAddress)
        Dim headers = Me.Headers()
        ' JsonText writes accented letters as \u codes, which a header needs.
        headers["Dropbox-API-Arg"] = JsonText(argument)
        Return headers
    End Function

    Private Function PathArgument(path As String) As JsonValue
        Dim place = ""
        If path <> "" Then
            place = "/" & path
        End If
        Return JsonSet(JsonObject(), "path", JsonFromString(place))
    End Function

    Private Function ReadItem(source As JsonValue, folder As String) As DriveItem
        If TextMember(source, ".tag") = "folder" Then
            Return MakeItem(folder, TextMember(source, "name"), True, 0, "")
        End If
        Return MakeItem(folder, TextMember(source, "name"), False, JsonInt(JsonGet(source, "size")), TextMember(source, "server_modified"))
    End Function
End Class

' A folder on this computer. Apple has no web service for iCloud Drive files, so the iCloud backend uses
' the folder that Apple's own software keeps up to date.
Class FolderDrive Inherits Drive
    Private root As String

    Public Sub New(name As String, folder As String)
        MyBase.New(name)
        If folder = "" Then
            Throw "The " & name & " backend needs the path of a folder on this computer."
        End If
        Me.root = ForwardSlashes(FullPath(folder))
        If Right(Me.root, 1) <> "/" Then
            Me.root = Me.root & "/"
        End If
        If Not DirectoryExists(Me.root) Then
            Throw "There is no folder at '" & folder & "'. Check the path, and that the drive is set up on this computer."
        End If
    End Sub

    ' GeoBasic 0.46 cannot list folders or delete files.
    Public Overrides ReadOnly Property SupportsFolderListing As Boolean
        Get
            Return False
        End Get
    End Property

    Public Overrides ReadOnly Property SupportsDelete As Boolean
        Get
            Return False
        End Get
    End Property

    Protected Overrides Function ForbiddenCharacters() As String
        Return "\:"
    End Function

    Protected Overrides Function ListFolder(folder As String) As List(Of DriveItem)
        Dim place = Me.root
        If folder <> "" Then
            place = Me.Place(folder) & "/"
        End If
        If Not DirectoryExists(place) Then
            Throw "Could not list " & Described(folder) & ". There is no folder with this path."
        End If
        Dim results = New List(Of DriveItem)()
        For Each file In ListFiles(place)
            results.Add(MakeItem(folder, Mid(file, Len(place) + 1, Len(file)), False, FileSize(file), ""))
        Next file
        Return results
    End Function

    Protected Overrides Function FindKind(path As String) As ItemKind
        If DirectoryExists(Me.Place(path)) Then
            Return ItemKind.Folder
        End If
        If FileExists(Me.Place(path)) Then
            Return ItemKind.File
        End If
        Return ItemKind.Missing
    End Function

    Protected Overrides Function ReadFile(path As String) As BinaryData
        If Not FileExists(Me.Place(path)) Then
            Throw "Could not read '" & path & "'. There is no file with this path."
        End If
        Try
            Return ReadBinary(Me.Place(path))
        Catch problem
            Throw "Could not read '" & path & "'. " & problem.Message
        End Try
    End Function

    Protected Overrides Function WriteFile(path As String, data As BinaryData, canReplace As Boolean) As DriveItem
        Dim kind = Me.FindKind(path)
        If kind = ItemKind.Folder Or (kind = ItemKind.File And Not canReplace) Then
            Throw "Could not write '" & path & "'. The name is already in use."
        End If
        If ParentOf(path) <> "" And Not DirectoryExists(Me.root & ParentOf(path)) Then
            Throw "Could not write '" & path & "'. There is no folder '" & ParentOf(path) & "'."
        End If
        Try
            data.Save(Me.Place(path))
        Catch problem
            Throw "Could not write '" & path & "'. " & problem.Message
        End Try
        Return MakeItem(ParentOf(path), NameOf(path), False, data.Length, "")
    End Function

    Protected Overrides Sub AddFolder(path As String)
        CreateDirectory(Me.Place(path))
    End Sub

    Protected Overrides Sub Remove(path As String)
        Throw "Could not delete '" & path & "'."
    End Sub

    Private Function Place(path As String) As String
        Dim result = Me.root & path
        ' Windows ignores spaces and dots at the end of a name, so such a name could reach another file.
        If ForwardSlashes(FullPath(result)) <> result Then
            Throw InvalidPath(path)
        End If
        Return result
    End Function
End Class

' Requests and errors -----------------------------------------------------------------------------------------------

' Microsoft asks for parts of 5 to 10 MiB in multiples of 320 KiB. The smaller size suits slower connections.
Function PartSize() As Integer
    Return 5242880
End Function

Function PostForm(address As String, form As String) As HttpResponse
    CheckAddress(address)
    Return HttpRequest("POST", address, form, "application/x-www-form-urlencoded")
End Function

' Passwords and tokens go to these addresses, so they must be encrypted unless they stay on this computer.
Sub CheckAddress(address As String)
    Dim localAddress = Left(address, 17) = "http://localhost:" Or Left(address, 17) = "http://127.0.0.1:"
    If Left(address, 8) <> "https://" And Not localAddress Then
        Throw "The service's address must start with https://."
    End If
End Sub

Function Failure(task As String, advice As String, message As String, code As String, response As HttpResponse) As String
    Dim result = "Could not " & task & ". "
    If advice <> "" Then
        result = result & advice & " "
    End If
    If message <> "" Then
        result = result & Trim(message) & " "
    End If
    Return result & "(" & Trim(code & " HTTP " & ToStr(response.StatusCode)) & ")"
End Function

Function BusyAdvice(service As String, response As HttpResponse) As String
    Dim delay = FirstHeader(response, "Retry-After")
    If delay = "" Then
        Return service & " is busy. Try again in a few minutes."
    End If
    Return service & " is busy. Try again in " & delay & " seconds."
End Function

Function NotDownloadable(task As String) As String
    Return "Could not " & task & ". It is a folder, or a file that cannot be downloaded."
End Function

Function SignInFailure(service As String, response As HttpResponse) As String
    Dim answer = ReadAnswer(response)
    ' Microsoft adds its own trace numbers after the explanation.
    Dim description = Trim(Split(TextMember(answer, "error_description"), "Trace ID:")[0])
    If description = "" Then
        description = TextMember(answer, "error")
    End If
    Return "Could not sign in to " & service & ". " & description & " (HTTP " & ToStr(response.StatusCode) & ")"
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

Function MakeItem(folder As String, name As String, isFolder As Boolean, size As Integer, modified As String) As DriveItem
    Dim result As DriveItem
    result.Name = name
    result.Path = JoinPath(folder, name)
    result.IsFolder = isFolder
    result.Size = size
    If modified <> "" Then
        result.HasModified = True
        result.Modified = ParseDateTime(modified)
    End If
    Return result
End Function

' Paths -------------------------------------------------------------------------------------------------------------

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

Function NameOf(path As String) As String
    Dim parts = Split(path, "/")
    Return parts[parts.Length - 1]
End Function

Function Described(folder As String) As String
    If folder = "" Then
        Return "the drive"
    End If
    Return "'" & folder & "'"
End Function

Function InvalidPath(path As String) As String
    Return "'" & path & "' is not a valid path. Use names separated by forward slashes, such as Reports/June.docx."
End Function

Function ForwardSlashes(path As String) As String
    Return Replace(path, "\", "/")
End Function

Function EncodePath(path As String) As String
    Dim parts = Split(path, "/")
    For index As Integer = 0 To parts.Length - 1
        parts[index] = EncodeText(parts[index])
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

' Proof of the sign-in ----------------------------------------------------------------------------------------------

' Returns 64 random hexadecimal digits. GeoBasic has no routine for this, so they come from SQLite.
Function RandomText() As String
    Dim source = New Database("SQLite", "Data Source=:memory:")
    source.Open()
    Try
        Return source.QuerySql("SELECT hex(randomblob(32)) AS digits")[0]["digits"].ToStr()
    Finally
        source.Close()
    End Try
End Function

' The verifier's SHA-256 checksum, in the form of Base64 that web addresses use.
Function Challenge(verifier As String) As String
    Return Replace(Replace(Replace(BinarySha256(BinaryUtf8(verifier)).Base64, "+", "-"), "/", "_"), "=", "")
End Function
End Module
