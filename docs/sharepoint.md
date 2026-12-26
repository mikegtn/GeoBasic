# The SharePoint module

The SharePoint module reads and writes files and lists on SharePoint Online sites, through Microsoft Graph. It needs
GeoBasic 0.46 or later. It does not work with SharePoint Server on an organisation's own servers.

The module has been tested against an imitation of SharePoint, and not yet on a real site. Try it on a test site
before you rely on it.

**Use version 1.0.1 or later to read files.** Version 1.0.0 asks for a file in a way that failed on a real personal
OneDrive, which uses the same Microsoft service. It is likely to fail on SharePoint too, with "It is a folder, or a file
that cannot be downloaded." To get the new version, run `geobasic update-module SharePoint`.

```powershell
geobasic install-module SharePoint
```

```basic
Import SharePoint

Dim client = New SharePoint.Client("contoso.onmicrosoft.com", "11111111-2222-3333-4444-555555555555")
client.SignIn(SharePoint.Access.Write)

Dim site = client.OpenSite("https://contoso.sharepoint.com/sites/Planning")
Dim documents = site.Documents()

For Each item In documents.Items("Reports")
    Print item.Name & "  " & FormatDateTime(item.Modified, "dd/MM/yyyy")
Next item

documents.Download("Reports/June.docx", "June.docx")
documents.Upload("July.docx", "Reports/July.docx")
```

`New SharePoint.Client` takes the organisation's domain or directory (tenant) ID, then an application ID. You can copy
the site's address from a browser, including the address of its home page.

## Register an application, once

Microsoft only accepts sign-ins from a registered application. Someone who can register applications in your
organisation needs to do this once, in the [Microsoft Entra admin center](https://entra.microsoft.com):

1. Under **App registrations**, select **New registration**. Choose accounts in this organisation only.
2. On the application's **Overview** page, copy the **Application (client) ID**. The program needs it, and it is not a
   secret.
3. Under **API permissions**, add the Microsoft Graph permission `Sites.Read.All` for reading or `Sites.ReadWrite.All`
   for reading and writing. Choose **Delegated permissions** if people will sign in, or **Application permissions** for a
   program that runs unattended.
4. If people will sign in, open **Authentication** and set **Allow public client flows** to **Yes**.
5. Grant admin consent. Application permissions always need it. For delegated permissions, it depends on your
   organisation's rules.

Delegated permissions never give someone more access than they already have on a site. Application permissions cover
every site in the organisation. To limit an unattended program to chosen sites, use `Sites.Selected` instead and ask a
SharePoint administrator to grant it access to each one.

## Sign in

| Method | Use |
|---|---|
| `SignIn(level As SharePoint.Access)` | A person signs in. Prints a code to enter at a Microsoft web page, then waits for Enter |
| `BeginSignIn(level As SharePoint.Access) As String`, `CompleteSignIn() As Boolean` | The same, for a program with a window. Show the text that `BeginSignIn` returns. `CompleteSignIn` returns False until the person has finished |
| `SignInAsApplication(clientSecret As String)` | The application signs in as itself, for unattended programs |
| `UseToken(token As String)` | Uses a Microsoft Graph access token from another program |

`SharePoint.Access` is `Read` or `Write`. Choose `Read` unless the program changes something.

`SignIn` uses Microsoft's device code flow. Microsoft
[recommends that organisations block it](https://learn.microsoft.com/entra/identity/conditional-access/policy-block-authentication-flows)
where they can, because attackers misuse it. If your organisation does, use `SignInAsApplication` or `UseToken`. For a
quick trial with `UseToken`, take a token from [Graph Explorer](https://developer.microsoft.com/graph/graph-explorer). The
[CloudDrive guide](cloud-drive.md#set-up-onedrive-once) explains how. For SharePoint, consent to `Sites.Read.All` or
`Sites.ReadWrite.All` instead.

The module renews sign-ins while the program runs, except for tokens given to `UseToken`, which usually last about an
hour. It never saves passwords, secrets or tokens. Do not write a client secret in a program's source. From
GeoBasic 0.47, save it once with `geobasic save-credential SharePoint` and read it with the Credentials module:

```basic
Import Credentials
Import SharePoint

Dim secret = Credentials.Read("SharePoint")
If secret = Nothing Then
    Throw "Save the client secret first: geobasic save-credential SharePoint"
End If

Dim client = New SharePoint.Client("contoso.onmicrosoft.com", "11111111-2222-3333-4444-555555555555")
client.SignInAsApplication(ToStr(secret))
```

## Files and folders

`site.Documents()` opens the main document library. `site.OpenLibrary(name)` opens another, and `site.LibraryNames()`
lists them. Paths start at the library and use forward slashes, such as `Reports/June.docx`.

| Library member | Behaviour |
|---|---|
| `Items(folder As String) As List(Of SharePoint.LibraryItem)` | Lists a folder. Use `""` for the top of the library |
| `Exists(path As String) As Boolean` | Tests for a file or folder |
| `Read(path As String) As BinaryData` | Reads a file |
| `ReadText(path As String) As String` | Reads a UTF-8 text file |
| `Download(path As String, localPath As String)` | Copies a file to this computer |
| `Create(path As String, data As BinaryData) As SharePoint.LibraryItem` | Adds a file, and fails if there is already one with this path |
| `Write(path As String, data As BinaryData) As SharePoint.LibraryItem` | Adds or replaces a file |
| `WriteText(path As String, text As String) As SharePoint.LibraryItem` | Adds or replaces a UTF-8 text file |
| `Upload(localPath As String, path As String) As SharePoint.LibraryItem` | Copies a file from this computer, replacing any file with this path |
| `CreateFolder(path As String)` | Creates a folder and any missing folders above it |
| `Delete(path As String)` | Moves a file, or a folder and its contents, to the site's recycle bin |

A `LibraryItem` has `Id`, `Name`, `Path`, `IsFolder`, `Size`, `Modified` (UTC) and `WebAddress`. A file can be up to
256 MiB, which is the limit for `BinaryData`. Files over 5 MiB are sent and received in parts.

`Write`, `WriteText` and `Upload` replace a file without asking. SharePoint keeps the earlier version if the library has
version history turned on.

## Lists

```basic
Dim actions = site.OpenList("Actions")
For Each row In actions.Rows()
    Print row.Text("Title") & ": " & row.Text("Owner name")
Next row

Dim values = JsonSet(JsonObject(), "Title", JsonFromString("Check the budget"))
Dim added = actions.Add(values)
Dim changed = actions.Update(added, JsonSet(JsonObject(), "Cost", JsonFromInt(250)))
```

| Member | Behaviour |
|---|---|
| `site.ListNames() As String[]` | Names the site's lists. Leaves out hidden lists and document libraries |
| `site.OpenList(name As String) As SharePoint.SiteList` | Opens a list |
| `list.Rows() As List(Of SharePoint.ListRow)` | Reads every row |
| `list.Row(id As String) As SharePoint.ListRow` | Reads one row |
| `list.Add(values As JsonValue) As SharePoint.ListRow` | Adds a row |
| `list.Update(row As SharePoint.ListRow, values As JsonValue) As SharePoint.ListRow` | Changes the named columns and leaves the others |
| `list.Delete(row As SharePoint.ListRow)` | Deletes a row |
| `row.Text(column As String) As String` | A column as text, or `""` if it is empty |
| `row.Value(column As String) As JsonValue` | A column as JSON, or Nothing if it is empty |
| `row.Id`, `row.Modified`, `row.Version` | The row's number, last change (UTC) and version |

Name a column as people see it, or by SharePoint's internal name. `Update` and `Delete` fail if someone else has changed
the row since your program read it.

SharePoint gives a person, or a lookup to another list, as a row number. Add `LookupId` to the column's name to read or
write it, such as `row.Text("OwnerLookupId")`.

## Errors

Every failure raises an exception that says what could not be done, what to try, and Microsoft's own code:

```text
Could not write 'Reports/June.docx'. Someone has it open or checked out. The resource is locked. (resourceLocked HTTP 423)
```

If SharePoint is busy, the message says how long to wait. The module does not try again by itself.

## Other Microsoft Graph requests

`client.Fetch(task, path)` reads JSON from any Microsoft Graph path, and `client.FetchAll(task, path)` reads every page
of a collection. `client.Send(task, method, path, body, version)` makes a change. The task completes the sentence
"Could not ..." in errors, and `version` can be `""`.

For a Microsoft cloud other than the worldwide one, set `client.SignInAddress` and `client.GraphAddress` before signing
in.
