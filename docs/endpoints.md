# JSON & Multipart Endpoints

Put `[Route(...)]` on any **lowercase `public` method** in a `.lyncs` file (commonly inside `ui/api/*.lyncs`) to expose a REST / JSON / multipart HTTP endpoint.

---

## 1. Defining Routes & HTTP Methods

```csharp
// ui/api/tasks.lyncs

[Route("/api/tasks", Methods = new[] { "GET" })]
public List<Dict> getTasks(string status = "") {
    var q = LynDb.Table("tasks");
    if (!string.IsNullOrEmpty(status)) q.Where("status", status);
    return q.OrderBy("id", "DESC").Get();
}

[Route("/api/tasks/{id}", Methods = new[] { "GET" })]
public Dict getTask(int id) {
    var row = LynDb.Table("tasks").Where("id", id).First();
    if (row is null) throw new LynErrors.HttpError("Task not found", 404);
    return row;
}

[Route("/api/tasks", Methods = new[] { "POST" })]
[Auth]
[RateLimit(Max = 60, WindowSeconds = 60)]
public LynResponse createTask(string title, string priority = "medium") {
    var clean = Validator.Validate(
        dict("title", title, "priority", priority),
        dict("title", "required|string|min:2|max:140", "priority", "in:low,medium,high")
    );
    long id = LynDb.Table("tasks").Insert(clean);
    return LynResponse.Json(dict("id", id, "title", clean["title"]), status: 201);
}
```

---

## 2. Automatic Parameter Binding

Endpoint parameters bind automatically in this priority order:
1. **`LynRequest`** — receives the full current request object.
2. **`UploadedFile`** — receives the parsed multipart file matching the parameter name (or first uploaded file).
3. **Path parameters** — `{id}`, `{slug}` from the `[Route]` pattern.
4. **JSON body / form fields** — keys from `application/json`, `application/x-www-form-urlencoded`, or `multipart/form-data`.
5. **Query string parameters** — `?status=open&page=2`.
6. **C# default parameter values** — used when omitted.

Type conversion is **strict**: passing `"abc"` for an `int id` parameter returns HTTP `400 Bad Request` with a structured JSON error.

---

## 3. Custom Responses & Errors

Return any plain C# value (`Dict`, `List<T>`, `string`, `int`, `bool`) to auto-serialize as `application/json`, or return a `LynResponse` for full control:

- `LynResponse.Json(data, status: 201)`
- `LynResponse.Text("OK", status: 200)`
- `LynResponse.Html("<h1>Hello</h1>", status: 200)`
- `LynResponse.Redirect("/done", status: 302)`
- `LynResponse.Bytes(bytes, "application/pdf")`
- `res.Header("Cache-Control", "public, max-age=60")`
- `res.Cookie("sid", token, httpOnly: true, secure: true, sameSite: "Lax")`

### Structured Error Responses

- `throw new LynErrors.HttpError("Not found", 404);` → HTTP `404` `{ "error": "Not found" }`
- `throw new LynErrors.ValidationError("email", "Invalid email");` or `Validator.Validate(...)` → HTTP `422` `{ "error": "Validation failed", "errors": { "email": ["Invalid email"] } }`

---

## 4. Built-In CSRF / Cross-Site Protection

State-changing requests (`POST`, `PUT`, `PATCH`, `DELETE`) automatically verify `Origin` / `Referer` / `Sec-Fetch-Site` headers against the request host when cookies are present, preventing cross-site request forgery out of the box while allowing Bearer-token API clients seamlessly.

---

## 5. Multipart File Uploads

Inject `UploadedFile` directly into any `POST` endpoint:

```csharp
[Route("/api/attachments", Methods = new[] { "POST" })]
public Dict uploadAttachment(UploadedFile file, string note = "") {
    file.Validate(
        maxBytes: 10 * 1024 * 1024,
        allowedMimes: new[] { "image/png", "image/jpeg", "image/webp", "application/pdf" }
    );
    string key = file.Store(LynStorage.Disk("local"), "attachments");
    return dict("ok", true, "path", key, "mime", file.MimeType, "size", file.Size, "note", note);
}
```

See [Uploads & Cloud Storage](uploads-and-storage.md) for magic-byte MIME sniffing, signed temporary URLs, and pure-C# AWS SigV4 S3/R2/MinIO uploads.
