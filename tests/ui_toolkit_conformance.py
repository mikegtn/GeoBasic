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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--backend", action="append",
                        help="Backend to exercise; repeat to select several")
    parser.add_argument("--form", choices=["basic", "rich", "database", "editable", "records", "both", "all"], default="both")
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
    }
    if args.form == "all":
        selected_forms = forms
    elif args.form == "both":
        selected_forms = {name: forms[name] for name in ("basic", "rich")}
    else:
        selected_forms = {args.form: forms[args.form]}

    with tempfile.TemporaryDirectory(prefix="geobasic-toolkit-") as directory:
        directory = Path(directory)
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
                    result = subprocess.run(
                        [*command, "run", str(program)], cwd=directory,
                        input=backend + "\n", capture_output=True, text=True,
                        encoding="utf-8", timeout=30,
                    )
                    if result.returncode or result.stdout.splitlines() != expected:
                        raise AssertionError(f"{backend} {program.name}: {result.stdout}\n{result.stderr}")
                    print(f"PASS {backend} {program.name}")


if __name__ == "__main__":
    main()
