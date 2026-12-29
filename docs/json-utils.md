# The JsonUtils module

JsonUtils formats JSON for display, locates a value by its path and applies a set of changes to a document.
Version 1.0.0 has no module dependencies. Install it with the GeoBasic command.

```powershell
geobasic install-module JsonUtils
```

This example changes one station's platform count and removes an obsolete note. The original document stays intact.

```basic
Import JsonUtils

Dim stations = ParseJson("{""BRI"":{""name"":""Bristol Temple Meads"",""note"":""Check count""}}")
Dim changes = ParseJson("{""BRI"":{""platforms"":13,""note"":null}}")
Dim revised = JsonUtils.MergePatch(stations, changes)
Dim station = JsonUtils.ResolvePointer(revised, "/BRI")
If station <> Nothing Then
    Print JsonUtils.Format(station)
End If
```

```json
{
  "name": "Bristol Temple Meads",
  "platforms": 13
}
```

## Format for display

| Function | Result |
|---|---|
| `Format(value)` | Formats a `JsonValue` with two spaces per level. |
| `FormatWithIndent(value, indent)` | Uses the supplied string of spaces or tabs at each level. An empty string keeps line breaks without indentation. |
| `FormatText(text)` | Formats JSON text. GeoBasic's `ParseJson` reports invalid input. |
| `FormatIfJson(text)` | Formats a complete JSON object or array in a text response. Returns other text unchanged, including incomplete JSON. |

All four functions return a string. Formatting changes only whitespace outside quoted strings. It preserves
member order, escape sequences and number spellings. Empty arrays and objects stay on one line.
To use an existing PrettyJson program, change `Import PrettyJson` to `Import JsonUtils` and replace
`PrettyJson.` with `JsonUtils.`. The four formatting functions keep their original signatures.

## Locate a nested value

`ResolvePointer(value, pointer)` follows the string form of a [JSON Pointer](https://www.rfc-editor.org/rfc/rfc6901.html).
An empty pointer means the whole document. `/stations/0/name` selects the name of the first station.
Object keys are case-sensitive. Array indices start at zero and have no leading zeros.

Use `MakePointer(parts)` with a `String[]` of unescaped keys and indices. For example, the parts
`a/b`, `0` and `~key` give `/a~1b/0/~0key`. An empty array gives the root pointer.

An invalid escape or missing initial slash raises an exception. A well-formed pointer that cannot be followed
returns `Nothing`. A member whose value is JSON null returns a `JsonValue` with `JsonKind(value) = "Null"`.
Check for `Nothing` before calling `JsonKind`.

## Apply changes

`MergePatch(target, patch)` returns a new `JsonValue` following [JSON Merge Patch](https://www.rfc-editor.org/rfc/rfc7396.html).
An object patch updates the specified members recursively. A null member removes the key. Other members stay in place.
An object patch applied to a scalar or array starts with an empty object. An array or scalar patch replaces
the whole target, including when the patch itself is JSON null. To set a member explicitly to null, use
GeoBasic's `JsonSet` with `JsonNull()`.

Each nested object in a patch needs one routine call. GeoBasic's limit of 256 active routine calls
includes the caller's own routines. Arrays are replaced in one step.

## Built-in JSON operations

Use [GeoBasic's JSON routines](language-specification.md#json-values) directly for parsing, file access,
single-key and array access, construction and conversion. `JsonText(value)` returns the JSON representation
and may retain source whitespace. `JsonSerialize(value)` emits compact JSON and can change escape spellings.
Use `JsonDeserialize(Of T)` to map JSON into a typed value.
