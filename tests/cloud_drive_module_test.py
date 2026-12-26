"""Runs the CloudDrive module against small imitations of OneDrive and Dropbox, and a folder, on this computer.

python tests/cloud_drive_module_test.py --runtime PATH [--runtime PATH]
"""
import argparse
import base64
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from datetime import datetime
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

import sharepoint_module_test as sharepoint
from sharepoint_module_test import CHUNK, MODIFIED, Reply

MODULE = Path(__file__).resolve().parents[1] / 'repository/modules/CloudDrive/CloudDrive.bas'
RUNTIMES = []


class OneDrive(sharepoint.Service):
    """OneDrive and SharePoint libraries are the same service with different addresses."""

    def answer(self, method, target, headers, body):
        assert not target.startswith('/contoso/')
        target = re.sub('^/common/', '/contoso/', target)
        target = re.sub('^/v1.0/me/drive/', '/v1.0/drives/main/', target)
        super().answer(method, target, headers, body)

    def setup(self):
        return f'''Dim drive = New CloudDrive.OneDrive("app id&1")
drive.SignInAddress = "{self.address}"
drive.GraphAddress = "{self.address}/v1.0"
'''


class Dropbox(sharepoint.Service):
    """Each rule here is one that Dropbox documents, or that its own Python library relies on."""

    def __init__(self):
        super().__init__()
        self.busy = False

    def setup(self):
        return f'''Dim drive = New CloudDrive.Dropbox("app id&1")
drive.ApiAddress = "{self.address}"
drive.ContentAddress = "{self.address}/content"
'''

    def failure(self, summary, status=409):
        return Reply(status, {'error_summary': summary + '/...', 'error': {'.tag': summary.split('/')[0]}})

    def answer(self, method, target, headers, body):
        self.log.append(target)
        assert method == 'POST'
        if target == '/oauth2/token':
            self.token_request({name: values[0] for name, values in parse_qs(body.decode()).items()})
        if headers['Authorization'] != f'Bearer {self.token}':
            raise self.failure('expired_access_token', 401)
        if self.busy:
            raise Reply(429, {'error_summary': 'too_many_requests/...', 'error': {}}, {'Retry-After': '12'})
        if target.startswith('/content/2/files/'):
            assert headers['Dropbox-API-Arg'].isascii()
            self.content(target.removeprefix('/content/2/files/'), json.loads(headers['Dropbox-API-Arg']), headers, body)
        assert headers['Content-Type'].startswith('application/json')
        self.operation(target.removeprefix('/2/files/'), json.loads(body))

    def token_request(self, form):
        self.forms.append(form)
        assert form['client_id'] == 'app id&1' and 'client_secret' not in form
        if form['grant_type'] == 'refresh_token':
            assert form['refresh_token'] == 'refresh/1'
            self.token = 'renewed-token'
            raise Reply(200, {'access_token': self.token, 'expires_in': 14400, 'token_type': 'bearer'})
        assert form['grant_type'] == 'authorization_code'
        if form['code'] != 'code+1':
            raise Reply(400, {'error': 'invalid_grant', 'error_description': "code doesn't exist or has expired"})
        raise Reply(200, {'access_token': self.token, 'expires_in': self.expires_in, 'refresh_token': 'refresh/1', 'token_type': 'bearer'})

    def place(self, argument):
        if not re.fullmatch(r'(/(.|[\r\n])*)?', argument['path']) or argument['path'] == '/':
            raise Reply(400, b'Error in call: path did not match pattern', kind='text/plain')
        return argument['path'][1:]

    def entry(self, path):
        content = self.files[path]
        found = {'name': path.split('/')[-1], 'path_display': '/' + path, 'id': 'id:' + path}
        if content is None:
            return {'.tag': 'folder', **found}
        return {'.tag': 'file', **found, 'size': len(content), 'server_modified': MODIFIED, 'rev': self.revision(path),
                'is_downloadable': not path.endswith('.paper')}

    def revision(self, path):
        return hashlib.sha256(path.encode() + self.files[path]).hexdigest()[:16]

    def operation(self, name, argument):
        if name == 'list_folder/continue':
            folder, start = json.loads(argument['cursor'])
        else:
            folder, start = self.place(argument), 0
        if name.startswith('list_folder'):
            if folder and self.files.get(folder, b'') is not None:
                raise self.failure('path/not_folder' if folder in self.files else 'path/not_found')
            names = [item for item in self.files if item.rpartition('/')[0] == folder]
            raise Reply(200, {'entries': [self.entry(item) for item in names[start:start + 1]], 'has_more': start + 1 < len(names),
                              'cursor': json.dumps([folder, start + 1])})
        assert folder, 'the top folder has no metadata'
        if name == 'create_folder_v2':
            if folder in self.files:
                raise self.failure('path/conflict/folder')
            self.files[folder] = None
            raise Reply(200, {'metadata': {}})
        if folder not in self.files:
            raise self.failure('path_lookup/not_found' if name == 'delete_v2' else 'path/not_found')
        if name == 'get_metadata':
            raise Reply(200, self.entry(folder))
        assert name == 'delete_v2'
        for item in [item for item in self.files if item == folder or item.startswith(folder + '/')]:
            del self.files[item]
        raise Reply(200, {'metadata': {}})

    def content(self, name, argument, headers, body):
        if name == 'download':
            path = next(item for item, content in self.files.items() if content is not None and argument['path'] == 'rev:' + self.revision(item))
            first, last = map(int, headers['Range'].removeprefix('bytes=').split('-'))
            content = self.files[path]
            if first >= len(content):
                raise Reply(416)
            part = content[first:last + 1]
            raise Reply(206, part, {'Content-Range': f'bytes {first}-{first + len(part) - 1}/{len(content)}'}, 'application/octet-stream')
        assert headers['Content-Type'] == 'application/octet-stream' and len(body) <= CHUNK
        if name == 'upload_session/start':
            self.sessions['s1'] = body
            raise Reply(200, {'session_id': 's1'})
        if name.startswith('upload_session/'):
            assert argument['cursor'] == {'session_id': 's1', 'offset': len(self.sessions['s1'])}
            self.sessions['s1'] += body
            if name == 'upload_session/append_v2':
                raise Reply(200, b'null')
            argument, body = argument['commit'], self.sessions.pop('s1')
        path = self.place(argument)
        if path.endswith('Full.bin'):
            raise self.failure('path/insufficient_space')
        if path in self.files and (self.files[path] is None or argument['mode'] == 'add' and
                                   (argument.get('strict_conflict') or self.files[path] != body)):
            raise self.failure('path/conflict/file')
        self.files[path] = body
        found = self.entry(path)
        del found['.tag']
        raise Reply(200, found)


class Folder:
    """The iCloud backend works on a folder, so it needs no imitation."""

    def __init__(self, path):
        self.path = path
        shutil.rmtree(path, ignore_errors=True)
        (path / 'Reports').mkdir(parents=True)
        (path / 'Reports/Budget £.txt').write_text('Café', encoding='utf-8')
        (path / 'Reports/Empty.bin').write_bytes(b'')
        changed = datetime.fromisoformat(MODIFIED).timestamp()
        for item in (*path.rglob('*.*'), path / 'Reports'):
            os.utime(item, (changed, changed))

    def setup(self):
        return f'Dim drive = CloudDrive.Open("iCloud", "{self.path}")\n'

    @property
    def files(self):
        return {path.relative_to(self.path).as_posix(): None if path.is_dir() else path.read_bytes() for path in self.path.rglob('*')}

    def close(self):
        pass


class CloudDriveTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name).resolve()
        shutil.copy(MODULE, self.folder)

    def local(self):
        return Folder(self.folder / 'iCloud Drive')

    def run_program(self, program, make, prepare=None, answers='', signed_in=True):
        """Runs a program with each runtime on a new drive, and returns the last drive."""
        for runtime in RUNTIMES:
            drive = make()
            if prepare:
                prepare(drive)
            source = '''Import CloudDrive
Function Failure(problem As Exception) As String
    Return "FAILED " & problem.Message
End Function
''' + drive.setup() + ('drive.UseToken("first-token")\n' if signed_in else '')
            (self.folder / 'program.bas').write_text(source + program, encoding='utf-8')
            command = ['dotnet', runtime] if runtime.endswith('.dll') else [runtime]
            try:
                result = subprocess.run([*command, 'run', 'program.bas'], input=answers, capture_output=True, encoding='utf-8',
                                        cwd=self.folder, timeout=60)
            finally:
                drive.close()
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            drive.output = result.stdout.splitlines()
            yield drive

    def attempts(self, *statements):
        """Builds a program that prints the error from each statement."""
        return ''.join(f'Try\n{statement}\nPrint "no error"\nCatch problem\nPrint Failure(problem)\nEnd Try\n' for statement in statements)

    def test_one_program_on_every_backend(self):
        (self.folder / 'local.bin').write_bytes(bytes(range(256)))
        program = '''Sub Work(drive As CloudDrive.Drive)
    drive.CreateFolder("Reports/2026/June")
    drive.CreateFolder("Reports/2026")
    Dim added = drive.Upload("local.bin", "Reports/2026/June/Plan #1.bin")
    Print added.Name & "|" & added.Path & "|" & ToStr(added.Size) & "|" & ToStr(added.IsFolder)
    drive.Download("Reports/2026/June/Plan #1.bin", "copy.bin")
    Print drive.ReadText("Reports/Budget £.txt")
    Print drive.Read("Reports/Empty.bin").Length
    drive.WriteText("Note 😀.txt", "first")
    drive.WriteText("Note 😀.txt", "naïve")
    Print drive.ReadText("Note 😀.txt")
    drive.WriteText("Empty.txt", "")
    Print drive.Create("New.bin", BinaryByte(7)).Path
    drive.WriteText("Marked.txt", CharFromCode(65279) & "text")
    Print Len(drive.ReadText("Marked.txt"))
    Print ToStr(drive.Exists("New.bin")) & ToStr(drive.Exists("Reports")) & ToStr(drive.Exists("new/New.bin"))
End Sub
Work(drive)
''' + self.attempts('drive.Create("New.bin", BinaryByte(7))', 'drive.CreateFolder("New.bin/Inside")',
                     'Print drive.Read("Missing.txt").Length', 'Print drive.Items("Missing").Count', 'Print drive.Read("Reports").Length',
                     'drive.WriteText("../secret.txt", "x")', 'drive.WriteText("Reports//x", "x")', 'Print drive.Exists("")',
                     'Dim nothingHere As BinaryData\ndrive.Write("x", nothingHere)')
        invalid = 'is not a valid path. Use names separated by forward slashes, such as Reports/June.docx.'
        for make in (OneDrive, Dropbox, self.local):
            for drive in self.run_program(program, make):
                self.assertEqual(drive.output[:7], ['Plan #1.bin|Reports/2026/June/Plan #1.bin|256|False', 'Café', '0', 'naïve', 'New.bin', '4',
                                                    'TrueTrueFalse'])
                errors = drive.output[7:]
                tasks = ["write 'New.bin'", "create the folder 'New.bin/Inside'", "read 'Missing.txt'", "list 'Missing'", "read 'Reports'"]
                for error, task in zip(errors, tasks):
                    self.assertTrue(error.startswith(f'FAILED Could not {task}. '), error)
                self.assertEqual(errors[5:], [f"FAILED '../secret.txt' {invalid}", f"FAILED 'Reports//x' {invalid}",
                                              'FAILED A file or folder path is required.', "FAILED Could not write 'x'. There is no data."])
                self.assertEqual((self.folder / 'copy.bin').read_bytes(), bytes(range(256)))
                self.assertEqual(drive.files, {
                    'Reports': None, 'Reports/Budget £.txt': 'Café'.encode(), 'Reports/Empty.bin': b'', 'Reports/2026': None,
                    'Reports/2026/June': None, 'Reports/2026/June/Plan #1.bin': bytes(range(256)), 'Note 😀.txt': 'naïve'.encode(),
                    'Empty.txt': b'', 'New.bin': b'\x07', 'Marked.txt': '\ufefftext'.encode()})

    def test_items_and_delete(self):
        program = '''For Each folder In ["", "Reports"]
    For Each item In drive.Items(folder)
        Print item.Path & "|" & ToStr(item.IsFolder) & "|" & ToStr(item.Size) & "|" & ToStr(item.HasModified) & "|" & FormatDateTime(item.Modified, "yyyy-MM-dd HH:mm")
    Next item
Next folder
'''.replace('["", "Reports"]', 'Split("|Reports", "|")') + self.attempts('drive.Delete("Reports/Empty.bin")', 'drive.Delete("Reports")', 'drive.Delete("Reports")')
        files = ['Reports/Budget £.txt|False|5|True|2026-12-01 09:30', 'Reports/Empty.bin|False|0|True|2026-12-01 09:30']
        for make, folder_date in ((OneDrive, 'True|2026-12-01 09:30'), (Dropbox, 'False|0001-01-01 00:00'), (self.local, 'True|2026-12-01 09:30')):
            for drive in self.run_program(program, make):
                self.assertEqual(drive.output[:-1], ['Reports|True|0|' + folder_date, *files, 'no error', 'no error'])
                self.assertTrue(drive.output[-1].startswith("FAILED Could not delete 'Reports'. "), drive.output[-1])
                self.assertEqual(drive.files, {})

    def test_folders_on_this_computer(self):
        def prepare(drive):
            for name in ('Reports/2026/June/Plan.txt', 'Reports/2026/July/Plan.txt'):
                (drive.path / name).parent.mkdir(parents=True)
                (drive.path / name).write_text('Plan')
            (drive.path / 'Reports/2026/July/Plan.txt').chmod(0o444)

        program = '''Sub Show(drive As CloudDrive.Drive, folder As String)
    For Each item In drive.Items(folder)
        Print item.Path & "|" & item.Name & "|" & ToStr(item.IsFolder)
        If item.IsFolder Then
            Show(drive, item.Path)
        End If
    Next item
End Sub
Show(drive, "")
Print ToStr(drive.WriteText("Reports/2026/New.txt", "x").HasModified)
''' + self.attempts('drive.Delete("Reports/2026")', 'drive.Delete("Reports/2026/July/Plan.txt")', 'drive.Delete("Reports/2026/June")',
                     'drive.Delete("")', 'drive.Delete("..")', 'Print drive.Items("Reports/Empty.bin").Count')
        for drive in self.run_program(program, self.local, prepare):
            self.assertEqual(drive.output[:8], [
                'Reports|Reports|True', 'Reports/2026|2026|True', 'Reports/2026/July|July|True', 'Reports/2026/July/Plan.txt|Plan.txt|False',
                'Reports/2026/June|June|True', 'Reports/2026/June/Plan.txt|Plan.txt|False', 'Reports/Budget £.txt|Budget £.txt|False',
                'Reports/Empty.bin|Empty.bin|False'])
            # A file marked read-only stops the deletion before anything has gone.
            self.assertRegex(drive.output[9], "^FAILED Could not delete 'Reports/2026'. '.*Plan.txt' is protected.")
            self.assertRegex(drive.output[10], "^FAILED Could not delete 'Reports/2026/July/Plan.txt'. '.*Plan.txt' is protected.")
            self.assertEqual([drive.output[8], *drive.output[11:]], [
                'True', 'no error', 'FAILED A file or folder path is required.',
                "FAILED '..' is not a valid path. Use names separated by forward slashes, such as Reports/June.docx.",
                "FAILED Could not list 'Reports/Empty.bin'. There is no folder with this path."])
            self.assertEqual(set(drive.files), {'Reports', 'Reports/Budget £.txt', 'Reports/Empty.bin', 'Reports/2026', 'Reports/2026/New.txt',
                                                'Reports/2026/July', 'Reports/2026/July/Plan.txt'})
            (drive.path / 'Reports/2026/July/Plan.txt').chmod(0o644)  # so that Windows can clear the folder

    def test_large_files(self):
        content = bytes(range(251)) * ((2 * CHUNK + 1000) // 251)
        (self.folder / 'large.bin').write_bytes(content)
        program = '''Print drive.Upload("large.bin", "Large.bin").Size
drive.Download("Large.bin", "copy.bin")
''' + self.attempts('drive.Create("Large.bin", ReadBinary("large.bin"))', 'drive.Upload("large.bin", "Full.bin")')
        for make in (OneDrive, Dropbox):
            for drive in self.run_program(program, make):
                self.assertEqual((self.folder / 'copy.bin').read_bytes(), content)
                self.assertEqual(drive.output[0], str(len(content)))
                self.assertTrue(drive.output[1].startswith("FAILED Could not write 'Large.bin'. The name "), drive.output[1])
                self.assertIn('full', drive.output[2])
                self.assertEqual(drive.sessions, {})
                self.assertEqual(sum('/download' in entry for entry in drive.log), 3)

    def test_onedrive_sign_in(self):
        program = '''drive.SignIn(CloudDrive.Access.Write)
Print drive.Exists("Reports")
Print drive.SavedSignIn()
''' + self.attempts('drive.Organisation = "contoso/.."\ndrive.SignIn(CloudDrive.Access.Read)',
                    'drive.SignInAddress = "http://example.org"\ndrive.Organisation = "common"\ndrive.SignIn(CloudDrive.Access.Read)')
        for drive in self.run_program(program, OneDrive, lambda drive: setattr(drive, 'expires_in', 60), '\n\n', signed_in=False):
            prompt = 'Press Enter here when you have signed in.'
            self.assertEqual(drive.output, ['Open the page and enter ABCD.', prompt, prompt, 'True', 'refresh/1',
                                            'FAILED The organisation must be a domain or a directory (tenant) ID.',
                                            "FAILED The service's address must start with https://."])
            self.assertEqual(drive.forms[0]['scope'], 'Files.ReadWrite offline_access')
            self.assertEqual(drive.forms[-1]['grant_type'], 'refresh_token')

    def test_dropbox_sign_in(self):
        program = 'drive.SignIn(CloudDrive.Access.Read)\nPrint drive.Exists("Reports")\nPrint drive.SavedSignIn()\n' + self.attempts(
            'drive.BeginSignIn(CloudDrive.Access.Write)\nPrint drive.CompleteSignIn("old")')
        for drive in self.run_program(program.replace('\ndrive.BeginSignIn', '\nDim page = drive.BeginSignIn'), Dropbox,
                                      lambda drive: setattr(drive, 'expires_in', 60), '\n code+1 \n', signed_in=False):
            prompt = 'Paste the code here and press Enter.'
            self.assertEqual(drive.output[2:], [prompt, prompt, 'True', 'refresh/1',
                                                "FAILED Could not sign in to Dropbox. code doesn't exist or has expired (HTTP 400)"])
            address = urlsplit(drive.output[1])
            self.assertEqual((address.netloc, address.path), ('www.dropbox.com', '/oauth2/authorize'))
            query = {name: values[0] for name, values in parse_qs(address.query).items()}
            verifier = drive.forms[0]['code_verifier']
            self.assertRegex(verifier, '^[A-Za-z0-9_-]{43}$')
            self.assertNotEqual(verifier, drive.forms[-1]['code_verifier'])
            challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('=')
            self.assertEqual(query, {'client_id': 'app id&1', 'response_type': 'code', 'token_access_type': 'offline', 'code_challenge_method': 'S256',
                                     'code_challenge': challenge, 'scope': 'files.metadata.read files.content.read'})
            self.assertEqual(drive.forms[1]['grant_type'], 'refresh_token')

    def test_resume_sign_in(self):
        program = 'drive.ResumeSignIn("refresh/1")\nPrint drive.Exists("Reports")\n' + self.attempts(
            'drive.ResumeSignIn("")', 'Print drive.CompleteSignIn("x")', 'drive.UseToken("")\nPrint drive.Exists("Reports")')
        for make in (OneDrive, Dropbox):
            for drive in self.run_program(program, make, signed_in=False):
                self.assertEqual(drive.output, ['True', 'FAILED There is no saved sign-in to resume.', 'FAILED Call BeginSignIn before CompleteSignIn.',
                                                f'FAILED Sign in to {make.__name__} first.'])
        for drive in self.run_program('drive.SignIn(CloudDrive.Access.Write)\ndrive.ResumeSignIn(drive.SavedSignIn())\nPrint drive.Exists("Reports")\n', self.local):
            self.assertEqual(drive.output, ['True'])

    def test_onedrive_errors(self):
        program = self.attempts('Print drive.Read("Missing.txt").Length', 'drive.WriteText("Locked.docx", "x")', 'drive.WriteText("a:b", "x")',
                                'Print drive.Items("Reports").Count', 'drive.UseToken("expired")\nPrint drive.Items("").Count')
        for drive in self.run_program(program, OneDrive, lambda drive: setattr(drive, 'next_link', 'https://example.org/v1.0/more')):
            self.assertEqual(drive.output, [
                "FAILED Could not read 'Missing.txt'. The resource could not be found. (itemNotFound HTTP 404)",
                "FAILED Could not write 'Locked.docx'. Someone has it open or checked out. The resource is locked. (resourceLocked HTTP 423)",
                "FAILED 'a:b' is not a valid path. Use names separated by forward slashes, such as Reports/June.docx.",
                "FAILED Could not list 'Reports'. The next page has an unexpected address.",
                'FAILED Could not list the drive. Sign in again. The token is not valid. (InvalidAuthenticationToken HTTP 401)'])

    def test_dropbox_errors(self):
        program = self.attempts('Print drive.Read("Missing.txt").Length', 'Print drive.Read("Notes.paper").Length',
                                'drive.WriteText("Reports", "x")', 'drive.UseToken("expired")\nPrint drive.Items("").Count')
        for drive in self.run_program(program, Dropbox, lambda drive: drive.files.update({'Notes.paper': b'x'})):
            self.assertEqual(drive.output, [
                "FAILED Could not read 'Missing.txt'. There is nothing with this path. (path/not_found HTTP 409)",
                "FAILED Could not read 'Notes.paper'. It is a folder, or a file that cannot be downloaded.",
                "FAILED Could not write 'Reports'. The name is already in use. (path/conflict/file HTTP 409)",
                'FAILED Could not list the drive. Sign in again. (expired_access_token HTTP 401)'])
        for drive in self.run_program(self.attempts('Print drive.Items("").Count'), Dropbox, lambda drive: setattr(drive, 'busy', True)):
            self.assertEqual(drive.output, ['FAILED Could not list the drive. Dropbox is busy. Try again in 12 seconds. (too_many_requests HTTP 429)'])

    def test_opening(self):
        program = '''Print CloudDrive.Open("ONEDRIVE", "id").Backend & CloudDrive.Open("dropbox", "key").Backend & CloudDrive.Open("folder", ".").Backend
''' + self.attempts('Print CloudDrive.Open("Google", "id").Backend', 'Print CloudDrive.Open("iCloud", "nowhere").Backend', 'Print CloudDrive.Open("iCloud", "").Backend',
                    'drive.WriteText("Nowhere/x.txt", "x")', 'drive.WriteText("Reports", "x")', 'drive.WriteText("..\\x.txt", "x")',
                    f'drive.WriteText("{"x" * 300}", "x")')
        for drive in self.run_program(program, self.local):
            self.assertTrue(drive.output.pop().startswith(f"FAILED Could not write '{'x' * 300}'. "))
            self.assertEqual(drive.output, [
                'OneDriveDropboxFolder', "FAILED There is no 'Google' backend. Use OneDrive, Dropbox, iCloud or Folder.",
                "FAILED There is no folder at 'nowhere'. Check the path, and that the drive is set up on this computer.",
                'FAILED The iCloud backend needs the path of a folder on this computer.',
                "FAILED Could not write 'Nowhere/x.txt'. There is no folder 'Nowhere'.",
                "FAILED Could not write 'Reports'. The name is already in use.",
                "FAILED '..\\x.txt' is not a valid path. Use names separated by forward slashes, such as Reports/June.docx."])

    def test_another_backend(self):
        """The guide has this program."""
        guide = (MODULE.parents[3] / 'docs/cloud-drive.md').read_text(encoding='utf-8')
        program = re.search(r'```basic\n(Import CloudDrive\n\nClass MemoryDrive.*?)```', guide, re.S).group(1)
        for runtime in RUNTIMES:
            (self.folder / 'memory.bas').write_text(program, encoding='utf-8')
            command = ['dotnet', runtime] if runtime.endswith('.dll') else [runtime]
            result = subprocess.run([*command, 'run', 'memory.bas'], capture_output=True, encoding='utf-8', cwd=self.folder, timeout=60)
            self.assertEqual((result.returncode, result.stdout), (0, 'Hello\nTrue\nFalse\n'), result.stderr)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', required=True, action='append')
    arguments, remaining = parser.parse_known_args()
    RUNTIMES.extend(str(Path(runtime).resolve()) if Path(runtime).exists() else runtime for runtime in arguments.runtime)
    unittest.main(argv=[sys.argv[0], *remaining])
