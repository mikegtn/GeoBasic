# Geography experiments for 0.53

The map join needs the GeoBasic 0.53 M3 candidate with the packaged Data module. The point tests also run on 0.52.0. The boundaries and amounts are synthetic. Run from this directory.

```sh
geobasic run join.bas accepted.csv accepted
geobasic run join.bas adjusted.csv adjusted
geobasic run points.bas
```

## G1 • report by authority

The two CSVs mirror LA-Spend's synthetic controls. Pass the path to a report from the CLI to check a fresh export. No application checkout or live data source is needed. The source must contain one basis, December 2025 and the 1 April 2025 boundary vintage. All amounts are signed integer pence. One nonempty code is required per row. A missing observation is represented by absence of the row. A row with an unpriced rejection carries its accepted subtotal and incomplete coverage.

[join.bas](join.bas) reads the summary with `Data.ReadCsv` and converts pence and rejection counts to Integer. It checks coverage, period, basis and boundary vintage before drawing. `Data.FromCsv` takes the feature codes in GeoJSON order. The first `Lookup` matches each feature to its observation and the second finds any reported codes without geometry. Each lookup rejects duplicate keys on its right side. The two checks together require unique codes on both sides.

The program produces an offline PNG, a self-contained Leaflet HTML map and a companion CSV in `output/`. The companion table and console give the amount, legend and colour by feature. The map represents expenditure reported by an authority. No supplier address is inferred.

| Code | Accepted pence | Adjusted pence | Fill | Reason |
| --- | ---: | ---: | --- | --- |
| TEST-A | 140000 | 140000 | #146C66 | Complete, at least £1,000 |
| TEST-B | 145000 | 85000 | #F2AD45 | One unknown amount in both views |
| TEST-C | — | — | #CED5DB | No observation |

Other complete values use white for zero, purple for net credits and light green below £1,000. The two normal maps have the same colours by design. A change to the accepted subtotal for B does not resolve the unknown payment.

### M3 checks

The Windows x64 candidate ran the actual synthetic LA-Spend exports through both installed compilers, from source and compiled programs. They gave the assignments above. Accepted spending was 285000p and adjusted spending was 225000p, each with 0p unmatched. The [test harness](check.py) compared compiled images, checked the map files and inspected the companion CSV. It also rejected a duplicate summary code, a duplicate boundary code, the wrong vintage, fractional pence and a conflicting rejection count. A separate case mapped A at zero, left B and C without observations and reported 145000p unmatched for TEST-X.

Run the checks from this directory with paths to the installed commands. Omit `--reports` for the included control files. The reports directory must contain `accepted.csv` and `adjusted.csv` from the seven-row demonstration.

```sh
python check.py path/to/geobasic path/to/geobasic-cs --reports path/to/reports
```

## G2 • headless point classification

[points.bas](points.bas) uses only JSON and arithmetic. It tests each feature and retains every match. A ray crossing uses a half-open vertical interval, with segment membership checked first. An interior hole is outside the feature and its edge is a boundary. A bounding box discards impossible matches before the crossing pass.

The ten M0 checks passed on the baseline. They cover interior, exterior, a hole and its edge, a vertex, two and three shared boundaries, an island, the gap beside it and the third area. Both compilers produced identical bytecode for each program.

M1 adds six checks for reversed ring orientation, overlapping polygons, a Web Mercator input converted via Map.Project, an out-of-range position, an antimeridian crossing and an open ring. All 16 passed on 0.52 and the M1 build without a canvas.

This prototype assumes small valid planar rings with exact fixture coordinates. It rebuilds bounds per query. It cannot replace a spatial index or a robust predicate for arbitrary coordinates. It rejects unsupported geometry types and checks rings it traverses for closure and longitude jumps. It does not validate an entire supplied dataset.

**Next decision.** Keep analysis independent of the display. Compare this prototype against a prepared geometry implementation with cached bounds. Test numerical precision with non-integral coordinates near edges before choosing a public API. Reuse Map's projection and GeoJSON handling where feasible.
