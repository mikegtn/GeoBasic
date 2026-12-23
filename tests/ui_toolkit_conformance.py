"""Run the same GeoBasic form with the installed graphical backends.

Requires the relevant Python toolkit dependencies and a graphical desktop
(or an appropriate virtual display). Supply any subset with --backend.
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile


PROGRAM = """
Class FormModel
    Public Property Station As String
    Public Property Express As Boolean
    Public Property Status As String
End Class

Dim model = New FormModel()
model.Station = "Bath Spa"
model.Status = "Ready"
Dim backend = ReadLine()
Dim window = New UIWindow("Station form", backend)
window.LoadFile("ui-form.xml")
Dim save = New UIElement("Button", "save")
save.Text = "Save"
window.Find("form").Add(save)
window.Find("station").Bind(model, "Station", "Text", True)
window.Find("express").Bind(model, "Express", "Checked", True)
window.Find("status").Bind(model, "Status")

Try
    window.Show()
    Print window.IsOpen
    Print window.Find("station").Text
    model.Station = "Bristol Temple Meads"
    model.Express = True
    model.Status = "Updated"
    window.Refresh()
    Print window.Find("station").Text
    Print window.Find("express").Checked
    Print window.Find("status").Text
    save.Text = "Submit"
    save.Enabled = False
    window.Width = 550
    window.Height = 360
    window.Refresh()
    Print window.Find("save").Text
    Dim event = window.NextEvent(0)
    Print event = Nothing
    If event <> Nothing Then
        Print event.Kind
        Print event.Name
        Print event.Text
        Print event.Checked
    End If
Finally
    window.Close()
End Try
Print window.IsOpen
"""

EXPECTED = [
    "True", "Bath Spa", "Bristol Temple Meads", "True",
    "Updated", "Submit", "True", "False",
]

RICH_PROGRAM = """
Class Station
    Public Name As String
    Public Code As String
    Public Miles As Integer
End Class
Class Model
    Public Stations As List(Of Station)
    Public Selection As Integer
End Class
Dim model = New Model()
model.Stations = New List(Of Station)()
Dim first = New Station()
first.Name = "Bath Spa"
first.Code = "BTH"
first.Miles = 106
model.Stations.Add(first)
Dim second = New Station()
second.Name = "Bristol Temple Meads"
second.Code = "BRI"
second.Miles = 118
model.Stations.Add(second)
model.Selection = -1
Dim backend = ReadLine()
Dim window = New UIWindow("Stations", backend)
window.LoadFile("ui-controls.xml")
Dim stations = window.Find("stations")
Dim choice = window.Find("choice")
Dim details = window.Find("details")
stations.BindItems(model, "Stations", "Name")
choice.BindItems(model, "Stations", "Name")
details.BindRows(model, "Stations")
stations.Bind(model, "Selection", "SelectedIndex", True)
choice.Bind(model, "Selection", "SelectedIndex", True)
details.Bind(model, "Selection", "SelectedIndex", True)
Try
    window.Show()
    Print stations.Items.Len()
    Print CsvCell(details.Data, 1, 1)
    Print details.SelectedIndex
    model.Selection = 1
    window.Refresh()
    Print stations.SelectedText
    Print choice.SelectedIndex
    Print details.SelectedText
    second.Name = "Bristol"
    window.Find("about").Enabled = False
    window.Find("open").Visible = False
    window.Find("status").Row = 4
    details.RowSpan = 2
    window.Refresh()
    Print CsvCell(details.Data, 1, 0)
    Print choice.SelectedText
    model.Stations.RemoveAt(1)
    model.Selection = -1
    window.Refresh()
    Print stations.Items.Len()
    Print details.SelectedIndex
    Dim event = window.NextEvent(0)
    Print event = Nothing
    If event <> Nothing Then
        Print event.Kind
        Print event.Name
        Print event.SelectedIndex
    End If
Finally
    window.Close()
End Try
Print window.IsOpen
"""

RICH_EXPECTED = [
    "2", "BRI", "-1", "Bristol Temple Meads", "1", "Bristol Temple Meads",
    "Bristol", "Bristol", "1", "-1", "True", "False",
]

DATABASE_PROGRAM = """
Dim backend = ReadLine()
Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
db.CreateTable(New DBTable("stations").Column("id", "Integer").Column("name", "String").PrimaryKey("id"))
Dim window = New UIWindow("Database stations", backend)
window.LoadFile("ui-controls.xml")
Dim stations = window.Find("stations")
Dim choice = window.Find("choice")
Dim details = window.Find("details")
Dim query = New DBQuery("stations")
Dim names = query.ProjectAs("name", "Name").OrderBy("id")
stations.BindQuery(db, names)
choice.BindQuery(db, names)
details.BindQuery(db, query.ProjectAs("name", "Name").ProjectAs("id", "Id").OrderBy("id"))
Try
    window.Show()
    Print CsvRows(details.Data)
    Print details.Columns.Len()
    Print stations.Items.Len()
    Dim row = New Dictionary(Of String,DBValue)()
    row.Add("id", New DBValue(1))
    row.Add("name", New DBValue("Bath Spa"))
    Transaction
        db.Insert("stations", row)
        row["id"] = New DBValue(2)
        row["name"] = New DBValue("Bristol Temple Meads")
        db.Insert("stations", row)
    End Transaction
    window.Refresh()
    Print stations.Items.Len()
    Print choice.Items[1]
    Print CsvCell(details.Data, 1, 1)
    stations.SelectedIndex = 1
    choice.SelectedIndex = 1
    details.SelectedIndex = 1
    db.Delete(query.Where("id", "=", New DBValue(2)))
    Dim event = window.NextEvent(0)
    Print stations.SelectedIndex
    Print choice.SelectedIndex
    Print details.SelectedIndex
    Print CsvRows(details.Data)
    Print stations.Items[0]
    Print event = Nothing
Finally
    window.Close()
    db.Close()
End Try
Print window.IsOpen
"""

DATABASE_EXPECTED = [
    "0", "2", "0", "2", "Bristol Temple Meads", "2",
    "-1", "-1", "-1", "1", "Bath Spa", "True", "False",
]

EDITABLE_PROGRAM = """
Dim backend = ReadLine()
Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
Dim schema = New DBTable("stations").Column("id", "Integer").Column("name", "String").Column("platforms", "Integer").PrimaryKey("id")
db.CreateTable(schema)
Dim row = New Dictionary(Of String,DBValue)()
row.Add("id", New DBValue(1))
row.Add("name", New DBValue("Bath"))
row.Add("platforms", New DBValue(2))
db.Insert("stations", row)
Dim window = New UIWindow("Editable stations", backend)
window.LoadFile("ui-controls.xml")
Dim grid = window.Find("details")
Dim query = New DBQuery("stations").ProjectAs("id", "Id").ProjectAs("name", "Station").ProjectAs("platforms", "Platforms")
grid.BindEditableQuery(db, query, schema, Split("Station,Platforms", ","))
Try
    window.Show()
    Print grid.Editable
    Print grid.EditableColumns[0]
    Dim edit = grid.ProposeEdit(0, 1, "Bath Spa")
    Transaction
        Print grid.CommitEdit(edit)
    End Transaction
    window.Refresh()
    Print CsvCell(grid.Data, 0, 1)
    Dim quantity = grid.ProposeEdit(0, 2, "4")
    Try
        Transaction
            grid.CommitEdit(quantity)
            Throw "rollback"
        End Transaction
    Catch err
        Print err.Message
    End Try
    window.Refresh()
    Print CsvCell(grid.Data, 0, 2)
    Print grid.CommitEdit(quantity)
    window.Refresh()
    Print CsvCell(grid.Data, 0, 2)
    Print grid.Unbind("Data")
    Print grid.Editable
Finally
    window.Close()
    db.Close()
End Try
"""

EDITABLE_EXPECTED = ["True", "Station", "True", "Bath Spa", "rollback", "2", "True", "4", "True", "False"]

RECORD_PROGRAM = """
Dim backend = ReadLine()
Dim db = New Database("SQLite", ":memory:")
db.Open()
Dim parentSchema = New DBTable("regions").Column("id", "Integer").Column("label", "String").PrimaryKey("id")
Dim childSchema = New DBTable("stations").Column("id", "Integer").Column("region", "Integer").Column("name", "String").PrimaryKey("id").ForeignKey("region", "regions", "id")
db.CreateTable(parentSchema)
db.CreateTable(childSchema)
Dim parent = New Dictionary(Of String,DBValue)()
parent.Add("id", New DBValue(1))
parent.Add("label", New DBValue("West"))
db.Insert("regions", parent)
parent["id"] = New DBValue(2)
parent["label"] = New DBValue("East")
db.Insert("regions", parent)
Dim row = New Dictionary(Of String,DBValue)()
row.Add("id", New DBValue(1))
row.Add("region", New DBValue(1))
row.Add("name", New DBValue("Bath"))
db.Insert("stations", row)
row["id"] = New DBValue(2)
row["region"] = New DBValue(2)
row["name"] = New DBValue("London")
db.Insert("stations", row)
Dim window = New UIWindow("Regions and stations", backend)
window.LoadXml("<Window><DataGrid Name=""master""/><DataGrid Name=""detail""/><StackPanel Name=""form""><TextBox Name=""key""/><TextBox Name=""name""/></StackPanel></Window>")
Dim master = window.Find("master")
Dim detail = window.Find("detail")
Dim form = window.Find("form")
Dim keyField = window.Find("key")
Dim nameField = window.Find("name")
master.BindQuery(db, New DBQuery("regions").ProjectAs("id", "Key").ProjectAs("label", "Region").OrderBy("id"))
detail.BindEditableQuery(db, New DBQuery("stations").ProjectAs("id", "Key").ProjectAs("region", "Region").ProjectAs("name", "Name").OrderBy("id"), childSchema, Split("Name", ","))
detail.BindDetail(master, Split("Key", ","), Split("region", ","))
Dim fields = New Dictionary(Of String,String)()
fields.Add("key", "Key")
fields.Add("name", "Name")
form.BindForm(detail, fields)
Try
    window.Show()
    Print CsvRows(detail.Data)
    master.SelectedIndex = 0
    window.Refresh()
    detail.SelectedIndex = 0
    window.Refresh()
    Print nameField.Text
    nameField.Text = "Bath Spa"
    Transaction
        Print form.CommitForm()
    End Transaction
    window.Refresh()
    form.ReloadForm()
    Print nameField.Text
    form.BeginInsert(detail.ProposeInsert())
    keyField.Text = "3"
    nameField.Text = "Bristol"
    Print form.CommitForm()
    window.Refresh()
    form.ReloadForm()
    Print CsvRows(detail.Data)
    Transaction
        Print detail.DeleteRecord(detail.ProposeDelete(0))
    End Transaction
    window.Refresh()
    Print CsvCell(detail.Data, 0, 2)
    master.SelectedIndex = 1
    window.Refresh()
    Print CsvCell(detail.Data, 0, 2)
Finally
    window.Close()
    db.Close()
End Try
"""

RECORD_EXPECTED = ["0", "Bath", "True", "Bath Spa", "True", "2", "True", "Bristol", "London"]

SPREADSHEET_PROGRAM = """
Dim backend = ReadLine()
Dim db = New Database("Spreadsheet", ReadLine())
db.Open()
Dim window = New UIWindow("Workbook form", backend)
window.LoadXml("<Window><DataGrid Name=""grid""/><StackPanel Name=""form""><TextBox Name=""platforms""/></StackPanel></Window>")
Dim grid = window.Find("grid")
Dim form = window.Find("form")
Dim field = window.Find("platforms")
Dim schema = New DBTable("Stations").Column("_Row", "Integer").Column("Platforms", "Integer").Column("Total", "Integer").PrimaryKey("_Row")
grid.BindEditableQuery(db, New DBQuery("Stations").Project(Split("_Row,Platforms,Total", ",")), schema, Split("Platforms", ","))
Try
    window.Show()
    Print CsvCell(grid.Data, 0, 2)
    Transaction
        Print grid.CommitEdit(grid.ProposeEdit(0, 1, "4"))
    End Transaction
    window.Refresh()
    Print CsvCell(grid.Data, 0, 2)
    grid.SelectedIndex = 0
    Dim fields = New Dictionary(Of String,String)()
    fields.Add("platforms", "Platforms")
    form.BindForm(grid, fields)
    Print field.Text
    field.Text = "5"
    Transaction
        Print form.CommitForm()
    End Transaction
    window.Refresh()
    form.ReloadForm()
    Print CsvCell(grid.Data, 0, 2)
Finally
    window.Close()
    db.Close()
End Try
"""

SPREADSHEET_EXPECTED = ["6", "True", "8", "4", "True", "10"]

CANVAS_PROGRAM = """
Dim window = New UIWindow("Canvas conformance", ReadLine())
window.LoadFile("ui-canvas.xml")
Dim view = window.Find("drawing")
Dim raster = New UICanvas(120, 60)
raster.Clear("#FFFFFF")
raster.DrawRectangle(0, 0, 30, 30, "#FF0000", True)
view.Canvas = raster
Try
    window.Show()
    Print view.Canvas.GetPixel(10, 10)
    raster.DrawEllipse(60, 5, 30, 30, "#0000FF", True)
    window.Refresh()
    Print raster.GetPixel(75, 20)
    raster.Save("test-canvas.png")
    Dim copy = New UICanvas(1, 1)
    copy.Load("test-canvas.png")
    Print copy.Width
    Print copy.Height
    view.Canvas = Nothing
    window.Refresh()
    Print view.Canvas = Nothing
    copy.Resize(60, 30)
    view.Canvas = copy
    window.Refresh()
    Print view.Canvas.Width
Finally
    window.Close()
End Try
"""

CANVAS_EXPECTED = ["#FFFF0000", "#FF0000FF", "120", "60", "True", "60"]


WEB_PROGRAM = """
Dim backend = ReadLine()
Dim address = ReadLine()
Dim window = New UIWindow("Web canvas", backend)
window.LoadFile("ui-canvas.xml")
Dim surface = New UICanvas(120, 60)
surface.Clear("red")
surface.LoadHtml("<html><title>Inline</title><body>GeoBasic</body></html>")
window.Find("drawing").Canvas = surface
Try
    window.Show()
    Dim ignored = window.NextEvent(Seconds(1))
    Print surface.IsWebPage
    surface.LoadWebPage(address)
    window.Refresh()
    ignored = window.NextEvent(Seconds(1))
    Print surface.WebUrl <> Nothing
    surface.CloseWebPage()
    window.Refresh()
    Print surface.IsWebPage
    Print surface.GetPixel(10, 10)
Finally
    window.Close()
End Try
"""

WEB_EXPECTED = ["True", "True", "False", "#FFFF0000"]


MAP_PROGRAM = """
Import Map
Dim window = New UIWindow("Map conformance", ReadLine())
window.LoadFile("ui-map.xml")
Dim drawing = window.Find("drawing")
Dim created = Map.Create(160, 80)
Dim surface = created.Canvas
Dim view = Map.Attach(surface)
drawing.Canvas = surface
view.SetBaseMap("None")
view.Background = "#FFFFFF"
view.SetView(0, 0, 4)
Dim layer = view.AddGeoJson("stations", ParseJson("{""type"":""Feature"",""geometry"":{""type"":""Point"",""coordinates"":[0,0]},""properties"":{""name"":""Central""}}"))
layer.SetStyle("#FF0000", "#FF0000", 1, 8)
view.Render()
Try
    window.Show()
    Print drawing.Canvas.GetPixel(80, 40)
    Dim logical = view.CoordinateToScreen(0, 0)
    Print ToInt(logical[0])
    Print ToInt(logical[1])
    Dim hit = view.Select(logical[0], logical[1])
    Print hit.JsonGet("layer").JsonString()
    Print hit.JsonGet("feature").JsonGet("properties").JsonGet("name").JsonString()
    view.ClearSelection()
    view.Pan(20, 0)
    view.Render()
    window.Refresh()
    Print surface.GetPixel(80, 40)
    logical = view.CoordinateToScreen(0, 0)
    Print surface.GetPixel(ToInt(logical[0]), ToInt(logical[1]))
    hit = view.Select(logical[0], logical[1])
    Print hit.JsonGet("layer").JsonString()
    view.ClearSelection()
    layer.Visible = False
    view.Render()
    window.Refresh()
    Print surface.GetPixel(ToInt(logical[0]), ToInt(logical[1]))
    Print view.Select(logical[0], logical[1]) = Nothing
    Print window.IsOpen
Finally
    window.Close()
End Try
Print window.IsOpen
"""

MAP_EXPECTED = [
    "#FFFF0000", "80", "40", "stations", "Central",
    "#FFFFFFFF", "#FFFF0000", "stations", "#FFFFFFFF", "True", "True", "False",
]


def create_workbook(path):
    with zipfile.ZipFile(path, "w") as workbook:
        if path.suffix == ".xlsx":
            workbook.writestr("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""")
            workbook.writestr("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""")
            workbook.writestr("xl/workbook.xml", """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Stations" sheetId="1" r:id="rId1"/></sheets></workbook>""")
            workbook.writestr("xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""")
            workbook.writestr("xl/worksheets/sheet1.xml", """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Station</t></is></c><c r="B1" t="inlineStr"><is><t>Platforms</t></is></c><c r="C1" t="inlineStr"><is><t>Total</t></is></c></row><row r="2"><c r="A2" t="inlineStr"><is><t>Bath</t></is></c><c r="B2"><v>3</v></c><c r="C2"><f>B2*2</f><v>6</v></c></row></sheetData></worksheet>""")
        else:
            workbook.writestr("mimetype", "application/vnd.oasis.opendocument.spreadsheet", compress_type=zipfile.ZIP_STORED)
            workbook.writestr("META-INF/manifest.xml", """<manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2"><manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.spreadsheet"/><manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/></manifest:manifest>""")
            workbook.writestr("content.xml", """<office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:of="urn:oasis:names:tc:opendocument:xmlns:of:1.2" office:version="1.2"><office:body><office:spreadsheet><table:table table:name="Stations"><table:table-row><table:table-cell office:value-type="string"><text:p>Station</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Platforms</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Total</text:p></table:table-cell></table:table-row><table:table-row><table:table-cell office:value-type="string"><text:p>Bath</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="3"/><table:table-cell table:formula="of:=[.B2]*2" office:value-type="float" office:value="6"/></table:table-row></table:table></office:spreadsheet></office:body></office:document-content>""")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--backend", action="append",
                        help="Backend to exercise; repeat to select several")
    parser.add_argument("--form", choices=["basic", "rich", "database", "editable", "records", "spreadsheet", "canvas", "web", "map", "both", "all"], default="both")
    args = parser.parse_args()
    runtime = args.runtime.resolve(strict=True)
    command = ["dotnet", str(runtime)] if runtime.suffix == ".dll" else [str(runtime)]
    available = ["Windows", "Tk", "GTK", "Qt"] if sys.platform == "win32" else ["Tk", "GTK", "Qt"]
    backends = args.backend or available
    examples = Path(__file__).resolve().parents[1] / "examples"
    forms = {
        "basic": ("ui-form.xml", PROGRAM, EXPECTED),
        "rich": ("ui-controls.xml", RICH_PROGRAM, RICH_EXPECTED),
        "database": ("ui-controls.xml", DATABASE_PROGRAM, DATABASE_EXPECTED),
        "editable": ("ui-controls.xml", EDITABLE_PROGRAM, EDITABLE_EXPECTED),
        "records": ("ui-controls.xml", RECORD_PROGRAM, RECORD_EXPECTED),
        "spreadsheet": ("ui-controls.xml", SPREADSHEET_PROGRAM, SPREADSHEET_EXPECTED),
        "canvas": ("ui-canvas.xml", CANVAS_PROGRAM, CANVAS_EXPECTED),
        "map": ("ui-map.xml", MAP_PROGRAM, MAP_EXPECTED),
    }
    if args.form == "all":
        selected_forms = forms
    elif args.form == "web":
        selected_forms = {"web": ("ui-canvas.xml", WEB_PROGRAM, WEB_EXPECTED)}
    elif args.form == "both":
        selected_forms = {name: forms[name] for name in ("basic", "rich")}
    else:
        selected_forms = {args.form: forms[args.form]}

    with tempfile.TemporaryDirectory(prefix="geobasic-toolkit-") as directory:
        directory = Path(directory)
        webpage = directory / "web.html"
        webpage.write_text("<html><title>Local page</title><body>GeoBasic</body></html>", encoding="utf-8")
        for form, (markup, program_text, expected) in selected_forms.items():
            shutil.copyfile(examples / markup, directory / markup)
            source = directory / f"{form}.bas"
            source.write_text(program_text, encoding="utf-8")
            compiled = source.with_suffix(".blc")
            compilation = subprocess.run([*command, "compile", str(source), str(compiled)],
                                         cwd=directory, timeout=30, capture_output=True,
                                         text=True, encoding="utf-8")
            if compilation.returncode:
                raise RuntimeError(compilation.stderr)
            for backend in backends:
                for program in (source, compiled):
                    formats = (".xlsx", ".ods") if form == "spreadsheet" else (None,)
                    for format in formats:
                        inputs = backend + "\n"
                        if form == "web":
                            inputs += webpage.as_uri() + "\n"
                        if format:
                            workbook = directory / f"{backend}-{program.suffix[1:]}{format}"
                            create_workbook(workbook)
                            inputs += str(workbook) + "\n"
                        result = subprocess.run(
                            [*command, "run", str(program)], cwd=directory,
                            input=inputs, capture_output=True, text=True,
                            encoding="utf-8", timeout=30,
                        )
                        if result.returncode or result.stdout.splitlines() != expected:
                            raise AssertionError(f"{backend} {program.name} {format or ''}: {result.stdout}\n{result.stderr}")
                        print(f"PASS {backend} {program.name}{' ' + format if format else ''}")


if __name__ == "__main__":
    main()
