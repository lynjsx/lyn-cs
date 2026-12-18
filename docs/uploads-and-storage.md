# File Uploads & Cloud Storage (`UploadedFile` & `LynStorage`)

**What You'll Learn:** How browsers upload files with `multipart/form-data`, why trusting filenames or `Content-Type` headers is a major security trap, how `UploadedFile` verifies real **magic bytes**, how to save files safely with traversal- and symlink-proof `LocalDisk` (plus HMAC-signed temporary URLs), and how to upload directly to Amazon S3, Cloudflare R2, or MinIO using pure-C# AWS Signature V4 (`S3Disk`).

---

## Plain-English Security Model for File Uploads

File uploads are one of the highest-risk features in any web app if handled naively. Lyn C# defends against the classic upload vulnerabilities out of the box:

| Attack | How Attackers Try It | How Lyn C# Stops It |
| --- | --- | --- |
| **Fake `Content-Type`** | Rename `evil.html` or `xss.svg` to `avatar.png` and send `Content-Type: image/png` | `UploadedFile.DetectedType()` inspects the actual **magic bytes** of the file header, ignoring untrusted headers |
| **Stored XSS via SVG / HTML** | Upload an `.svg` file containing `<script>` and serve it from your domain | `UploadedFile.Validate()` **blocks** `text/html`, `application/xhtml+xml`, `image/svg+xml`, `text/xml`, and `application/xml` by default — even when you allow `"image/*"`! |
| **Wrong extension** | Upload an HTML page named `photo.png` (or a PNG named `avatar.html`) so the stored file is served as a page | `SafeFilename()` takes the extension from the **detected content**, not the client's name: HTML, SVG and XML are stored as `.bin` |
| **Path Traversal** | Upload a filename like `../../appsettings.json` | `SafeName()` / `SafeFilename()` strip directories and unsafe chars; `LocalDisk` rejects `..` and root escapes with `ArgumentException`; `S3Disk` refuses keys like `../tenant-b/x` |
| **Too many parts** | Send one request with 100,000 tiny form fields to tie up the server | More than 1,000 multipart parts (fields + files) in one request is HTTP `413` |
| **Symlink Escape** | Trick the server into writing through a symlink pointing outside `storage/` | `LocalDisk` checks `FileAttributes.ReparsePoint` on the file AND every parent directory up to `root` |

---

## 1. Receiving & Validating Uploads (`UploadedFile`)

Inject `UploadedFile?` into any `POST` `[Route]` endpoint. Combine it with reactive `call()` on the frontend to get a live `0–100%` progress bar automatically:

```csharp
// ui/pages/documents.lyncs

[Route("/api/documents/upload", "POST")]
[Auth]
public Dict uploadDocument(UploadedFile? file, string category = "general") {
    if (file is null) throw new LynErrors.HttpError("Please select a file", 400);

    // Max 10 MB; allow PNG, JPEG, WebP, or PDF (magic-byte verified!)
    file.Validate(10 * 1024 * 1024, "image/png", "image/jpeg", "image/webp", "application/pdf");

    string key = $"{trim(category)}/{file.SafeFilename()}";
    var local = (LynStorage.LocalDisk)LynStorage.Disk("local");
    local.Put(key, file.Bytes);

    return dict(
        "ok", true,
        "key", key,
        "originalName", file.SafeName(),
        "type", file.DetectedType(),
        "size", file.Size,
        "downloadUrl", local.TemporaryUrl(key, ttlSeconds: 300)
    );
}

public LynNode DocumentUploader() {
    Page.title("Upload Document");
    var upload = call("/api/documents/upload", dict("method", "POST", "lazy", true));

    return (
        <section class="card">
            <h1>Upload Document</h1>
            <input type="file" onChange={e => {
                var selected = e.target.files[0];
                if (selected != null) {
                    var fd = new FormData();
                    fd.append("file", selected);
                    fd.append("category", "invoices");
                    upload.run(fd);
                }
            }} />
            {upload.loading ? (
                <div>
                    <progress value={upload.progress} max="100"></progress>
                    <span> {upload.progress}%</span>
                </div>
            ) : null}
            {upload.error != null ? <p style="color:#dc2626">{upload.error}</p> : null}
            {upload.data != null ? (
                <p>
                    Saved <strong>{get(upload.data, "originalName")}</strong> ({get(upload.data, "type")}, {get(upload.data, "size")} bytes) —{" "}
                    <a href={str(get(upload.data, "downloadUrl"))}>Temporary Download Link (5 min)</a>
                </p>
            ) : null}
        </section>
    );
}
```

### `UploadedFile` API Reference

| Member | Return Type | Description |
| --- | --- | --- |
| `FieldName` / `FileName` / `ContentType` | `string` | Raw multipart field name, client filename, and client header MIME |
| `Bytes` / `Size` | `byte[]` / `long` | Raw uploaded bytes and byte length |
| `TextContent()` | `string` | Decodes `Bytes` as UTF-8 text (ideal for CSV imports) |
| `DetectedType()` | `string` | Magic-byte detected MIME (`image/png`, `image/jpeg`, `image/gif`, `image/webp`, `application/pdf`, `application/zip`, `text/html`, `image/svg+xml`, `application/xml`, `application/json`, `text/csv`, `text/plain`, `application/octet-stream`) |
| `Validate(maxBytes = 10MB, params string[] allowedTypes)` | `UploadedFile` | Throws HTTP `413` if oversized, HTTP `415` if type is disallowed or dangerous |
| `SafeName()` | `string` | Strips path segments, replaces unsafe chars with `_`, trims leading dots |
| `SafeExtension()` | `string` | The extension that matches the **detected content**: `.png`, `.jpg`, `.gif`, `.webp`, `.pdf`, `.json`, `.csv`; HTML, SVG, XML and unknown types become `.bin`; zip files keep `.docx`/`.xlsx`/`.pptx`/`.odt`/`.epub`... if the client named it so (else `.zip`), and plain text keeps `.txt`/`.md`/`.csv`/`.log`... (else `.txt`) |
| `SafeFilename()` | `string` | Generates `<unixTimestamp>_<16-char-random-hex><SafeExtension()>` for collision-free storage |
| `SaveInto(directory, customName = null)` | `string` | Writes directly into a local directory with path-escape checks, returning the full path. A `customName` is cleaned like `SafeName()` (folders, control characters and leading dots removed) |

```csharp
// The client says "invoice.html", but the bytes are a real PDF:
file.SafeName();      // "invoice.html"  (cleaned, but still the client's name: only for display)
file.SafeExtension(); // ".pdf"          (from the content)
file.SafeFilename();  // "1797000000_3f9a0c1d2b4e5f60.pdf"  (use this to store it)
```

---

## 2. Local Storage & HMAC-Signed Temporary URLs (`LocalDisk`)

Register a named disk once at startup with `LynStorage.Register(...)`:

```csharp
using Lyn.Storage;

var local = new LynStorage.LocalDisk(root: "storage/uploads", publicPrefix: "/files");
LynStorage.Register("local", local);

// Write, check, read, list, delete
local.Put("reports/q4.csv", "id,total\n1,500\n");
bool exists = local.Exists("reports/q4.csv");
byte[]? data = local.Get("reports/q4.csv");
List<string> keys = local.List("reports");
local.Delete("reports/q4.csv");

// Public URL & HMAC-signed expiring URL (signed with LynAuth.Secret())
string publicUrl = local.Url("reports/q4.csv");                       // /files/reports/q4.csv
string tempUrl = local.TemporaryUrl("invoices/2026-01.pdf", 300);     // /files/invoices/2026-01.pdf?exp=...&sig=...
```

> **Upgrading from an older build:** temporary URLs signed before `v0.1.0` no longer verify (the signature now covers a message that can't be confused with any other signature made with your secret). Links you already sent out stop working; generate fresh ones.

### Verifying Signed Temporary URLs on a Download Endpoint

Serve private files safely without putting them inside `public/`:

```csharp
// ui/api/files.lyncs
[Route("/files/{*key}", "GET")]
public LynResponse downloadSignedFile(string key, long exp = 0, string sig = "") {
    var local = (LynStorage.LocalDisk)LynStorage.Disk("local");
    if (!local.VerifyTemporaryUrl(key, exp, sig)) {
        throw new LynErrors.HttpError("Link expired or signature invalid", 403);
    }
    byte[]? bytes = local.Get(key);
    if (bytes is null) throw new LynErrors.HttpError("File not found", 404);
    return LynResponse.Bytes(bytes, "application/octet-stream")
        .WithHeader("Content-Disposition", $"attachment; filename=\"{Path.GetFileName(key)}\"")
        .WithHeader("Cache-Control", "private, no-store");
}
```

---

## 3. Pure-C# AWS SigV4 Cloud Storage (`S3Disk`)

`LynStorage.S3Disk` implements standard **AWS Signature Version 4 (`AWS4-HMAC-SHA256`)** using .NET's built-in `HMACSHA256`, `SHA256`, and `HttpClient` — no AWS SDK NuGet package needed. It works with **Amazon S3**, **Cloudflare R2**, **DigitalOcean Spaces**, and local **MinIO**.

```csharp
using Lyn.Env;
using Lyn.Storage;

// Amazon S3 (leave endpoint null to use https://s3.<region>.amazonaws.com)
var s3 = new LynStorage.S3Disk(
    bucket: LynEnv.Require("S3_BUCKET"),
    region: LynEnv.Get("S3_REGION", "us-east-1")!,
    endpoint: LynEnv.Get("S3_ENDPOINT"), // e.g. "https://<account>.r2.cloudflarestorage.com" or "http://127.0.0.1:9000"
    accessKey: LynEnv.Require("S3_ACCESS_KEY"),
    secretKey: LynEnv.Require("S3_SECRET_KEY")
);
LynStorage.Register("s3", s3);

// Upload, check, download, delete
s3.Put("avatars/alice.png", pngBytes);
bool ok = s3.Exists("avatars/alice.png");
byte[]? downloaded = s3.Get("avatars/alice.png");
s3.Delete("avatars/alice.png");

// Inspect generated AWS4-HMAC-SHA256 headers directly (great for unit tests)
Dictionary<string, string> headers = s3.SignHeaders("PUT", "avatars/alice.png", pngBytes);

// The object's full URL (the key is checked first)
string objectUrl = s3.ObjectUrl("avatars/alice.png");
```

```csharp
string link = s3.TemporaryUrl("invoices/2026-01.pdf", ttlSeconds: 300);
// https://s3.../my-bucket/invoices/2026-01.pdf?X-Amz-Algorithm=AWS4-HMAC-SHA256&...&X-Amz-Expires=300&X-Amz-Signature=...
```

A presigned GET: anyone with the link downloads the object from a private bucket until it expires (1 second to 7 days).

**Safe keys.** Before any request, `S3Disk` checks the key with `LynStorage.S3Disk.CheckKey(key)`. A key with an empty, `.` or `..` part (`a//b`, `../tenant-b/x`), a backslash, or a control character throws `ArgumentException`, because the URL would otherwise point outside your bucket (`../tenant-b/x` becomes another bucket). Keys made with `SafeFilename()` always pass.

**No redirects.** `S3Disk` never follows an HTTP redirect (it would carry your signed request to another server) and gives up connecting after 10 seconds. Use the endpoint URL your provider gives you, not one that redirects.

### `IDisk` / `LocalDisk` / `S3Disk` Summary

| Method | `LocalDisk` | `S3Disk` | Behavior |
| --- | --- | --- | --- |
| `Put(key, byte[] or string)` | Yes | Yes | Writes object to disk or bucket and returns `key` |
| `Get(key)` | Yes | Yes | Returns `byte[]?` or `null` if not found (`404`) |
| `Exists(key)` | Yes | Yes | Returns `true` if file exists (`HEAD` on S3) |
| `Delete(key)` | Yes | Yes | Deletes object and returns `true` if removed |
| `List(prefix)` | Yes | — | Recursively lists keys under `prefix` |
| `Url(key)` / `TemporaryUrl(key, ttl)` / `VerifyTemporaryUrl(key, exp, sig)` | Yes | — | Public URL and HMAC-SHA256 expiring download links |
| `TemporaryUrl(key, ttlSeconds, now?)` | — | Yes | Presigned SigV4 GET URL that expires |
| `SignHeaders(method, key, payload, now?)` | — | Yes | Computes `x-amz-date`, `x-amz-content-sha256`, and `Authorization` AWS4 signature |
| `ObjectUrl(key)` / `CheckKey(key)` | — | Yes | Full object URL / key validation (throws `ArgumentException` for unsafe keys) |

---

## Common Mistakes & Troubleshooting

**`File type 'image/svg+xml' is not allowed` even though I passed `"image/*"`**
This is an intentional security defense: SVG files can embed `<script>` tags and execute JavaScript on your origin. `"image/*"` allows PNG, JPEG, GIF, and WebP while blocking SVG. Only allow `"image/svg+xml"` explicitly if you sanitize SVGs and serve them with `Content-Security-Policy: sandbox`.

**`HTTP 413 Request body too large` when uploading a 15 MB video**
`LynConfig.MaxBodyBytes` defaults to `10485760` (10 MB). Increase `"max_body_bytes"` in `lyn.json` (for example `52428800` for 50 MB) and pass a matching `maxBytes` to `file.Validate(...)`. (JSON bodies and RPC calls have their own, smaller 1 MiB limit, `"max_json_bytes"`; send files as `multipart/form-data`, not base64 inside JSON.)

**My uploaded `notes.html` was stored as `....bin`**
That is on purpose: `SafeFilename()` never stores a file under an extension a web server would run or render as a page. If you need the original name for display, keep `file.SafeName()` in your database next to the stored key.

**`ArgumentException: Invalid storage key` from `S3Disk`**
The key has `..`, `.`, an empty part (`//`), a backslash, or a control character. Build keys from fixed folder names plus `file.SafeFilename()`.

**`Storage disk 'local' not registered`**
Call `LynStorage.Register("local", new LynStorage.LocalDisk("storage/uploads"))` during application startup before calling `LynStorage.Disk("local")`.

**Forgetting `Content-Type` on `FormData` upload in browser code**
Do **not** manually set `Content-Type: multipart/form-data` in `call()` headers when passing a `new FormData()` body — the browser must generate the multipart `boundary=...` parameter automatically.

---

## Practice Exercise (Try It Yourself)

1. Register a `LocalDisk` pointing to `storage/uploads` and create a `POST /api/avatars` endpoint that validates `maxBytes: 2 * 1024 * 1024` and `"image/*"`.
2. Write an in-process test with `LynAppTester.PostMultipart` sending:
   - A real PNG header (`{ 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }`) -> assert HTTP `200`.
   - A spoofed SVG file (`"<svg onload=alert(1)></svg>"`) labeled `"image/png"` -> assert HTTP `415`!

---

## Next Steps

- [JSON & Multipart Endpoints](endpoints.md) — learn how `UploadedFile` binds alongside route and form parameters.
- [Components, State & Server Functions](components.md) — review `call()` options (`progress`, `loading`, `error`).
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — test uploads with `LynAppTester.PostMultipart`.
