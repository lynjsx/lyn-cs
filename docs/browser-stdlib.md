# C# in the Browser (`__pe.cs.*` Stdlib)

Interactive `.lyncs` expressions, derived locals, and event handlers compile into minimal ES2020 JavaScript. Every helper below runs **identically on the server (C# `LynBase`) and in the browser (`__pe.cs.*`)**, and the compiler **tree-shakes** `runtime/dist/cs.json` so each page downloads only the exact helpers it actually calls.

---

## 1. C# Syntax Supported in Browser Code

| C# Feature | Compiled Browser JS |
|------------|---------------------|
| Interpolated strings `$"Hello {name}"` | `` `Hello ${s.name}` `` |
| Lambdas `x => x * 2`, `(a, b) => ...`, `() => { ... }` | `(x) => (x * 2)`, `(a, b) => ...`, `() => { ... }` |
| Null-coalescing `a ?? b` | `a ?? b` |
| Null-conditional `a?.b` | `a?.b` |
| Pattern checks `x is null`, `x is not null` | `x === null`, `x !== null` |
| `==` / `!=` | `===` / `!==` |
| `dict("a", 1, "b", 2)` / `mapOf(...)` | `({"a": 1, "b": 2})` |
| `list(1, 2, 3)` / `listOf(...)` | `[1, 2, 3]` |
| `new List<T>()` / `new HashSet<T>()` | `[]` / `Array.from(new Set(...))` |
| `new Dictionary<K,V>()` / `new Dict()` | `({})` |
| `new Exception("msg")` | `new Error(__pe.cs.str("msg"))` |
| `Math.Max/Min/Floor/Ceiling/Round/Abs/Pow/Sqrt/Truncate` | `Math.max/min/floor/ceil/round/abs/pow/sqrt/trunc` |
| String/List member shortcuts `.Count`, `.Length`, `.ToUpper()`, `.ToLower()`, `.Trim()`, `.Contains(x)`, `.StartsWith(x)`, `.EndsWith(x)`, `.Replace(a, b)`, `.Equals(x)`, `.ToString()`, `ex.Message` | Mapped to `__pe.cs.*` equivalents |
| Browser built-ins `new FormData()`, `new URL(...)`, `new URLSearchParams(...)`, `new Date()`, `new RegExp(...)`, `new Blob(...)`, `new AbortController()`, `new CustomEvent(...)`, `new WebSocket(...)`, `new EventSource(...)`, etc. | Direct JS constructors |

> **Security guard:** Calling `new <ServerClass>(...)` (like `new FileStream(...)` or `new SqlConnection(...)`) inside a browser event handler is a **compile-time error** with a clear message telling you to move it into a server function.

---

## 2. Complete `__pe.cs.*` Helper Reference

### Truthiness, Type Conversion & Equality
| Helper | Behavior |
|--------|----------|
| `truthy(v)` | `false` for `false`, `null`, `undefined`, `""`, `0`; `true` otherwise |
| `str(v)` | `""` for `null`/`undefined`, otherwise `String(v)` |
| `num(v)` / `toDouble(v)` | Numeric conversion (`0` if `NaN`) |
| `toInt(v)` | Truncated integer conversion |
| `ceilDiv(a, b)` | Ceiling integer division (`0` if `b <= 0`) |
| `eq(a, b)` / `ne(a, b)` | Value equality across numbers & strings (matches `Dict` JSON round-trips cleanly) |

### Dictionary & Collection Access
| Helper | Behavior |
|--------|----------|
| `get(obj, key, fallback = null)` | Safe property / array index lookup with default fallback |
| `size(v)` / `len(v)` | Length of list, string, or dictionary key count (`0` for `null`) |
| `isEmpty(v)` | `size(v) == 0` |
| `keys(dict)` / `values(dict)` | List of dictionary keys or values |
| `withKey(dict, key, value)` | Immutable shallow copy of dictionary with `key` set to `value` (prototype-pollution safe) |
| `without(list, item)` | New list with all items matching `eq(x, item)` removed |

### Strings
| Helper | Behavior |
|--------|----------|
| `upper(s)` / `lower(s)` / `trim(s)` | Case conversion and whitespace trimming |
| `contains(haystack, needle)` | Substring search for strings; `eq` element search for lists |
| `startsWith(s, prefix)` / `endsWith(s, suffix)` | Prefix / suffix match |
| `replace(s, oldVal, newVal)` | Replaces all occurrences |
| `substring(s, start, length?)` | Clamped substring |
| `join(sep, list)` / `split(s, sep)` | Join list elements or split string |

### Functional List Transforms & Math
| Helper | Behavior |
|--------|----------|
| `map(list, fn)` | Transforms each element (`(v, i) => ...`) |
| `filter(list, fn)` | Keeps elements where `truthy(fn(v, i))` |
| `find(list, fn)` | First matching element or `null` |
| `any(list, fn?)` / `all(list, fn)` | Existential / universal predicate check |
| `count(list, fn?)` | Total or predicate-filtered count |
| `sort(list, cmp?)` | Non-mutating sorted copy |
| `sortBy(list, key, desc = false)` | Non-mutating sort of `List<Dict>` by `key` (numeric-aware) |
| `reverse(listOrStr)` | Non-mutating reversed copy |
| `concat(list, itemOrList)` | Non-mutating append / merge |
| `range(from, to)` | Inclusive integer range `[from..to]` |
| `slice(list, from, to?)` | Clamped slice |
| `unique(list)` | Deduplicated list (by `eq`) |
| `flatten(list)` | One-level flatten |
| `chunk(list, size)` | Splits list into chunks of `size` |
| `min(...)` / `max(...)` / `sum(list, fn?)` | Numeric reductions |
| `abs(v)` / `round(v, digits?)` / `floor(v)` / `ceil(v)` | Math rounding |
| `formatNumber(v, decimals = 2)` | US-grouped decimal formatting (`1,234.50`) |

### Validation, Stacking & Permissions
| Helper | Behavior |
|--------|----------|
| `fieldErrors(ex)` | Extracts `Dict` of `{ field: firstErrorMessage }` from a `ValidationError` (HTTP `422`) caught in a handler |
| `zIndex(layer, offset = 0)` | Semantic z-index (`base`, `dropdown`, `sticky`, `overlay`, `modal`, `popover`, `toast`, `tooltip`) |
| `zIndexNext(layer)` / `zIndexRelease(layer, val)` | Allocates/releases monotonically increasing z-index within a layer |
| `isAllowed(perm)` / `is_allowed(perm)` / `Permissions.Allowed(perm)` | Evaluates Granular RBAC permissions (supports `*`, `prefix.*`, `prefix:*`, and OR `a\|b`) from `<meta name="lyn-permissions">` |

---

## 3. Browser Interop

Inside event handlers and `onMount={el => ...}`, you have direct access to browser globals (`window`, `document`, `location`, `navigator`, `localStorage`, `setTimeout`, `setInterval`, `clearInterval`, `FormData`, `File`, `e.target`, `e.dataTransfer`, etc.):

```csharp
<button onClick={() => {
    navigator.clipboard.writeText(shareUrl);
    copied = true;
}}>Copy Link</button>
```
