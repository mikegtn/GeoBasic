# The CloudDrive module

The CloudDrive module reads and writes files on cloud drives. A program uses the same methods for every drive, and
chooses the backend by name. Version 1.1.0 needs GeoBasic 0.48 or later. If version 1.0.1 is installed with GeoBasic
0.47, it keeps working, but the module cannot be installed or updated there until you upgrade GeoBasic.

| Backend | Reaches the drive through | The source is |
|---|---|---|
| `OneDrive` | Microsoft Graph, for personal, work and school accounts | An application ID |
| `Dropbox` | The Dropbox API | An app key |
| `iCloud` | The iCloud Drive folder on this computer | The folder's path |
| `Folder` | Any other folder, such as one that Google Drive keeps up to date | The folder's path |

**Version 1.0.0 cannot read files from a personal OneDrive.** `Read`, `ReadText` and `Download` stop with "It is a folder,
or a file that cannot be downloaded." Version 1.0.1 corrects this. Version 1.1.0 takes the random part
of a Dropbox sign-in from the operating system's secure generator. To update, run `geobasic update-module CloudDrive`.

The module has been tested with real accounts on all three services. On each one, it created, listed, read, replaced and
deleted files and folders, and copied a 6 MiB file in both directions:

- **OneDrive:** version 1.0.1 with a personal account, using a token from Graph Explorer.
- **Dropbox:** version 1.0.0, which also resumed a saved sign-in. Version 1.0.1 does not change this backend. Version 1.1.0
  changes how it signs in, and has only been tested against an imitation of Dropbox.
- **iCloud Drive:** version 1.0.0 with iCloud for Windows. The files reached iCloud.com. iCloud can undo a deletion that is
  made too soon: see [Set up iCloud Drive](#set-up-icloud-drive).

These have not been tested:

- Signing in to OneDrive with `SignIn`, and a work or school account.
- Renewing a Dropbox sign-in that expires while a program runs.
- Restoring a file from Recently Deleted on iCloud.com. Files that the module deleted did appear there.

Try the module on files that you can afford to lose before you rely on it.

```powershell
geobasic install-module CloudDrive
```

```basic
Import CloudDrive

Dim drive = CloudDrive.Open("OneDrive", "11111111-2222-3333-4444-555555555555")
drive.SignIn(CloudDrive.Access.Write)

For Each item In drive.Items("Reports")
    Print item.Name & "  " & ToStr(item.Size)
Next item

drive.Download("Reports/June.docx", "June.docx")
drive.Upload("July.docx", "Reports/July.docx")
```

To use a different drive, change the first line after the import. The rest of the program stays the same:

```basic
Dim drive = CloudDrive.Open("Dropbox", "abcdefghijklmno")
Dim drive = CloudDrive.Open("iCloud", JoinPath(HomeDirectory(), "iCloudDrive"))
```

Write a routine that takes a `CloudDrive.Drive`, and it works with all of them.

## Files and folders

Paths start at the top of the drive and use forward slashes, such as `Reports/June.docx`.

| Drive member | Behaviour |
|---|---|
| `Items(folder As String) As List(Of CloudDrive.DriveItem)` | Lists a folder. Use `""` for the top of the drive |
| `Exists(path As String) As Boolean` | Tests for a file or folder |
| `Read(path As String) As BinaryData` | Reads a file |
| `ReadText(path As String) As String` | Reads a UTF-8 text file |
| `Download(path As String, localPath As String)` | Copies a file to this computer |
| `Create(path As String, data As BinaryData) As CloudDrive.DriveItem` | Adds a file, and fails if there is already one with this path |
| `Write(path As String, data As BinaryData) As CloudDrive.DriveItem` | Adds or replaces a file |
| `WriteText(path As String, text As String) As CloudDrive.DriveItem` | Adds or replaces a UTF-8 text file |
| `Upload(localPath As String, path As String) As CloudDrive.DriveItem` | Copies a file from this computer, replacing any file with this path |
| `CreateFolder(path As String)` | Creates a folder and any missing folders above it |
| `Delete(path As String)` | Deletes a file, or a folder and its contents |
| `Backend As String` | The backend's name |

A `DriveItem` has `Name`, `Path`, `IsFolder`, `Size`, `HasModified` and `Modified` (UTC). A file can be up to 256 MiB,
which is the limit for `BinaryData`. Files over 5 MiB are sent and received in parts.

`Write`, `WriteText` and `Upload` replace a file without asking. Create a file's folder before writing to it, because not
every backend creates missing folders.

`Delete` removes a folder with everything in it. What you can get back depends on the drive:

| Backend | Deleted files |
|---|---|
| `OneDrive` | Go to the OneDrive recycle bin |
| `Dropbox` | Go to **Deleted files** on the Dropbox website |
| `iCloud` | Go to [Recently Deleted](https://support.apple.com/guide/icloud/recover-deleted-files-mmae56ea1ca5/icloud) on iCloud.com, where Apple says that they stay for 30 days. They do not go to the Windows Recycle Bin |
| `Folder` | Are gone, unless the software that looks after the folder keeps a copy |

The backends differ in these ways:

- `HasModified` is False for folders on Dropbox. `Modified` then has no meaning.
- `iCloud` and `Folder` do not delete a file that is marked read-only, or a folder that contains one. Nothing is deleted
  in that case.
- Dropbox cannot download some online documents, such as Paper documents. OneDrive cannot download notebooks.

## Sign in

`iCloud` and `Folder` need no sign-in, and ignore these members. A program can therefore call them for any drive.

| Member | Use |
|---|---|
| `SignIn(level As CloudDrive.Access)` | A person signs in with a web browser, following instructions in the console |
| `BeginSignIn(level As CloudDrive.Access) As String` | Starts the same sign-in for a program with a window. Show the instructions that it returns. `""` means that no sign-in is needed |
| `SignInNeedsCode As Boolean` | True if the person must bring a code back from the browser, as with Dropbox |
| `CompleteSignIn(code As String) As Boolean` | Finishes the sign-in. Pass the code, or `""` if there is none. Returns False until the person has finished |
| `SavedSignIn() As String`, `ResumeSignIn(saved As String)` | Signs in again on another day without the person |
| `UseToken(token As String)` | Uses an access token from another program, for a few hours at most |

`CloudDrive.Access` is `Read` or `Write`. Choose `Read` unless the program changes something.

The module renews a sign-in while the program runs, and never saves it. If a program must run without a person, keep the
text from `SavedSignIn` and pass it to `ResumeSignIn` next time. Save the new text at the end of each run, because it can
change. Anyone who has this text can use the drive, so protect it like a password. The Credentials module keeps it in the
operating system's own credential store:

```basic
Import CloudDrive
Import Credentials

Dim drive = CloudDrive.Open("Dropbox", "abcdefghijklmno")
Dim saved = Credentials.Read("Report backup, Dropbox")
If saved = Nothing Then
    drive.SignIn(CloudDrive.Access.Write)
Else
    drive.ResumeSignIn(ToStr(saved))
End If

drive.Upload("July.docx", "Reports/July.docx")
Credentials.Save("Report backup, Dropbox", drive.SavedSignIn())
```

Credentials holds up to 2,560 bytes. This has not been tried with a real OneDrive sign-in, which may be longer.
`Credentials.Save` raises an exception if the text does not fit.

To cancel a saved sign-in, remove the application from your Microsoft or Dropbox account.

## Set up OneDrive, once

Microsoft only accepts sign-ins from a registered application. In the
[Microsoft Entra admin center](https://entra.microsoft.com):

1. Under **App registrations**, select **New registration**. Choose **Any Entra ID Tenant + Personal Microsoft accounts**.
2. On the application's **Overview** page, copy the **Application (client) ID**. It is not a secret.
3. Under **API permissions**, add the Microsoft Graph delegated permission `Files.Read` for reading or `Files.ReadWrite`
   for reading and writing.
4. Open **Authentication** and set **Allow public client flows** to **Yes**.

Microsoft [no longer registers applications](https://learn.microsoft.com/en-us/answers/questions/1663127/question-regarding-notification-about-being-requir)
for a personal account by itself. You need a directory, which comes with a Microsoft 365 organisation or an Azure
subscription. The registered application can then sign in personal accounts.

For a quick trial without registering anything, take a token from
[Graph Explorer](https://developer.microsoft.com/graph/graph-explorer) and pass it to `UseToken`:

1. Sign in, and enter the query `https://graph.microsoft.com/v1.0/me/drive/root/children`.
2. Under **Modify permissions**, consent to `Files.Read`, or to `Files.ReadWrite` for writing.
3. Press **F12** to open the browser's developer tools, and choose the **Network** tab. Then select **Run query**.
4. Select the `children` request and copy the value of its `Authorization` header, without the word `Bearer`.

In a test with a personal account, OneDrive refused the token from Graph Explorer's own **Access token** tab with a 403
error, even after consent to `Files.Read`. The cause is not known. Anyone who has a token can use the drive until it
expires, so do not save it in a program or share it.

An organisation can require an administrator to approve the application, or block this kind of sign-in. If the application
is for one organisation only, say which:

```basic
Dim drive = New CloudDrive.OneDrive("11111111-2222-3333-4444-555555555555")
drive.Organisation = "contoso.onmicrosoft.com"
```

The backend opens the OneDrive of the person who signs in. For SharePoint sites, use the
[SharePoint module](sharepoint.md).

## Set up Dropbox, once

1. In the [Dropbox App Console](https://www.dropbox.com/developers/apps), select **Create app** and **Scoped access**.
2. Choose **App folder** to limit programs to one new folder, or **Full Dropbox** for everything. With **App folder**,
   paths start at that folder.
3. On the **Permissions** tab, turn on `files.metadata.read` and `files.content.read`. For writing, also turn on
   `files.content.write`. Select **Submit**.
4. On the **Settings** tab, copy the **App key**. It is not a secret, and the module does not need the app secret.

If you change the permissions later, sign in again.

## Set up iCloud Drive

Apple does not offer a web service for iCloud Drive files. Its developer services only reach the data that belongs to an
app, so the `iCloud` backend uses the folder that Apple's own software keeps up to date.

On Windows, install iCloud for Windows and turn on iCloud Drive. The folder is `iCloudDrive` in your user folder, such as
`C:\Users\Sam\iCloudDrive`. On a Mac, it is `Library/Mobile Documents/com~apple~CloudDocs` in your home folder.

A file that you write is on this computer at once. Apple's software uploads it afterwards, while you are signed in to
iCloud, and can take a while to do so. Files that are stored only online can be listed and deleted without a download,
and reading one downloads it first. To make sure that files can be read without a connection, right-click the folder in
File Explorer and choose
[Always keep on this device](https://support.apple.com/guide/icloud-windows/icw8531ad6b7/icloud).

The module works with the folder, not with iCloud itself, so it cannot tell whether a change has reached iCloud:

- **Check that iCloud for Windows is signed in.** If it is signed out, the module still writes files to the folder without
  an error, but they are not uploaded until you sign in.
- **Let an upload finish before you delete the file or its folder.** In tests, a folder that was deleted 3 or 10 seconds
  after its files were written came back within a second, with some of its contents. Folders that were deleted after the
  upload had finished stayed deleted. For 6 MiB, that took about 20 seconds on the test computer. `Delete` reports no
  error in either case.
- **Allow time after you sign in again.** In one test, the files were uploaded when iCloud was signed in again, and were
  deleted less than three minutes later. iCloud refused the deletion and put everything back. The cause is not known.

The **Status** column in File Explorer shows whether an item is still being uploaded. If a deleted folder comes back,
wait until its upload has finished, then delete it again.

## Errors

Every failure raises an exception that says what could not be done, what to try and the service's own code:

```text
Could not write 'Reports/June.docx'. Someone has it open or checked out. The resource is locked. (resourceLocked HTTP 423)
```

If a service is busy, the message says how long to wait. The module does not try again by itself.

## Add a backend

`CloudDrive.Drive` is an abstract class. A new backend inherits it and supplies the six members below. The class
checks paths before it calls them, and provides everything else. This one keeps files in memory, which is useful for
testing a program:

```basic
Import CloudDrive

Class MemoryDrive Inherits CloudDrive.Drive
    Private files As Dictionary(Of String,BinaryData)

    Public Sub New()
        MyBase.New("Memory")
        Me.files = New Dictionary(Of String,BinaryData)()
    End Sub

    Protected Overrides Function ListFolder(folder As String) As List(Of CloudDrive.DriveItem)
        Dim results = New List(Of CloudDrive.DriveItem)()
        For Each file In Me.files
            If CloudDrive.ParentOf(file.Key) = folder Then
                results.Add(CloudDrive.MakeItem(folder, CloudDrive.NameOf(file.Key), False, file.Value.Length, ""))
            End If
        Next file
        Return results
    End Function

    Protected Overrides Function FindKind(path As String) As CloudDrive.ItemKind
        If Me.files.ContainsKey(path) Then
            Return CloudDrive.ItemKind.File
        End If
        Return CloudDrive.ItemKind.Missing
    End Function

    Protected Overrides Function ReadFile(path As String) As BinaryData
        Return Me.files[path]
    End Function

    Protected Overrides Function WriteFile(path As String, data As BinaryData, canReplace As Boolean) As CloudDrive.DriveItem
        If Me.files.ContainsKey(path) And Not canReplace Then
            Throw "Could not write '" & path & "'. The name is already in use."
        End If
        Me.files[path] = data
        Return CloudDrive.MakeItem(CloudDrive.ParentOf(path), CloudDrive.NameOf(path), False, data.Length, "")
    End Function

    Protected Overrides Sub AddFolder(path As String)
    End Sub

    Protected Overrides Sub Remove(path As String)
        Me.files.Remove(path)
    End Sub
End Class

Dim drive As CloudDrive.Drive = New MemoryDrive()
drive.WriteText("Note.txt", "Hello")
Print drive.ReadText("Note.txt")
Print drive.Exists("Note.txt")
drive.Delete("Note.txt")
Print drive.Exists("Note.txt")
```

For a service on the web, inherit `CloudDrive.WebDrive` instead. It also holds the sign-in, renews it and downloads files
in parts.
