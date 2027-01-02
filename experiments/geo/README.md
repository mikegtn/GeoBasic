# Geography experiments for 0.54 M0

Use GeoBasic 0.53.0 with the packaged Data module. The local modules in this directory establish testable contracts for 0.54. They are experimental. The boundaries and amounts are synthetic. Run from this directory.

```sh
geobasic run join.bas accepted.csv accepted
geobasic run join.bas adjusted.csv adjusted
geobasic run points.bas
```

## G1 • report by authority

The two CSVs mirror LA-Spend's synthetic controls. Pass the path to a report from the CLI to check a fresh export. No application checkout or live data source is needed. The source must contain one basis, December 2025 and the 1 April 2025 boundary vintage. All amounts are signed integer pence. One nonempty code is required per row. A missing observation is represented by absence of the row. A row with an unpriced rejection carries its accepted subtotal and incomplete coverage.

[join.bas](join.bas) reads the summary with `Data.ReadCsv`. [AreaReports.Attach](AreaReports.bas) accepts in-memory features and a Data table. It converts pence and rejection counts to Integer and checks coverage, period, basis and boundary vintage before drawing. The [browser fixture](../browser/areas.bas) calls the same function. `Data.FromCsv` takes the feature codes in GeoJSON order. The first `Lookup` matches each feature to its observation and the second finds any reported codes without geometry. Each lookup rejects duplicate keys on its right side. The two checks together require unique codes on both sides.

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
Dim locations = PointRelation.ClassifyAll(features, 4D, 2D)
For i As Integer = 0 To locations.Length - 1
    If locations[i] = PointRelation.Location.Boundary Then
        Dim props = JsonGet(JsonAt(features, i), "properties")
        Print JsonString(JsonGet(props, "authority_code"))
    End If
Next
```

This prints `TEST-A` and `TEST-B`. Use `PointRelation.Classify(geometry, x, y)` for one Polygon or MultiPolygon. These operations need neither a map nor a canvas.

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

**Next decision.** M0 deliberately reads and validates each ring on every query. For M1, compare cached rings and bounds with this reference before introducing an index or a public module. Preserve explicit ambiguity and test any wider precision contract independently.
