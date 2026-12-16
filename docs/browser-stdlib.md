# C# in the Browser (`__pe.cs.*` Stdlib)

**What You'll Learn:** Which C# syntax works inside browser-compiled reactive expressions and event handlers, how Lyn tree-shakes its browser stdlib (`runtime/dist/cs.json`) so pages download **only** the helpers they actually call, the complete reference of all 55+ `__pe.cs.*` helpers (with 1:1 server/client parity), and how browser DOM interop works safely.

---

## Mental Model: One Language, Two Targets, Zero Bloat

When you write an interactive `.lyncs` component, Lyn's compiler (`CSharpToJs`) compiles your reactive JSX expressions, derived locals, and event handlers into clean ES2020 JavaScript.

Instead of shipping a giant 100 KB JavaScript runtime to mimic .NET, Lyn keeps every helper small, self-contained, and indexed inside `runtime/dist/cs.json`. During page rendering (`BrowserRuntime.EmitCsHelpers`), Lyn walks only the helpers your page actually calls (plus their internal dependencies) and inlines just those few functions.

- A static page ships **0 bytes** of `__pe.cs.*`.
- A counter using only `+` and `Math.Max` ships **0 bytes** of `__pe.cs.*`.
- A searchable table using `filter`, `lower`, `contains`, and `sortBy` ships only those 4 helpers (~1 KB total).

---

## 1. C# Syntax Supported in Browser Code

Every syntax feature below compiles cleanly in both Roslyn (server SSR) and `CSharpToJs` (browser JS):

| C# Syntax in `.lyncs` | Compiled Browser JavaScript | Notes |
| --- | --- | --- |
| `$"Hello {name}!"` | `` `Hello ${__pe.cs.str(s.name)}!` `` | Always use `$"..."` (never JS backticks); `{{` and `}}` escape literal braces. Values are written as C# writes them (`null` is `""`, `true` is `True`) |
| `@"literal text"` | `"literal text"` | Verbatim string literals |
| `x => x * 2`, `(a, b) => { ... }` | `(x) => (x * 2)`, `(a, b) => { ... }` | Expression and block lambdas; C# parameter type annotations are stripped cleanly |
| `a ?? b` and `a?.b` | `a ?? b` and `a?.b` | Native ES2020 null-coalescing and optional chaining |
| `x is null` / `x is not null` | `x === null` / `x !== null` | Clean null pattern checks |
| `==` / `!=` | `===` / `!==` | Strict equality in JS (use `eq(a, b)` for JSON int/string tolerant equality) |
| `dict("a", 1, "b", 2)` | `({"a": 1, "b": 2})`, or `__pe.cs.dict(...)` | Also `mapOf(...)` and `stringMap(...)`. Keys stay in the order given: computed keys, keys a JS object would reorder (`dict("b", 1, "10", 2)`) and `"__proto__"` go through `__pe.cs.dict` |
| `list(1, 2, 3)` | `[1, 2, 3]` | Also `listOf(...)` |
| `new List<T>()` / `new HashSet<T>()` | `[]` / `Array.from(new Set(...))` | Also supports copying from an existing collection |
| `new Dictionary<K,V>()` / `new Dict()` | `({})` | Plain JS object map; `new Dict(other)` is `__pe.cs.copyMap(other)`, a copy in `other`'s key order |
| `m[key] = value` | `__pe.cs.put(m, key, value)` | A new key goes last, as in a `Dictionary` (see [Map key order](limits.md#map-key-order)) |
| `new Exception("msg")` | `new Error(__pe.cs.str("msg"))` | Works for any `*Exception` or `*Error` class name |
| `(int)x`, `(string)val`, `val!` | `x`, `val`, `val` | C# casts and null-forgiving `!` operators are stripped cleanly |
| `49.99m`, `100L`, `1.5f`, `2.0d` | `49.99`, `100`, `1.5`, `2.0` | C# numeric literal suffixes stripped cleanly |
| `Math.Max`, `Min`, `Floor`, `Ceiling`, `Round`, `Abs`, `Pow`, `Sqrt`, `Truncate` | `Math.max`, `min`, `floor`, `ceil`, `round`, `abs`, `pow`, `sqrt`, `trunc` | Direct JS `Math` calls |
| `.Count`, `.Length`, `.ToUpper()`, `.ToLower()`, `.Trim()`, `.Contains(x)`, `.StartsWith(x)`, `.EndsWith(x)`, `.Replace(a, b)`, `.Equals(x)`, `.ToString()`, `ex.Message` | Mapped to `__pe.cs.*` helpers | Familiar C# member methods work smoothly in browser code |
| `if / else if / else`, `try / catch (Exception ex)` | JS `if` (via `truthy`) and `try / catch (ex)` | Full control flow inside event handlers |
| Browser constructors (`new FormData()`, `new URL(...)`, `new URLSearchParams(...)`, `new Date()`, `new RegExp(...)`, `new Blob(...)`, `new File(...)`, `new AbortController()`, `new CustomEvent(...)`, `new WebSocket(...)`, `new EventSource(...)`, etc.) | Direct JS `new ...(...)` | Safe allowlist of standard Web APIs |

> **Compile-Time Security Guard:**
> Instantiating a server-only .NET class like `new FileStream(...)` or `new SqlConnection(...)` inside a browser event handler throws a **compile error** during `lyncs check`:
> `` `new FileStream(...)` cannot run in the browser. In event handlers and other browser code, use list(...) / dict(...) and helpers in docs/browser-stdlib.md, or move this code into a server function. ``

---

## 2. Complete `__pe.cs.*` Helper Reference

Every helper below exists on `LynBase` (server C#) AND in `runtime/cs.js` (browser JS) with identical semantics.

### Truthiness, Conversion & Equality

| Helper | Signature | Behavior |
| --- | --- | --- |
| `truthy(v)` | `bool` | `false` for `false`, `null`, `undefined`, `""`, `0`, `NaN`; `true` for everything else |
| `str(v)` | `string` | `""` for `null`/`undefined`, `True`/`False` for booleans, numbers as .NET writes them (`1.5E-07`); otherwise string representation |
| `num(v)` | `double` | Converts to number: `true` is `1`, a decimal string (`" 5 "`, `"1e3"`) its value, anything else (`"0x10"`, `"abc"`, `NaN`) `0` |
| `toInt(v)` | `int` | Truncated integer conversion, clamped to the `int` range as .NET does |
| `toDouble(v)` | `double` | Alias for `num(v)` |
| `ceilDiv(a, b)` | `int` | Ceiling integer division (`0` when `b <= 0`) — great for computing total pages |
| `eq(a, b)` | `bool` | Value equality matching across JSON int/string round-trips (`eq(42, "42") == true`) |
| `ne(a, b)` | `bool` | Logical negation of `eq(a, b)` |

### Dictionary & Collection Access

| Helper | Signature | Behavior |
| --- | --- | --- |
| `get(obj, key, fallback = null)` | `object?` | Safe dictionary key or list index lookup; returns `fallback` when missing or `obj` is `null` |
| `size(v)` / `len(v)` | `int` | Length of list or string, or key count of a `Dict` (`0` for `null`) |
| `isEmpty(v)` | `bool` | `size(v) == 0` |
| `keys(dict)` | `List<string>` | Keys of a dictionary, in the order they were added (`[]` if not a map) |
| `values(dict)` | `List<object?>` | Values of a dictionary, in the same order (`[]` if not a map) |
| `withKey(dict, key, value)` | `Dict` | Returns a **new** shallow copy of `dict` with `key` set to `value` (prototype-pollution safe) |
| `without(list, item)` | `List<T>` | Returns a **new** list omitting every element matching `eq(x, item)` |

### String Helpers

| Helper | Signature | Behavior |
| --- | --- | --- |
| `upper(s)` / `lower(s)` / `trim(s)` | `string` | Uppercase, lowercase, and whitespace trimming |
| `contains(haystack, needle)` | `bool` | Substring check on strings; `eq` membership check on lists |
| `startsWith(s, prefix)` / `endsWith(s, suffix)` | `bool` | Prefix and suffix checks |
| `replace(s, oldVal, newVal)` | `string` | Replaces all occurrences of `oldVal` with `newVal` |
| `substring(s, start, length?)` | `string` | Bounds-clamped substring starting at `start` |
| `join(sep, list)` | `string` | Joins list items with `sep` |
| `split(s, sep)` | `List<string>` | Splits string on `sep` (an empty `sep` gives the whole string) |

### Functional List Transforms & Math

| Helper | Signature | Behavior |
| --- | --- | --- |
| `map(list, fn)` | `List<R>` | Transforms each element (`item => ...` or `(item, index) => ...`) |
| `filter(list, fn)` | `List<T>` | Keeps elements where `truthy(fn(item))` is true |
| `find(list, fn)` | `T?` | First element matching predicate, or `null` |
| `any(list, fn?)` | `bool` | `true` if list is non-empty (no predicate) or any element matches |
| `all(list, fn)` | `bool` | `true` if every element matches (`true` for empty list) |
| `count(list, fn?)` | `int` | Total count or count of elements matching predicate |
| `sort(list)` | `List<T>` | Non-mutating sorted copy, by `str(x)` in ordinal order (`"B"` before `"a"`) |
| `sortBy(list, key, desc = false)` | `List<T>` | Non-mutating sort of `List<Dict>` by `key` (automatically numeric-aware!) |
| `reverse(list)` | `List<T>` | Non-mutating reversed copy |
| `concat(list, itemOrList)` | `List<T>` | Non-mutating append of one item or concatenation of two lists |
| `slice(list, from, to?)` | `List<T>` | Bounds-clamped slice `[from, to)` |
| `range(from, to)` | `List<int>` | Inclusive integer range from `from` through `to` |
| `unique(list)` | `List<T>` | Deduplicated copy preserving first occurrence (uses `eq`) |
| `flatten(list)` | `List<object?>` | One-level flatten of nested lists |
| `chunk(list, size)` | `List<List<T>>` | Splits list into sub-lists of at most `size` elements |
| `min(...)` / `max(...)` | `double` | Minimum / maximum across numeric arguments, or the items of one list argument (`0` for none) |
| `sum(list, fn?)` | `double` | Sums numeric values or `fn(item)` projections |
| `abs(v)` / `round(v, digits = 0)` / `floor(v)` / `ceil(v)` | number | Standard math operations; `round` is `Math.Round(v, digits, MidpointRounding.AwayFromZero)` (`round(-2.5)` is `-3`, `round(2.675, 2)` is `2.67`: `2.675` is stored as `2.67499...`) |
| `formatNumber(v, decimals = 2)` | `string` | `v.ToString("N" + decimals)`: US-grouped (`formatNumber(1234.5, 2)` -> `"1,234.50"`), an exact half to the even digit (`formatNumber(2.5, 0)` -> `"2"`) |

### Validation, Z-Index & Permissions

| Helper | Signature | Behavior |
| --- | --- | --- |
| `fieldErrors(ex)` | `Dict` | Extracts `{ field: message }` from a caught HTTP `422` `ValidationError` |
| `zIndex(layer = "base", offset = 0)` | `int` | Base value for semantic layer plus offset |
| `zIndexNext(layer = "modal")` | `int` | Monotonically increments layer z-index |
| `zIndexRelease(layer, val)` | `object?` | Releases topmost z-index when closed |
| `isAllowed(perm)` / `is_allowed(perm)` / `Permissions.Allowed(perm)` | `bool` | Checks Granular RBAC permissions (supports `*`, `prefix.*`, `prefix:*`, and OR expressions with pipe) from `<meta name="lyn-permissions">` |

---

## 3. Browser DOM Interop

Inside event handlers and `onMount={el => ...}`, standard browser globals (`window`, `document`, `location`, `navigator`, `localStorage`, `sessionStorage`, `setTimeout`, `setInterval`, `clearInterval`, `FormData`, `e.target`, `e.dataTransfer`) work directly:

```csharp
// ui/components/CopyLinkButton.lyncs
public LynNode CopyLinkButton(string url) {
    bool copied = state(false);

    return (
        <button
            type="button"
            onClick={() => {
                navigator.clipboard.writeText(url);
                copied = true;
                setTimeout(() => { copied = false; }, 2000);
            }}
        >
            {copied ? "Copied!" : "Copy Share Link"}
        </button>
    );
}
```

---

## Common Mistakes & Troubleshooting

**Why use `get(row, "id")` instead of `row["id"]`?**
On the server, `row["missing"]` throws `KeyNotFoundException` if a key does not exist. `get(row, "missing", "")` safely returns `""` on **both** the server and the browser without crashing.

**Why use `eq(get(row, "id"), selectedId)` instead of `==`?**
HTML `<input>` values and `data-*` attributes are always strings (`"42"`), while database IDs are integers (`42`). In JS, `42 === "42"` is `false`, whereas `eq(42, "42")` is `true` on both server and browser.

**Using LINQ `.Select()` / `.Where()` inside reactive browser JSX**
Server functions can use full C# LINQ (`.Select`, `.Where`, `.GroupBy`, `.ToDictionary`). Inside browser-compiled reactive expressions and handlers, use `map(items, ...)`, `filter(items, ...)`, `find(...)`, `any(...)`, `all(...)`, `count(...)`, `sum(...)`, and `sortBy(...)` so the exact same code runs identically in C# and ES2020 JS.

**Accidentally mutating state with `.Add()` or `dict["k"] = v`**
In browser handlers, always create a new collection with `concat`, `filter`, `without`, or `withKey` and assign it back to the state variable (`rows = concat(rows, newRow);`).

---

## Practice Exercise (Try It Yourself)

1. Run `./bin/lyncs compile examples/taskboard/ui/pages/index.lyncs --js` and spot every `__pe.cs.*` helper used by `TaskBoard`.
2. Build a small `ui/pages/grades.lyncs` component storing a `List<Dict>` of student scores (`dict("name", "Maya", "score", 94)`), computing the class average with `sum(students, s => get(s, "score")) / Math.Max(1, size(students))`, and sorting top-to-bottom with `sortBy(students, "score", true)`.

---

## Next Steps

- [Components, State & Server Functions](components.md) — see these helpers in full interactive components.
- [Pre-Built UI Components](ui-components.md) — study how `DataTable`, `VirtualList`, `Pagination`, and `CrudPanel` are built purely with these helpers.
- [Limits & Trade-offs](limits.md) — understand the exact browser-subset boundaries.
