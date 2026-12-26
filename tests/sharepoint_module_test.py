"""Runs the SharePoint module against a small imitation of Microsoft sign-in and Microsoft Graph on this computer.

python tests/sharepoint_module_test.py --runtime PATH [--runtime PATH]
"""
import argparse
import json
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, unquote, urlsplit

MODULE = Path(__file__).resolve().parents[1] / 'repository/modules/SharePoint/SharePoint.bas'
RUNTIMES = []
CHUNK = 5 * 1024 * 1024
MODIFIED = '2026-12-01T09:30:00Z'
SITE = 'contoso.sharepoint.com,1,2'


class Reply(Exception):
    def __init__(self, status, body=None, headers=None, kind='application/json'):
        self.status, self.headers, self.kind = status, headers or {}, kind
        self.content = body if isinstance(body, bytes) else b'' if body is None else json.dumps(body).encode()


def failure(status, code, message, **headers):
    return Reply(status, {'error': {'code': code, 'message': message}}, {name.replace('_', '-'): value for name, value in headers.items()})


class Service:
    """Holds the files, list and sign-in state. Each rule here is one that Microsoft documents, unless it says otherwise."""

    def __init__(self):
        self.files = {'Reports': None, 'Reports/Budget £.txt': 'Café'.encode('utf-8'), 'Reports/Empty.bin': b''}
        self.rows = {'1': {'Title': 'Kitchen', 'Cost': 12.5, 'Done': False, 'PersonLookupId': '6'}}
        self.versions = {'1': 1}
        self.token = 'first-token'
        self.pending = 1
        self.expires_in = 3600
        self.sessions = {}
        self.log = []
        self.forms = []
        self.changes_during_download = False
        self.next_link = None
        server = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = 'HTTP/1.1'

            def handle_request(self):
                body = self.rfile.read(int(self.headers.get('Content-Length') or 0))
                try:
                    server.answer(self.command, self.path, self.headers, body)
                except Reply as reply:
                    self.send_response(reply.status)
                    self.send_header('Content-Type', reply.kind)
                    self.send_header('Content-Length', str(len(reply.content)))
                    for name, value in reply.headers.items():
                        self.send_header(name, value)
                    self.end_headers()
                    self.wfile.write(reply.content)

            do_GET = do_PUT = do_POST = do_PATCH = do_DELETE = handle_request

            def log_message(self, *arguments):
                pass

        self.http = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        self.address = f'http://127.0.0.1:{self.http.server_port}'
        threading.Thread(target=self.http.serve_forever, daemon=True).start()

    def close(self):
        self.http.shutdown()
        self.http.server_close()

    def answer(self, method, target, headers, body):
        url = urlsplit(target)
        query = {name: values[0] for name, values in parse_qs(url.query).items()}
        self.log.append(f'{method} {target}')
        if url.path.startswith('/contoso/oauth2/v2.0/'):
            self.sign_in(url.path.rsplit('/', 1)[1], {name: values[0] for name, values in parse_qs(body.decode()).items()})
        if url.path.startswith(('/download/', '/upload/')):
            assert headers['Authorization'] is None, 'a preauthorised address must not receive the token'
            (self.download if url.path.startswith('/download/') else self.upload)(method, url.path, headers, body)
        if headers['Authorization'] != f'Bearer {self.token}':
            raise failure(401, 'InvalidAuthenticationToken', 'The token is not valid.')
        path = url.path.removeprefix('/v1.0')
        if path.startswith('/drives/'):
            self.drive(method, path, query, headers, body)
        self.site(method, path, query, headers, body)

    def sign_in(self, operation, form):
        self.forms.append(form)
        if form['client_id'] != 'app id&1':
            raise Reply(400, {'error': 'unauthorized_client', 'error_description': 'AADSTS700016: Unknown application. Trace ID: 12345 Timestamp: 2026-12-25 11:30:17Z'})
        if operation == 'devicecode':
            raise Reply(200, {'device_code': 'device+code', 'user_code': 'ABCD', 'message': 'Open the page and enter ABCD.'})
        if form['grant_type'] == 'urn:ietf:params:oauth:grant-type:device_code':
            assert form['device_code'] == 'device+code'
            if self.pending:
                self.pending -= 1
                raise Reply(400, {'error': 'authorization_pending', 'error_description': 'Waiting.'})
        elif form['grant_type'] == 'refresh_token':
            assert form['refresh_token'] == 'refresh/1'
            self.token = 'renewed-token'
        else:
            assert form['grant_type'] == 'client_credentials' and form['scope'].endswith('/.default')
            if form['client_secret'] != 'p@ss+word':
                raise Reply(401, {'error': 'invalid_client', 'error_description': 'AADSTS7000215: Invalid client secret provided.'})
        answer = {'access_token': self.token, 'expires_in': self.expires_in, 'token_type': 'Bearer'}
        raise Reply(200, answer if form['grant_type'] == 'client_credentials' else {**answer, 'refresh_token': 'refresh/1'})

    def item(self, path):
        content = self.files[path]
        entry = {'id': path, 'name': path.split('/')[-1], 'lastModifiedDateTime': MODIFIED, 'webUrl': 'https://example.org/' + path,
                 'size': len(content or b'')}
        return {**entry, 'folder': {}} if content is None else {**entry, 'file': {}}

    def selected(self, entry, query):
        """Limits an item to the members that $select names.

        Microsoft documents $select=id,@microsoft.graph.downloadUrl, but a real personal OneDrive left the address out of the
        answer on 26 December 2026. It gave the address when the request had no $select.
        """
        if '$select' not in query:
            return entry
        names = query['$select'].split(',')
        return {name: value for name, value in entry.items() if name in names and name != '@microsoft.graph.downloadUrl'}

    def drive(self, method, path, query, headers, body):
        match = re.fullmatch(r'/drives/([^/]+)/root(?::/([^:]+))?(?::?/(children|content|createUploadSession))?', path)
        drive, name, action = match.group(1), unquote(match.group(2) or ''), match.group(3)
        assert drive == 'main'
        if method in ('PUT', 'POST') and action != 'children':
            conflict = query.get('@microsoft.graph.conflictBehavior') or json.loads(body)['item']['@microsoft.graph.conflictBehavior']
            if name.endswith('Locked.docx'):
                raise failure(423, 'resourceLocked', 'The resource is locked.')
            if conflict == 'fail' and name in self.files:
                raise failure(409, 'nameAlreadyExists', 'An item with this name already exists.')
            if action == 'content':
                assert len(body) <= CHUNK
                self.files[name] = body
                raise Reply(201, self.item(name))
            self.sessions['1'] = [name, b'']
            raise Reply(200, {'uploadUrl': self.address + '/upload/1'})
        if name and name not in self.files:
            raise failure(404, 'itemNotFound', 'The resource could not be found.')
        if action == 'children' and method == 'POST':
            folder = json.loads(body)
            assert folder['folder'] == {}
            self.files[f"{name}/{folder['name']}".strip('/')] = None
            raise Reply(201, {})
        if action == 'children':
            names = [item for item in self.files if item.rpartition('/')[0] == name]
            start = int(query.get('$skiptoken', 0))
            page = {'value': [self.selected(self.item(item), query) for item in names[start:start + 1]]}
            if start + 1 < len(names):
                page['@odata.nextLink'] = self.next_link or f'{self.address}/v1.0{path}?$skiptoken={start + 1}'
            raise Reply(200, page)
        if method == 'DELETE':
            for item in [item for item in self.files if item == name or item.startswith(name + '/')]:
                del self.files[item]
            raise Reply(204)
        entry = self.item(name)
        if 'file' in entry:
            entry['@microsoft.graph.downloadUrl'] = self.address + '/download/' + match.group(2)
        raise Reply(200, self.selected(entry, query))

    def download(self, method, path, headers, body):
        content = self.files[unquote(path.removeprefix('/download/'))]
        first, last = map(int, headers['Range'].removeprefix('bytes=').split('-'))
        if first >= len(content):
            raise Reply(416)
        part = content[first:last + 1]
        version = '"2"' if self.changes_during_download and first else '"1"'
        raise Reply(206, part, {'Content-Range': f'bytes {first}-{first + len(part) - 1}/{len(content)}', 'ETag': version}, 'application/pdf')

    def upload(self, method, path, headers, body):
        name, received = self.sessions[path.removeprefix('/upload/')]
        if method == 'DELETE':
            self.sessions.clear()
            raise Reply(204)
        first, last, total = map(int, re.fullmatch(r'bytes (\d+)-(\d+)/(\d+)', headers['Content-Range']).groups())
        assert first == len(received) and last - first + 1 == len(body)
        assert last + 1 == total or len(body) % 327680 == 0
        if name.endswith('Full.bin') and first:
            raise failure(507, 'quotaLimitReached', 'The site is full.')
        self.sessions['1'][1] = received + body
        if last + 1 < total:
            raise Reply(202, {'nextExpectedRanges': [f'{last + 1}-']})
        self.files[name] = received + body
        raise Reply(201, self.item(name))

    def row(self, identity):
        return {'id': identity, 'eTag': f'"row,{self.versions[identity]}"', 'lastModifiedDateTime': MODIFIED, 'fields': {**self.rows[identity], 'id': identity}}

    def site(self, method, path, query, headers, body):
        if path in ('/sites/contoso.sharepoint.com:/sites/Planning%20Team', '/sites/contoso.sharepoint.com'):
            raise Reply(200, {'id': SITE, 'displayName': 'Planning', 'webUrl': 'https://contoso.sharepoint.com/sites/Planning'})
        if not path.startswith(f'/sites/{SITE}/'):
            raise failure(403, 'accessDenied', 'Access denied.')
        path = path.removeprefix(f'/sites/{SITE}')
        if path == '/drive':
            raise Reply(200, {'id': 'main', 'name': 'Documents'})
        if path == '/drives':
            raise Reply(200, {'value': [{'id': 'main', 'name': 'Documents'}, {'id': 'other', 'name': 'Archive'}]})
        if path == '/lists':
            raise Reply(200, {'value': [
                {'id': 'l1', 'displayName': 'Actions', 'list': {'hidden': False, 'template': 'genericList'}},
                {'id': 'l2', 'displayName': 'Secrets', 'list': {'hidden': True, 'template': 'genericList'}},
                {'id': 'l3', 'displayName': 'Documents', 'list': {'hidden': False, 'template': 'documentLibrary'}}]})
        if path == '/lists/l1/columns':
            def column(name, shown, read_only=False):
                return {'name': name, 'displayName': shown, 'readOnly': read_only, 'hidden': False}
            raise Reply(200, {'value': [column('LinkTitle', 'Task', True), column('LinkTitleNoMenu', 'Task', True), column('Title', 'Task'),
                                        column('Cost', 'Cost'), column('Done', 'Finished'), column('A', 'Twin'), column('B', 'Twin'),
                                        column('Person', 'Owner')]})
        if path == '/lists/l1/items' and method == 'GET':
            raise Reply(200, {'value': [self.row(identity) for identity in self.rows]})
        if path == '/lists/l1/items':
            self.rows['2'], self.versions['2'] = json.loads(body)['fields'], 1
            raise Reply(201, {'id': '2'})
        identity = path.split('/')[4]
        if identity not in self.rows:
            raise failure(404, 'itemNotFound', 'The item does not exist.')
        if method == 'GET':
            raise Reply(200, self.row(identity))
        if headers['If-Match'] != self.row(identity)['eTag']:
            raise failure(412, 'preconditionFailed', 'ETag does not match.')
        if method == 'DELETE':
            del self.rows[identity]
            raise Reply(204)
        assert method == 'PATCH' and path.endswith('/fields')
        self.rows[identity].update(json.loads(body))
        self.versions[identity] += 1
        raise Reply(200, self.rows[identity])


class SharePointTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name).resolve()
        shutil.copy(MODULE, self.folder)

    def run_program(self, program, prepare=None, answers='', signed_in=True):
        """Runs a program with each runtime against a new service, and returns the last service."""
        for runtime in RUNTIMES:
            service = Service()
            if prepare:
                prepare(service)
            source = f'''Import SharePoint
Function Failure(problem As Exception) As String
    Return "FAILED " & problem.Message
End Function
Dim client = New SharePoint.Client("contoso", "app id&1")
client.SignInAddress = "{service.address}"
client.GraphAddress = "{service.address}/v1.0"
'''
            if signed_in:
                source += '''client.UseToken("first-token")
Dim site = client.OpenSite("https://contoso.sharepoint.com/sites/Planning%20Team/SitePages/Home.aspx?web=1")
Dim library = site.Documents()
'''
            (self.folder / 'program.bas').write_text(source + program, encoding='utf-8')
            command = ['dotnet', runtime] if runtime.endswith('.dll') else [runtime]
            try:
                result = subprocess.run([*command, 'run', 'program.bas'], input=answers, capture_output=True, encoding='utf-8',
                                        cwd=self.folder, timeout=60)
            finally:
                service.close()
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            service.output = result.stdout.splitlines()
            yield service

    def attempts(self, *statements):
        """Builds a program that prints the error from each statement."""
        return ''.join(f'Try\n{statement}\nPrint "no error"\nCatch problem\nPrint Failure(problem)\nEnd Try\n' for statement in statements)

    def test_sign_in(self):
        program = '''client.SignIn(SharePoint.Access.Write)
Print client.OpenSite("https://contoso.sharepoint.com/").Name
Print client.OpenSite("https://contoso.sharepoint.com/").WebAddress
'''
        for service in self.run_program(program, lambda service: setattr(service, 'expires_in', 60), '\n\n', signed_in=False):
            prompt = 'Press Enter here when you have signed in.'
            self.assertEqual(service.output, ['Open the page and enter ABCD.', prompt, prompt, 'Planning', 'https://contoso.sharepoint.com/sites/Planning'])
            self.assertEqual(service.forms[0]['scope'], f'{service.address}/Sites.ReadWrite.All offline_access')
            self.assertEqual(service.forms[-1]['grant_type'], 'refresh_token')
            self.assertEqual(service.token, 'renewed-token')

    def test_application_sign_in(self):
        program = 'client.SignInAsApplication("p@ss+word")\nPrint client.OpenSite("https://contoso.sharepoint.com").Name\n' + self.attempts(
            'client.SignInAsApplication("wrong secret")',
            'client.SignInAddress = "http://example.org"\nclient.SignInAsApplication("p@ss+word")',
            'New SharePoint.Client("contoso/..", "app").SignInAsApplication("p@ss+word")',
            'Dim other = New SharePoint.Client("contoso", "unknown")\nother.SignInAddress = "ADDRESS"\nPrint other.BeginSignIn(SharePoint.Access.Read)',
            'Print New SharePoint.Client("contoso", "app").OpenSite("https://contoso.sharepoint.com").Name',
            'Print client.CompleteSignIn()')
        for service in self.run_program(program.replace('"ADDRESS"', 'Replace(client.GraphAddress, "/v1.0", "")'), signed_in=False):
            self.assertEqual(service.output, [
                'Planning',
                'FAILED Could not sign in to Microsoft. AADSTS7000215: Invalid client secret provided. (HTTP 401)',
                'FAILED Microsoft addresses must start with https://.',
                'FAILED The organisation must be a domain or a directory (tenant) ID.',
                'FAILED Could not sign in to Microsoft. AADSTS700016: Unknown application. (HTTP 400)',
                'FAILED Sign in before you open a site.',
                'FAILED Call BeginSignIn before CompleteSignIn.'])

    def test_files(self):
        (self.folder / 'local.bin').write_bytes(bytes(range(256)))
        program = '''For Each item In library.Items("Reports")
    Print item.Path & "|" & ToStr(item.Size) & "|" & ToStr(item.IsFolder) & "|" & FormatDateTime(item.Modified, "yyyy-MM-dd HH:mm")
Next item
Print library.Name & "|" & library.Items("")[0].Name & "|" & ToStr(library.Items("")[0].IsFolder)
Print library.ReadText("Reports/Budget £.txt")
Print library.Read("Reports/Empty.bin").Length
library.CreateFolder("Reports/2026/June")
Print library.Upload("local.bin", "Reports/2026/June/Plan #1.bin").Path
library.Download("Reports/2026/June/Plan #1.bin", "copy.bin")
library.WriteText("Reports/Note.txt", "naïve")
Print library.ReadText("Reports/Note.txt")
Print library.Exists("Reports/Note.txt")
library.Delete("Reports/Note.txt")
Print library.Exists("Reports/Note.txt")
Print library.Exists("Nowhere/Note.txt")
library.Create("New.bin", BinaryByte(7))
Print Join(site.LibraryNames(), ",") & "|" & site.OpenLibrary("documents").Name
'''
        for service in self.run_program(program):
            self.assertEqual(service.output, [
                'Reports/Budget £.txt|5|False|2026-12-01 09:30', 'Reports/Empty.bin|0|False|2026-12-01 09:30', 'Documents|Reports|True',
                'Café', '0', 'Reports/2026/June/Plan #1.bin', 'naïve', 'True', 'False', 'False', 'Archive,Documents|Documents'])
            self.assertEqual((self.folder / 'copy.bin').read_bytes(), bytes(range(256)))
            self.assertEqual(service.files['New.bin'], b'\x07')

    def test_large_files(self):
        content = bytes(range(251)) * ((2 * CHUNK + 1000) // 251)
        (self.folder / 'large.bin').write_bytes(content)
        program = '''library.Upload("large.bin", "Large.bin")
library.Download("Large.bin", "copy.bin")
''' + self.attempts('library.Create("Large.bin", ReadBinary("large.bin"))', 'library.Upload("large.bin", "Full.bin")')
        for service in self.run_program(program):
            self.assertEqual((self.folder / 'copy.bin').read_bytes(), content)
            self.assertEqual(sum(entry.startswith('PUT /upload/') for entry in service.log), 5)
            self.assertEqual(sum(entry.startswith('GET /download/') for entry in service.log), 3)
            self.assertEqual(service.output, [
                "FAILED Could not write 'Large.bin'. The name may already be in use. An item with this name already exists. (nameAlreadyExists HTTP 409)",
                "FAILED Could not write 'Full.bin'. The site is full. (quotaLimitReached HTTP 507)"])
            self.assertEqual(service.sessions, {})

    def test_changed_download(self):
        def prepare(service):
            service.files['Large.bin'] = bytes(CHUNK + 1)
            service.changes_during_download = True
        for service in self.run_program(self.attempts('Print library.Read("Large.bin").Length'), prepare):
            self.assertEqual(service.output, ["FAILED Could not read 'Large.bin'. It changed during the download. Try again."])

    def test_file_errors(self):
        program = self.attempts(
            'Print library.ReadText("Reports/Missing.txt")', 'Print library.ReadText("Reports")', 'library.WriteText("Locked.docx", "x")',
            'library.WriteText("../../../me/drive/root:/x", "x")', 'library.WriteText("Reports//x", "x")', 'library.Delete("")',
            'Dim nothingHere As BinaryData\nlibrary.Write("x", nothingHere)', 'Print site.OpenLibrary("Photos").Name',
            'Print client.OpenSite("https://contoso.sharepoint.com/sites/Private").Name', 'Print client.OpenSite("contoso.sharepoint.com").Name',
            'Print client.OpenSite("https://contoso.sharepoint.com/sites/../me").Name',
            'client.UseToken("expired")\nPrint library.Items("").Count')
        invalid = 'is not a valid path. Use names separated by forward slashes, such as Reports/June.docx.'
        for service in self.run_program(program):
            self.assertEqual(service.output, [
                "FAILED Could not read 'Reports/Missing.txt'. The resource could not be found. (itemNotFound HTTP 404)",
                "FAILED Could not read 'Reports'. It is a folder, or a file that cannot be downloaded.",
                "FAILED Could not write 'Locked.docx'. Someone has it open or checked out. The resource is locked. (resourceLocked HTTP 423)",
                f"FAILED '../../../me/drive/root:/x' {invalid}", f"FAILED 'Reports//x' {invalid}", 'FAILED A file or folder path is required.',
                "FAILED Could not write 'x'. There is no data.",
                "FAILED The site has no document library named 'Photos'. It has: Archive, Documents",
                'FAILED Could not open the site https://contoso.sharepoint.com/sites/Private. Check that this account, and the registered application, '
                'can use the site. Access denied. (accessDenied HTTP 403)',
                "FAILED Use the site's full address, such as https://contoso.sharepoint.com/sites/Planning.",
                "FAILED 'https://contoso.sharepoint.com/sites/../me' is not a site address.",
                'FAILED Could not list the library. Sign in again. The token is not valid. (InvalidAuthenticationToken HTTP 401)'])
            self.assertFalse([entry for entry in service.log if '/me' in entry])

    def test_token_stays_with_graph(self):
        for service in self.run_program(self.attempts('Print library.Items("Reports").Count'),
                                        lambda service: setattr(service, 'next_link', 'https://example.org/v1.0/more')):
            self.assertEqual(service.output, ["FAILED Could not list 'Reports'. The next page has an unexpected address."])

    def test_lists(self):
        program = '''Print Join(site.ListNames(), ",")
Dim actions = site.OpenList("actions")
Dim row = actions.Rows()[0]
Print actions.Name & "|" & row.Id & "|" & row.Text("Task") & "|" & row.Text("cost") & "|" & row.Text("Finished") & "|" & row.Text("OwnerLookupId")
Dim added = actions.Add(ParseJson("{""Task"":""Bathroom"",""Cost"":8}"))
Print added.Id & "|" & added.Text("Title") & "|" & added.Text("Finished") & "|" & ToStr(added.Value("Finished") = Nothing)
Dim changed = actions.Update(added, JsonSet(JsonObject(), "Finished", JsonFromBool(True)))
Print changed.Text("Finished") & "|" & changed.Text("Task")
''' + self.attempts('actions.Update(added, ParseJson("{""Cost"":9}"))', 'Print row.Text("Twin")', 'Print row.Text("Colour")', 'Print actions.Row("1/../2").Id',
                     'Print site.OpenList("Secrets").Name', 'actions.Delete(added)') + '''actions.Delete(changed)
Print actions.Rows().Count
'''
        for service in self.run_program(program):
            self.assertEqual(service.output, [
                'Actions', 'Actions|1|Kitchen|12.5|false|6', '2|Bathroom||True', 'true|Bathroom',
                "FAILED Could not update row 2 of 'Actions'. Someone else has changed it. Read it again, then repeat your change. "
                'ETag does not match. (preconditionFailed HTTP 412)',
                "FAILED More than one column is named 'Twin'. Use the column's internal name.", "FAILED The list has no column named 'Colour'.",
                "FAILED '1/../2' is not a row ID.", "FAILED The site has no list named 'Secrets'. It has: Actions",
                "FAILED Could not delete row 2 of 'Actions'. Someone else has changed it. Read it again, then repeat your change. "
                'ETag does not match. (preconditionFailed HTTP 412)', '1'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', required=True, action='append')
    arguments, remaining = parser.parse_known_args()
    RUNTIMES.extend(str(Path(runtime).resolve()) if Path(runtime).exists() else runtime for runtime in arguments.runtime)
    unittest.main(argv=[sys.argv[0], *remaining])
