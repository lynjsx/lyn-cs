# File Uploads & Cloud Storage (`UploadedFile` & `LynStorage`)

Lyn C# includes multipart file upload parsing with **magic-byte MIME sniffing**, a path-traversal- and symlink-safe **`LocalDisk`** with HMAC-signed temporary URLs, and a pure-C# **AWS Signature V4 `S3Disk`** compatible with Amazon S3, Cloudflare R2, and MinIO — with zero NuGet dependencies.

---

## 1. Handling Multipart Uploads (`UploadedFile`)

Inject `UploadedFile` directly into any `[Route(..., Methods = new[] { "POST" })]` endpoint:

```csharp
[Route("/api/upload", Methods = new[] { "POST" })]
public Dict uploadDocument(UploadedFile file) {
    // Magic-byte sniffing verifies real file signatures (PNG, JPEG, GIF, WebP, PDF, ZIP)
    // rather than trusting client-supplied Content-Type headers!
    file.Validate(
        maxBytes: 10 * 1024 * 1024,
        allowedMimes: new[] { "image/png", "image/jpeg", "image/webp", "application/pdf" }
    );

    string storedKey = file.Store(LynStorage.Disk("local"), "documents");
    return dict(
        "ok", true,
        "key", storedKey,
        "url", LynStorage.Disk("local").Url(storedKey),
        "mime", file.MimeType,
        "size", file.Size
    );
}
```

Combine with reactive `call()` in `.lyncs` to get an automatic `0–100%` upload progress indicator (`upload.progress`) — see [Components](components.md#5-reactive-call-wrapper-external-apis--upload-progress).

---

## 2. Local Disk & Signed Temporary URLs

```csharp
using Lyn.Storage;

var local = new LynStorage.LocalDisk(root: "storage/uploads", publicPrefix: "/uploads");
LynStorage.Register("local", local);

// Write & read
local.Put("reports/q4.csv", "id,total\n1,500\n");
byte[]? data = local.Get("reports/q4.csv");
bool exists = local.Exists("reports/q4.csv");
List<string> files = local.List("reports");
local.Delete("reports/q4.csv");

// Signed temporary download URL (expires in 300s)
string signedUrl = local.TemporaryUrl("invoices/2026-01.pdf", ttlSeconds: 300);
// Verify signature on your download endpoint:
bool valid = local.VerifyTemporaryUrl(key, exp, sig);
```

Security built into `LocalDisk`:
- Rejects `..`, null bytes, absolute paths, and symlink escapes outside `root` with `UnauthorizedAccessException`.

---

## 3. Pure-C# AWS SigV4 `S3Disk` (S3, Cloudflare R2, MinIO)

```csharp
var s3 = new LynStorage.S3Disk(
    bucket: LynEnv.Get("S3_BUCKET", "my-bucket"),
    region: LynEnv.Get("S3_REGION", "us-east-1"),
    accessKey: LynEnv.Get("S3_ACCESS_KEY", ""),
    secretKey: LynEnv.Get("S3_SECRET_KEY", ""),
    endpoint: LynEnv.Get("S3_ENDPOINT") // e.g. https://<account>.r2.cloudflarestorage.com or http://127.0.0.1:9000
);
LynStorage.Register("s3", s3);

s3.Put("avatars/alice.png", pngBytes);
byte[]? downloaded = s3.Get("avatars/alice.png");
string url = s3.Url("avatars/alice.png");
string presigned = s3.TemporaryUrl("avatars/alice.png", ttlSeconds: 600);
```

Every request (`PUT`, `GET`, `HEAD`, `DELETE`, `List`, and presigned `TemporaryUrl`) is signed with standard AWS Signature Version 4 (`AWS4-HMAC-SHA256`) using .NET's built-in `HMACSHA256` and `HttpClient`.
