# JSON & Multipart Endpoints

**What You'll Learn:** When to build a `[Route]` HTTP endpoint instead of a direct server RPC, how to create complete REST JSON endpoints (`GET`, `POST`, `PUT`, `PATCH`, `DELETE`), how Lyn automatically binds and strictly validates parameters from paths, query strings, JSON bodies, and multipart uploads, how to customize HTTP responses and error codes, and how built-in cross-site protections guard your APIs.

---

## Mental Model: `[Route]` Endpoint vs. Direct Server RPC

Lyn C# gives you two ways to expose server-side C# methods:

| Feature | Direct Server RPC (`public Dict save(...)`) | REST Endpoint (`[Route("/api/...")]`) |
| --- | --- | --- |
| **Best for** | Button clicks and forms inside your own `.lyncs` pages | Mobile apps, external webhooks, `curl` scripts, file uploads (`call()` + `FormData`), third-party partners |
| **HTTP URL** | Always `POST /_lyn/rpc` | Any custom URL and HTTP method (`GET`, `POST`, `PUT`, `PATCH`, `DELETE`) |
| **Parameter style** | Positional arguments from JS | Named binding from URL path, JSON body, form fields, query string, `UploadedFile`, `LynRequest` |
| **Return format** | Wrapped as `{ "ok": true, "result": ... }` | Raw JSON of whatever you return, or full custom `LynResponse` |

---

## 1. Building a Complete REST API (`ui/api/tasks.lyncs`)

Put `[Route(...)]` directly above any **lowercase `public` method** in a `.lyncs` file (commonly placed under `ui/api/`). You can list HTTP methods as positional arguments (`[Route("/api/tasks", "POST")]`) or via `Methods = new[] { "GET", "POST" }`.

```csharp
// ui/api/tasks.lyncs

[Route("/api/tasks", "GET")]
public List<Dict> listApiTasks(string status = "", int limit = 50) {
    var q = LynDb.Table("tasks");
    if (!string.IsNullOrWhiteSpace(status)) q.Where("status", status);
    return q.OrderBy("id", "DESC").Limit(Math.Clamp(limit, 1, 200)).Get();
}

[Route("/api/tasks/{id}", "GET")]
public Dict getApiTask(int id) {
    var row = LynDb.Table("tasks").Where("id", id).First();
    if (row is null) throw new LynErrors.HttpError($"Task #{id} not found", 404);
    return row;
}

[Route("/api/tasks", Methods = new[] { "POST" })]
[Auth]
[RateLimit(Max = 60, Per = 60)]
public LynResponse createApiTask(string title, string priority = "medium") {
    var clean = validate(
        dict("title", trim(title), "priority", priority),
        stringMap(
            "title", "required|string|min:2|max:140",
            "priority", "required|in:low,medium,high"
        )
    );
    long id = LynDb.Table("tasks").Insert(dict(
        "title", clean["title"],
        "priority", clean["priority"],
        "status", "todo"
    ));
    return LynResponse.Json(
        dict("id", id, "title", clean["title"], "priority", clean["priority"]),
        status: 201
    ).WithHeader("Location", $"/api/tasks/{id}");
}

[Route("/api/tasks/{id}", "PATCH")]
[Auth]
public Dict updateApiTask(int id, string status) {
    validate(dict("status", status), stringMap("status", "required|in:todo,doing,done"));
    int updated = LynDb.Table("tasks").Where("id", id).Update(dict("status", status));
    if (updated == 0) throw new LynErrors.HttpError($"Task #{id} not found", 404);
    return dict("ok", true, "id", id, "status", status);
}

[Route("/api/tasks/{id}", "DELETE")]
[Auth("admin")]
public LynResponse deleteApiTask(int id) {
    LynDb.Table("tasks").Where("id", id).Delete();
    return LynResponse.Text("", status: 204);
}
```

Test it right from your terminal with `curl`:

```bash
curl http://127.0.0.1:8080/api/tasks?status=todo
curl http://127.0.0.1:8080/api/tasks/1
```

---

## 2. Automatic Parameter Binding & Strict Coercion

When a request matches a `[Route]` endpoint, Lyn merges inputs and binds each method parameter automatically in this order (later sources override earlier ones):

1. **Special injected types** (resolved first, never read from user input):
   - `LynRequest` — receives the full current request object.
   - `UploadedFile` — receives the uploaded file whose multipart field matches the parameter name (or the first uploaded file in the request).
2. **Named input priority** (highest to lowest):
   1. **Route path parameters** (`{id}`, `:slug`, `*rest` from `[Route]`)
   2. **JSON body fields** (`Content-Type: application/json`, or a body starting with `{`)
   3. **Form / multipart text fields** (`application/x-www-form-urlencoded` or `multipart/form-data`)
   4. **Query string parameters** (`?status=todo&limit=20`). A `List<T>` parameter takes every value of a repeated key (`?tag=a&tag=b`, or `?tag[]=a&tag[]=b`)
3. **Fallback when omitted**: the C# default value (`string priority = "medium"`), or `null` for a parameter that can be null (`string?`, `int?`, `Dict?`, `object`). A parameter without a default that can't be null (`int id`, `string text`, `Dict data`) is required: leaving it out, or sending `null`, returns **HTTP `400`** `{"ok": false, "error": "Missing required parameter 'text'"}`.

A body sent as JSON that isn't valid JSON, is nested deeper than 64 levels, or isn't an object is a `400` before the endpoint runs (`{"ok": false, "error": "Invalid JSON body (line 1, byte 9)"}`), never an empty body. A `UTF-16` half without its partner in a JSON string (`"\ud800"`) is read as `U+FFFD`.

### Strict Type Coercion Table

`ServerRegistry.Coerce` strictly converts incoming JSON/query values to your C# parameter types and returns HTTP `400` if a client sends invalid data:

| C# Parameter Type | Accepted Input | Rejected (HTTP `400`) |
| --- | --- | --- |
| `string` | String, number, or boolean (converted via invariant culture) | JSON arrays or nested objects |
| `int` / `long` | Whole numbers or integer strings (`"42"`) | Decimals (`"3.14"`), non-numeric strings (`"abc"`) |
| `double` / `decimal` | Numbers or numeric strings (`"19.95"`). A `decimal` takes a JSON number as it is written: `1.10` is `1.10m`, not the `double` nearest to it | Non-numeric strings |
| `bool` | Booleans, `0`/`1`, or `"true"`/`"false"`/`"yes"`/`"no"`/`"on"`/`"off"` | Unrecognized strings (`"maybe"`) |
| `Dict` | JSON objects or JSON-object strings | Primitives or arrays |
| `List<T>` | JSON arrays (with every element recursively coerced to `T`), or a repeated query key | Non-arrays; a `null` element unless `T` can be null (`List<int?>`, `List<Dict?>`) |

Error messages name the parameter and the type as a client reads it: `Invalid parameter 'tag': expected list of string`, `Invalid parameter 'rows.1': expected object`.

---

## 3. Reading `LynRequest` & Returning Custom `LynResponse`

Return any plain C# value (`Dict`, `List<T>`, `string`, `int`, `bool`) to serialize it as `200 OK` `application/json`, return a `LynNode` to send `text/html`, or return a `LynResponse` for full HTTP control.

### `LynRequest` Quick Reference

| Member | Return Type | Description |
| --- | --- | --- |
| `req.Method` / `req.Path` / `req.QueryString` | `string` | Uppercase HTTP verb, normalized path, and raw query string |
| `req.Header("authorization")` | `string?` | Case-insensitive request header lookup |
| `req.Query("page")` / `req.Query()` | `string?` / `Dictionary<string, string>` | URL query parameters (a key given twice: the last value) |
| `req.QueryAll("tag")` | `List<string>` | Every value of a query key, in order (`?tag=a&tag=b` gives `["a", "b"]`; `tag[]` counts too) |
| `req.Cookie("lyn_session")` / `req.Cookies()` | `string?` / `Dictionary<string, string>` | Parsed request cookies |
| `req.JsonMap()` | `Dict` | Parsed top-level JSON object body (empty for no body or a form). Throws `HttpError` `400` for a body that isn't valid JSON, is nested deeper than 64 levels or isn't an object: the request is answered with that `400` |
| `req.Form()` | `Dictionary<string, string>` | URL-encoded or multipart text fields |
| `req.File("avatar")` / `req.Files` | `UploadedFile?` / `Dictionary<string, UploadedFile>` | Parsed RFC 7578 multipart files |
| `req.RouteParams` | `Dictionary<string, string>` | Captured route parameters |
| `req.User` | `object?` | Authenticated user (set by middleware) |
| `req.ClientIp` | `string` | The visitor's IP address: the connecting address, or what a [trusted proxy](auth-and-middleware.md#behind-a-proxy-trusted_proxies--the-real-client-ip) reports in `X-Forwarded-For`. Rate limits use this |
| `req.RemoteAddr` | `string` | The address that actually connected (your proxy, when there is one) |
| `req.IsHttps` | `bool` | `true` when the request came over HTTPS (directly, or `X-Forwarded-Proto: https` from a trusted proxy) |

Need the request inside a `[Route]` endpoint, an RPC server function or a page? Add a `LynRequest req` parameter: Lyn fills it in (clients can't send it, and a page's is never sent to the browser).

```csharp
// ui/api/search.lyncs: GET /api/search?tag=a&tag=b&q=lyn
[Route("/api/search")]
public Dict search(List<string> tag, LynRequest req, string q = "") =>
    dict("tags", tag, "q", q, "all", req.QueryAll("tag"), "agent", req.Header("user-agent") ?? "");
```

### `LynResponse` Quick Reference

| Factory / Method | Purpose |
| --- | --- |
| `LynResponse.Json(data, status: 200)` | JSON response with `Content-Type: application/json; charset=utf-8` |
| `LynResponse.Text(text, status: 200)` | Plain-text response (`text/plain; charset=utf-8`) |
| `LynResponse.Html(html, status: 200)` | HTML response (`text/html; charset=utf-8`) |
| `LynResponse.Redirect(location, status: 302)` | HTTP redirect to any address, another site too: unlike `Page.redirect` it doesn't check where to (line breaks and tabs are percent-encoded). For an address from the request, use `LynResponse.Redirect(Page.SanitizeLocalPath(next))` |
| `LynResponse.Bytes(bytes, contentType, status: 200)` | Binary downloads (PDFs, images, exports) |
| `LynResponse.Stream(contentType, writerAsync, status: 200)` | Chunked / SSE streaming responses |
| `res.WithHeader(name, value)` | Sets a response header (automatically strips `\r`, `\n`, `\0` to block header injection) |
| `res.HeaderIfAbsent(name, value)` | Sets header only if not already present |
| `res.WithCookie(name, value, maxAgeSeconds, path, httpOnly, secure, sameSite)` | Adds a `Set-Cookie` header (defaults: `path: "/"`, `httpOnly: true`, `secure: false`, `sameSite: "Lax"`) |
| `res.WithSessionCookie(name, token, maxAgeSeconds = 28800, req)` | Sets a session cookie the safe way: `HttpOnly`, `SameSite=Lax`, `Path=/`, and `Secure` in production or when `req` came over HTTPS (`LynResponse.SecureCookieFor(req)`) |

### Structured Error Responses

- **HTTP error**: `throw new LynErrors.HttpError("Task not found", 404);` -> returns HTTP `404` with `{ "ok": false, "error": "Task not found" }`.
- **Bad input**: a body that isn't JSON, a missing required parameter or a value of the wrong type -> HTTP `400` with `{ "ok": false, "error": "Invalid parameter 'year': expected int" }`.
- **Wrong method**: a `[Route]` path called with a method it doesn't take -> HTTP `405` with an `Allow` header (`Allow: POST`) and `{ "ok": false, "error": "Method GET not allowed: /api/books takes POST" }`.
- **Rate limited**: `[RateLimit]` -> HTTP `429` with `Retry-After` (seconds) and `{ "ok": false, "error": "Too many requests" }`.
- **Validation error**: calling `validate(data, rules)` or `throw new LynErrors.ValidationError(stringMap("email", "Already taken"));` -> returns HTTP `422` with:
  ```json
  { "ok": false, "error": "Already taken", "errors": { "email": "Already taken" } }
  ```
- **Unexpected exception**: logs a unique 12-character hex reference ID (`ref`) to stderr with `.lyncs` line mapping, returning the message only to you [at this computer](studio-lsp-testing.md#who-counts-as-this-computer) in development, with passwords masked, and generic `"Internal server error"` to everybody else.

---

## 4. Multipart File Uploads in Endpoints

Inject `UploadedFile?` directly into any `POST` endpoint. Always validate file size and magic-byte MIME types before saving:

```csharp
// ui/api/uploads.lyncs
[Route("/api/attachments", "POST")]
[Auth]
public Dict uploadAttachment(UploadedFile? file, string note = "") {
    if (file is null) throw new LynErrors.HttpError("Missing file upload", 400);

    // Sniffs actual magic bytes (PNG/JPEG/WebP/PDF) instead of trusting client Content-Type
    file.Validate(10 * 1024 * 1024, "image/png", "image/jpeg", "image/webp", "application/pdf");

    string key = "attachments/" + file.SafeFilename();
    LynStorage.Disk("local").Put(key, file.Bytes);

    return dict(
        "ok", true,
        "key", key,
        "type", file.DetectedType(),
        "size", file.Size,
        "note", trim(note)
    );
}
```

See [Uploads & Cloud Storage](uploads-and-storage.md) for signed temporary URLs and AWS SigV4 S3/R2/MinIO uploads.

---

## 5. Built-In Security Defaults

- **Cross-site protection on state-changing routes**: Whenever `Config.Csrf == true` (the default), `POST`, `PUT`, `PATCH`, and `DELETE` endpoints reject requests carrying `Sec-Fetch-Site: cross-site` or a mismatched `Origin` header with HTTP `403`. Server-to-server `curl` and mobile clients without cross-site browser headers continue to work cleanly.
- **Request size caps**: RPC calls and JSON bodies are limited to **1 MiB** (`"max_json_bytes"`, `1048576` bytes); other bodies such as uploads and forms to `10 MB` (`"max_body_bytes"`, `10485760` bytes). Bigger requests get HTTP `413 Payload Too Large`, and when the client announces the size up front (`Content-Length`) Lyn answers without reading the body at all. A multipart request with more than 1,000 parts, or a form with more than 10,000 fields, is also a `413`.
- **Numbers**: `NaN`, `Infinity`, `1e999` and values outside the parameter's type are HTTP `400`.
- **Caching**: responses get `Cache-Control: private, no-cache` unless you set your own.
- **Hardened response headers**: Every response from `LynApp` automatically gets `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, `Referrer-Policy: strict-origin-when-cross-origin`, and `Cross-Origin-Opener-Policy: same-origin` (if not overridden). `Strict-Transport-Security` is added on HTTPS requests when you set `"hsts": true` in `lyn.json`.

---

## Common Mistakes & Troubleshooting

**`res.Header("Cache-Control", "public")` fails to compile**
`res.Header(name)` is the 1-argument header *getter*. To *set* a header on `LynResponse`, call `res.WithHeader("Cache-Control", "public")` (and `res.WithCookie(...)` for cookies).

**`413 Request body too large` for a JSON request that worked before upgrading**
JSON bodies now have their own 1 MiB limit. Raise `"max_json_bytes"` in `lyn.json` if you really need bigger JSON, or send large files as `multipart/form-data` uploads instead.

**`[Route("/api/items")]` does not accept `POST` requests (`405 Method not allowed`)**
The default HTTP method when omitted is `GET` only. Pass `"POST"` or `Methods = new[] { "GET", "POST" }` explicitly. The `405` answer's `Allow` header lists the methods the path takes.

**`400 Missing required parameter 'text'` for an optional field**
A parameter without a default that can't be null is required. Write `string? text` (it is `null` when left out) or `string text = ""`.

**`file.Validate(allowedMimes: ...)` fails to compile**
The parameter name on `UploadedFile.Validate` is `allowedTypes` (`params string[]`): call `file.Validate(5_000_000, "image/png", "application/pdf")`.

**Throwing `new LynErrors.ValidationError("field", "msg")` fails to compile**
`ValidationError` takes a `Dictionary<string, string>`: write `throw new LynErrors.ValidationError(stringMap("field", "msg"));` or use `validate(dict(...), stringMap(...))`.

---

## Practice Exercise (Try It Yourself)

1. Create `ui/api/books.lyncs` with `GET /api/books` (optional `string author = ""` filter) and `POST /api/books` validating `title` (`required|min:2`) and `year` (`required|int|min:1450|max:2100`), returning HTTP `201`.
2. Run `./bin/lyncs list` to confirm both endpoints appear, then test sending invalid data (`year: "abc"` -> HTTP `400`, `year: 1200` -> HTTP `422`) using `curl` or `LynAppTester`.

---

## Next Steps

- [Database, Migrations & ActiveRecord ORM](database.md) — persist endpoint data in SQLite or ADO.NET databases.
- [Uploads & Cloud Storage](uploads-and-storage.md) — store uploaded files locally or on S3/R2/MinIO.
- [Auth, OAuth 2.0 PKCE, Validation & Middleware](auth-and-middleware.md) — secure endpoints with Bearer tokens, sessions, CORS, and rate limits.
