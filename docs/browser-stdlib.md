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

Every syntax feature below compiles in both Roslyn (server SSR) and `CSharpToJs` (browser JS). **Anything else is a compile error** with the `.lyncs` file and line, reported by `lyncs check`, `lyncs compile`, `lyncs serve` and the language server: the compiler never emits code it could not translate.

| C# Syntax in `.lyncs` | Compiled Browser JavaScript | Notes |
| --- | --- | --- |
| `$"Hello {name}!"` | `` `Hello ${__pe.cs.str(s.name)}!` `` | Always use `$"..."` (never JS backticks); `{{` and `}}` escape literal braces. Values are written as C# writes them (`null` is `""`, `true` is `True`) |
| `$"{x:N2}"`, `$"{x:F1}"`, `$"{n:D3}"`, `x.ToString("N0")` | `__pe.cs.formatNumber`, `formatFixed`, `formatInt` | The `N`, `F` and `D` formats, as .NET writes them (`N` groups with `,`; `N` and `F` take a half to the even digit: `$"{2.5:F0}"` is `"2"`). Other formats and alignment (`{x,8}`) are compile errors |
| `@"literal text"` | `"literal text"` | Verbatim string literals |
| `x => x * 2`, `(a, b) => { ... }` | `(x) => (x * 2)`, `(a, b) => { ... }` | Expression and block lambdas; C# parameter type annotations are stripped |
| `a ?? b`, `a ??= b`, `a?.b` | `a ?? b`, `a ??= b`, `a?.b` | Null-coalescing and optional chaining |
| `x is null` / `x is not null` | `x == null` / `x != null` | Other `is` patterns (`x is int n`, `x is > 5`) are compile errors |
| `==` / `!=` | `===` / `!==` | Strict equality in JS (use `eq(a, b)` for JSON int/string tolerant equality) |
| `dict("a", 1, "b", 2)` | `({"a": 1, "b": 2})`, or `__pe.cs.dict(...)` | Also `mapOf(...)` and `stringMap(...)`. Keys stay in the order given: computed keys, keys a JS object would reorder (`dict("b", 1, "10", 2)`) and `"__proto__"` go through `__pe.cs.dict` |
| `list(1, 2, 3)`, `[1, 2, ..xs]` | `[1, 2, 3]`, `[1, 2, ...xs]` | Also `listOf(...)` |
| `new List<T>()`, `new List<int> { 1, 2 }`, `new HashSet<T>()` | `[]`, `[1, 2]`, `Array.from(new Set(...))` | Also copying from an existing collection |
| `new Dictionary<K,V>()`, `new Dict { ["a"] = 1 }`, `new Dict { { "a", 1 } }` | `({})`, a map in that order | `new Dict(other)` is `__pe.cs.copyMap(other)`, a copy in `other`'s key order |
| `m[key] = value` | `__pe.cs.put(m, key, value)` | A new key goes last, as in a `Dictionary` (see [Map key order](limits.md#map-key-order)) |
| `throw new FormatException("msg")` | `throw __pe.cs.error("FormatException", "msg")` | Any `*Exception` or `*Error` class name; the name goes with it, so `catch (FormatException)` can tell |
| `(int)x`, `(long)x` | `Math.trunc(x)` | Toward zero, as C# (`(int)-2.7` is `-2`) |
| `(double)x`, `(string)val`, `(Dict)v`, `val!` | `x`, `val`, `v`, `val` | Other casts and the null-forgiving `!` are no-ops in the browser |
| `49.99m`, `100L`, `1.5f`, `0xFF`, `0b101`, `1_000` | `49.99`, `100`, `1.5`, `0xFF`, `0b101`, `1000` | Numeric literal suffixes and digit separators |
| `Math.Max`, `Min`, `Floor`, `Ceiling`, `Abs`, `Pow`, `Sqrt`, `Truncate`, `Clamp`, `Math.PI` | `Math.max`, `min`, `floor`, `ceil`, `abs`, `pow`, `sqrt`, `trunc`, ... | `Math.Round(v)` and `Math.Round(v, d)` are `__pe.cs.roundEven` (a half to the even digit, as .NET). Other `Math.*` members are compile errors |
| `string.IsNullOrEmpty`, `string.IsNullOrWhiteSpace`, `string.Join`, `string.Concat`, `string.Empty`, `int.MaxValue` | `__pe.cs.*` | |
| `.Count`, `.Length`, `.Keys`, `.Values`, `.ToUpper()`, `.ToLower()`, `.Trim()`, `.Contains(x)`, `.StartsWith(x)`, `.EndsWith(x)`, `.Replace(a, b)`, `.Substring(i, n)`, `.Split(sep)`, `.IndexOf(x)`, `.Equals(x)`, `.ToString()`, `ex.Message` | `__pe.cs.*` helpers | On any value, a literal included (`"😀".Length` is `2`, UTF-16 units as in C#) |
| `.Add(x)`, `.Add(k, v)`, `.Remove(x)`, `.Clear()`, `.ContainsKey(k)`, `.ToList()`, `.ToArray()` | `__pe.cs.add`, `put`, `remove`, `clear`, `hasKey`, `toList` | Mutate a local collection; assign a new one to state (see below) |
| `.Select(f)`, `.Where(f)`, `.Any(f)`, `.All(f)`, `.Count(f)`, `.Sum()`, `.Min()`, `.Max()` | `map`, `filter`, `any`, `all`, `count`, `sum`, `min`, `max` | Other LINQ methods (`OrderBy`, `First`, `GroupBy`, ...) are compile errors: use the helpers below |
| Statements: `if / else if / else`, `while`, `do ... while`, `for (int i = 0, j = 9; ...; i++, j--)`, `foreach (var x in xs)`, `foreach (var (k, v) in m)`, `switch` with constant `case` labels, `break`, `continue`, `return`, `throw` | The same JavaScript statements | `foreach` over a map gives entries with `.Key` and `.Value`; over a string its `char`s |
| Typed locals: `int t = 0;`, `List<Dict> rows = ...;`, `int a, b;`, `var (x, y) = (1, 2);` | `let t = 0;`, ... | Any type; several declarators; deconstruction |
| `(a, b) = (b, a);`, `a = b = 5;` | A swap through a temporary; chained assignment | |
| `try { } catch (FormatException ex) when (...) { } catch (Exception) { } finally { }` | One `catch` that checks each clause in order | A clause takes its type or one derived from it (see below); an error no clause takes is rethrown |
| Local functions: `int Sq(int x) => x * x;` | `function Sq(x) { return (x * x); }` | |
| A public server function of any `.lyncs` file: `msg = sharedHello("x");` | `(await __lyn.callServer("sharedHello", ["x"]))` | In handlers. In a reactive expression the value comes from the server render. A private or `[Route]` function is a compile error |
| Browser constructors (`new FormData()`, `new URL(...)`, `new URLSearchParams(...)`, `new Date()`, `new RegExp(...)`, `new Blob(...)`, `new File(...)`, `new AbortController()`, `new CustomEvent(...)`, `new WebSocket(...)`, `new EventSource(...)`, etc.) | Direct JS `new ...(...)` | Safe allowlist of standard Web APIs |

Not translated, so compile errors: `goto`, `lock`, `using`, `yield`, `unsafe`/`fixed`, `checked` (as a member name write `e.target.@checked`), `typeof`, `nameof`, `default`, `this`, the `as` operator, `switch` and `with` expressions, `throw` expressions, anonymous types and object initializers (`new { A = 1 }`, `new Foo { X = 1 }`), arrays (`new int[3]`), generic method calls (`Foo<int>(x)`), LINQ query syntax, and a name that is neither a local, a parameter, state, a helper, a server function nor a browser global.

**Names.** A local or parameter named like a JavaScript reserved word or one of the generated code's own names (`s`, `p`, `e`, `el`, `new`, `default`, `function`, `arguments`, ...) is renamed in the JavaScript (`_l_s1`), so `var s = "x";` works in a handler.

**Exceptions in `catch`.** A clause takes its own type and the ones derived from it (`catch (ArgumentException)` takes `ArgumentNullException`; `catch (Exception)` takes everything). A failed server call is an `HttpError` (a `422` is a `ValidationError`, read with `fieldErrors(ex)`), and a JavaScript `TypeError` (calling a member of `null`) is a `NullReferenceException`.

```csharp
// Statements in a handler (each form is run on both sides by tests/Lyn.Cs.Tests/ParityTests.cs)
public LynNode Totals() {
    int total = state(0);
    string label = state("");
    return (
        <button onClick={() => {
            int t = 0;
            for (int i = 0; i < 4; i++) { t += i; }
            foreach (var (k, v) in dict("a", 1, "b", 2)) { t += (int)v; }
            try { label = $"{t / 3.0:F2}"; }
            catch (Exception ex) { label = ex.Message; }
            total = t;
        }}>{total} {label}</button>
    );
}
```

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
| `str(v)` | `string` | `""` for `null`/`undefined`, `True`/`False` for booleans, numbers as .NET writes them (`1.5E-07`), a list or dict as its JSON (`str(list(1, 2))` is `"[1,2]"`); otherwise string representation |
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
| `abs(v)` / `round(v, digits = 0)` / `floor(v)` / `ceil(v)` | number | Standard math operations; `round` is `Math.Round(v, digits, MidpointRounding.AwayFromZero)` (`round(-2.5)` is `-3`, `round(2.675, 2)` is `2.67`: `2.675` is stored as `2.67499...`). `Math.Round(v)` itself goes to the even digit (`Math.Round(2.5)` is `2`) on both sides |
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

**Using LINQ inside reactive browser JSX**
Server functions can use full C# LINQ (`.GroupBy`, `.ToDictionary`, `.OrderBy`). Inside browser-compiled reactive expressions and handlers, `.Select`, `.Where`, `.Any`, `.All`, `.Count`, `.Sum`, `.Min` and `.Max` are mapped to helpers; for the rest use `map(items, ...)`, `filter(items, ...)`, `find(...)`, `sortBy(...)`, `slice(...)` and `unique(...)`. Other LINQ methods are compile errors.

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
