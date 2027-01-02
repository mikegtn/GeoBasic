# Geography experiments for 0.54 M3

Use GeoBasic 0.53.0 with the packaged Data module. The local modules in this directory establish testable contracts for 0.54. They are experimental. The boundaries and amounts are synthetic. Run from this directory.

```sh
geobasic run join.bas accepted.csv accepted
geobasic run join.bas adjusted.csv adjusted
geobasic run points.bas
geobasic run tables.bas
```

## G1 • report by authority

The two CSVs mirror LA-Spend's synthetic controls. Pass the path to a report from the CLI to check a fresh export. No application checkout or live data source is needed. The source must contain one basis, December 2025 and the 1 April 2025 boundary vintage. All amounts are signed integer pence. One nonempty code is required per row. A missing observation is represented by absence of the row. A row with an unpriced rejection carries its accepted subtotal and incomplete coverage.

[join.bas](join.bas) reads the summary with `Data.ReadCsv`. [AreaReports.Attach](AreaReports.bas) accepts in-memory features and a Data table. It converts pence and rejection counts to Integer and checks coverage, period, basis and boundary vintage before drawing. The [browser fixture](../browser/areas.bas) shares this contract. [GeoTable](GeoTable.bas) validates keys on both sides and preserves the original typed attributes. The map uses the `FeatureIndex` in each joined row when applying styles.

The program produces an offline PNG, a self-contained Leaflet HTML map and a companion CSV in `output/`. The companion table and console give the amount, legend and colour by feature. The map represents expenditure reported by an authority. No supplier address is inferred.

| Code | Accepted pence | Adjusted pence | Fill | Reason |
| --- | ---: | ---: | --- | --- |
| TEST-A | 140000 | 140000 | #146C66 | Complete, at least £1,000 |
| TEST-B | 145000 | 85000 | #F2AD45 | One unknown amount in both views |
| TEST-C | — | — | #CED5DB | No observation |

Other complete values use white for zero, purple for net credits and light green below £1,000. The two normal maps have the same colours by design. A change to the accepted subtotal for B does not resolve the unknown payment.

### 0.53 baseline

The Windows x64 candidate ran the actual synthetic LA-Spend exports through both installed compilers, from source and compiled programs. They gave the assignments above. Accepted spending was 285000p and adjusted spending was 225000p, each with 0p unmatched. The [test harness](check.py) compared compiled images, checked the map files and inspected the companion CSV. It also rejected a duplicate summary code, a duplicate boundary code, the wrong vintage, fractional pence and a conflicting rejection count. A separate case mapped A at zero, left B and C without observations and reported 145000p unmatched for TEST-X.

Run the checks from this directory with paths to the installed commands. Omit `--reports` for the included control files. The reports directory must contain `accepted.csv` and `adjusted.csv` from the seven-row demonstration.

```sh
python check.py path/to/geobasic path/to/geobasic-cs --reports path/to/reports
```

## G2 • headless point classification

[PointRelation.bas](PointRelation.bas) accepts GeoJSON data in memory. The output has one relation per input feature, in the same order. This preserves every match along a shared border or within an overlap. The caller can attach feature identifiers, present the alternatives or reject ambiguity. A point in several areas must never silently duplicate a payment.

```vb
Import "PointRelation.bas"

Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
Dim layer = PointRelation.Prepare(features)
Dim locations = layer.ClassifyAll(4D, 2D)
For i As Integer = 0 To locations.Length - 1
    If locations[i] = PointRelation.Location.Boundary Then
        Dim props = JsonGet(layer.Source(i), "properties")
        Print JsonString(JsonGet(props, "authority_code"))
    End If
Next
```

This prints `TEST-A` and `TEST-B`. Reuse the same layer for subsequent calls to `ClassifyAll`. Use `PointRelation.Classify(geometry, x, y)` for a single Polygon or MultiPolygon. These operations need neither a map nor a canvas.

### M0 geometry contract

* Supply valid, simple planar rings in longitude, latitude order, within ±180° and ±90°. Treat each pair of vertices as a straight segment in that coordinate plane. No geodesic or survey accuracy is implied. Unsupported geometry types and longitude jumps greater than 180° fail.
* The first ring is the shell. Subsequent rings are holes. The interior of a hole is outside the feature. The edge of a hole, a shell edge and a vertex all yield `Boundary`. The crossing test includes only one end of a non-horizontal edge, so reversing the winding preserves `Inside`, `Outside` and `Boundary`.
* Each ring needs 4 to 1,000,000 positions with two numeric ordinates, exact closure and non-zero signed area. The classifier checks every hole and polygon part even after finding an earlier match. It assumes valid topology. In particular, callers must supply simple rings, holes inside the shell and disjoint polygon interiors within a MultiPolygon. These checks do not establish the absence of self-intersections.
* Coordinates must lie on a grid of 0.000000001° in both axes. The predicate reads original numeric tokens via `JsonText` and strict `ToDecimal`. It rejects unsupported numeric forms (including exponents), strings and non-zero digits beyond the ninth fractional place. Exact trailing zeroes are permitted within Decimal limits. Query points take Decimal coordinates. There is no implicit snapping or tolerance band.
* A projected Double requires an explicit choice of conversion. [PointChecks.bas](PointChecks.bas) formats the Web Mercator control at nine places after `Map.Project` and parses that text as Decimal. Changing precision can change a relation. Check the source precision and coordinate reference system before adopting this policy for other data.

### Precision and evidence

In the original Double prototype, reversing the segment from `(0.1, 0.1)` to `(0.3, 0.7)` could change the relation of its midpoint `(0.2, 0.4)` from outside to boundary. The Decimal cross product now yields exactly zero in either direction. The points one grid step west and east retain their separate classifications.

The predicate uses at most 18 significant fractional places for products. A conservative upper bound on the absolute determinant is `2 × 360 × 180`. The absolute doubled-area sum is bounded by `1,000,000 × 2 × 180 × 90`. Even the latter bound scaled by 10¹⁸ fits the Decimal coefficient. A triangle at the upper coordinate limits with doubled area 10⁻¹⁸ square degrees remains non-degenerate.

[points.bas](points.bas) supplies the same features to `PointChecks.Run` as the browser test. The 16 original checks cover shells, holes, shared edges and vertices, islands, overlapping features, projection and invalid coordinates. Another 26 checks exercise the midpoint, its neighbours, a slanted shared edge, coordinate limits, a tiny triangle, unsupported numeric forms and invalid geometry. The [desktop harness](check.py) independently generates 162 cases from integer nanodegrees on three triangles in both windings. An independent 49 by 33 grid uses integer comparisons against the known rectangles, hole and island in the fixture. It checks 4,851 relations in feature order. The harness compares the bytecode from both compilers and runs the reporting checks above.

### M1 prepared geometry

`PointRelation.Prepare(features)` accepts the GeoJSON feature array and returns a `PointRelation.PreparedLayer`. It validates the whole layer before returning. A malformed later hole, part or feature fails even if no query would reach it. Each ring stores its Decimal coordinates and inclusive bounds. The shell bounds also serve as the polygon bounds. The union of shell bounds supplies the feature bounds. Queries test the feature, then candidate polygon shells, then any relevant holes. A boundary point must survive each bounds test.

`layer.Count` is the number of input features. `layer.Source(i)` retains the original feature, including its optional ID and properties. Each call to `layer.ClassifyAll(x, y)` returns a fresh result array in source order. Keep the layer while the source is unchanged and prepare a new one when the boundaries change. A position in this array identifies a feature in this particular layer. Use a checked business key such as the authority code to match across different versions or reordered data.

The uncached `PointRelation.ClassifyAll(features, x, y)` still reads every ring for each point. Both paths share the M0 ring validation and Decimal edge test. The reference visits all holes and polygon parts. The prepared path can skip work because it has already validated the geometry. The [desktop checks](check.py) compare both paths with the independent integer controls above. The shared [point suite](PointChecks.bas) compares the 42 original cases on both paths. It also checks a malformed later hole and feature, an empty layer, independent result arrays and preservation of both `"001"` and numeric ID `9007199254740993`.

The [map layer reader](../../src/GeoBasic.Core/GeoJsonLayerReader.cs) normalises coordinates for rendering. This experiment reads the original coordinate tokens before any projection or Double conversion. It implements the limits in the M0 geometry contract, independently of the renderer's size and feature limits.

### M1 measurements

Run from this directory with the paths to the two installed executables. The [driver](benchmark.py) uses Python 3.9 or later and its standard library. It checks for identical bytecode before measuring the second compiler.

~~~sh
python benchmark.py path/to/geobasic path/to/geobasic-cs --runs 5
~~~

[benchmark.bas](benchmark.bas) uses the three synthetic features and the same 1,617 quarter-degree queries as the independent grid. Each full scan must yield 539 inside, 208 boundary and 4,104 outside results. Each timing starts after parsing the GeoJSON. Preparation validates and stores the layer. The scan includes query coordinate construction, all classifications, result allocation and counting. The uncached scan includes reading the rings on every query.

Windows x64, Intel Core Ultra 7 356H, GeoBasic 0.53.0, 2 January 2027. The table gives medians of five fresh processes per mode, running compiled programs.

| Command | Mode | Preparation, ms | Scan, ms | Peak resident memory, MiB |
| --- | --- | ---: | ---: | ---: |
| geobasic | Prepare only | 30.22 | — | 94.64 |
| geobasic | Prepare and scan | 29.81 | 107.92 | 103.54 |
| geobasic | Uncached scan | — | 1,125.78 | 108.23 |
| geobasic-cs | Prepare only | 31.40 | — | 84.05 |
| geobasic-cs | Prepare and scan | 35.36 | 120.02 | 92.98 |
| geobasic-cs | Uncached scan | — | 1,158.79 | 97.76 |

The prepared scans took about one tenth of the time of the uncached scans, excluding preparation. Peak memory is for the whole child process including startup, runtime and input. The table cannot establish the size of the retained layer alone. Timings use the host UTC clock and can vary with load.

For this grid, 867 of the 4,851 feature and point pairs are within the inclusive feature bounds. These are 289 for A, 425 for B and 153 for C. Feature bounds therefore rule out 3,984 pairs (82.1%). A further 111 fall between B's two parts. The 756 remaining shell candidates require exact tests. A's hole has 25 candidates. These counts follow from the fixture rectangles and grid spacing. The timings combine reuse of the validated rings and early rejection by bounds. A larger workload would be needed to justify a spatial index.

## G3 • Typed geographic tables and spatial associations

[GeoTable.bas](GeoTable.bas) attaches a prepared layer to an ordinary typed Data table. The examples assume the current directory is `experiments/geo`. Each is a separate GeoBasic program.

### Binding by feature key

~~~vb
Import Data
Import "GeoTable.bas"
Import "AreaReports.bas"

Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
Dim layer = AreaReports.Prepare(features)
Dim report = AreaReports.AttachLayer(layer, Data.ReadCsv("accepted.csv"), "accepted")
Dim key = layer.UniqueInterior(6.5D, 5.5D)
Dim window = New UIWindow("Area detail", "Headless")
window.LoadXml("<DataGrid Name=""grid""/>")
Data.BindTable(window.Find("grid"), report.Geography)
window.Show()
If key <> "" Then
    Dim row = report.Geography.RowByKey(key)
    If row.BooleanValue("Matched") Then
        Print key & " " & ToStr(row.IntegerValue("amount_pence")) & "p"
    End If
End If
window.Close()
~~~

This prints `TEST-B 145000p`. The original feature is available through `layer.Source(key)`. To change basis, pass the same layer to `AreaReports.AttachLayer` with the adjusted report and bind the new table. Use the code to find the selected record after reordering. A new boundary vintage needs a fresh match.

- `GeoTable.Prepare(features, column)` reads an explicit, nonblank string key from each feature's properties. Matching is exact, so `"001"` and `"1"` are distinct. `Layer.Rows` holds the key and original zero-based `FeatureIndex`. Feature diagnostics quote that index. Duplicate keys identify both indices.
- `layer.Lookup(attributes, column)` validates the source-backed text keys before joining. Blank or duplicate keys report original one-based records even after a sort. Each lookup is one-to-one. `FeatureIndex` and `Matched` are reserved result names.
- `GeoTable.Table` implements `Data.ITableView`. Bind it directly or bind a projection of `ByFeature`. `RowByKey` returns a typed Data row. `ByFeature` keeps every feature and `ByAttribute` keeps every input observation, in their respective input orders. Both contain a Boolean `Matched` flag. The source snapshot retains its original typed values and raw cell evidence. An observed zero is distinct from a missing observation.

### Associating points without allocating amounts

~~~vb
Import Data
Import "GeoTable.bas"

Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
Dim layer = GeoTable.Prepare(features, "authority_code")
Dim nl = CharFromCode(10)
Dim rows = Data.FromCsv(ParseCsv("ref,x,y" & nl & "P1,4,2" & nl & "P2,1.5,1.5"))
rows = rows.ConvertColumn("x", Data.ColumnKind.Decimal).Accepted
rows = rows.ConvertColumn("y", Data.ColumnKind.Decimal).Accepted
Dim links = GeoTable.Associate(layer, rows, "ref", "x", "y")
Print links.ByPoint.Row(0).Text("PointStatus")
Print links.ByPoint.Row(1).Text("PointStatus")
For i As Integer = 0 To links.Candidates.RowCount - 1
    Dim hit = links.Candidates.Row(i)
    Print hit.Text("SourceRef") & " " & hit.Text("FeatureKey") & " " & hit.Text("Relation")
Next
~~~

P1 lies on the shared boundary of TEST-A and TEST-B. P2 lies in A's hole. The point statuses are `multiple` and `unmatched`. Both detail rows belong to P1 and both report `boundary`. A point on just one shell or hole edge has status `boundary`. A single interior match gives `inside`.

`GeoTable.Associate` takes unique, source-backed text references and two Decimal columns in longitude, latitude order. Handle any conversion diagnostics before calling it. The example inputs are known valid. Reserved columns are `PointStatus`, `CandidateCount` and the internal lookup flag `Matched`.

| Bindable output | Contents |
| --- | --- |
| `ByPoint` | Each original typed row once, with `PointStatus` and integer `CandidateCount`. Reconcile amounts here. |
| `Candidates` | Every matching feature in input order per point, with `SourceRef`, `SourceRecord`, `FeatureKey`, `FeatureIndex` and `Relation`. This table carries no expenditure. |

For a single query, `layer.Candidates(reference, x, y)` returns the source reference, status and a typed `Matches` array. `layer.UniqueInterior(x, y)` is an optional selection rule. It returns an empty string for an overlap, a boundary or an unmatched point. The application decides whether and how to allocate ambiguous records.

[tables.bas](tables.bas) runs these checks with both compilers from source and bytecode through [check.py](check.py). Five points yield seven candidates and retain exactly 1,500p. The tests cover a detached island, a hole and its edge, a shared edge and vertex, overlapping interiors, distinct text keys, reordered input, missing and duplicate keys, off-grid points, empty layers, direct grid binding and recovery of typed attributes. This experiment materialises both output tables in memory. It targets bounded inputs.

## G4 • Linked thematic review

[Thematic.bas](Thematic.bas) shares the reporting bands and palette between the static map and the [interactive form](../browser/spending.bas). Construct `New Thematic.Layer(report, shown)` with an `AreaReports.Result` and the same sorted or filtered rows used by the bound grid. Selection uses the authority key. It changes the stroke while the underlying amount and coverage determine the fill.

The fixture uses a 400 × 300 logical map in EPSG:4326 fitted to [0, 0, 8, 6]. The 10% margins give 40 pixels per degree. `Hit(x, y)` converts a click to exact Decimal coordinates and calls `UniqueInterior`. A hole, boundary, overlap or filtered key gives an empty result. An optional GeoJSON `label_point` locates the text in longitude, latitude order. It has no role in hit testing.

The legend counts only visible authorities. `ExportTable` retains every feature and appends unmatched observations. The separate TEST-X control adds 1,250p to the input and unmatched totals without adding a map feature. See the [M3 measurements and reconciliation](../../docs/0.54-m3-results.md) and [desktop and browser instructions](../browser/README.md#try-the-form).
