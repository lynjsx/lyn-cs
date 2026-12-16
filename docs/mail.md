# Mail & Notifications (`LynMail`)

`Lyn.Mail.LynMail` sends transactional emails via pure-C# TCP **SMTP** (plain, STARTTLS, or Implicit TLS + AUTH PLAIN/LOGIN), **HTTP API** providers (Resend, Postmark), **LogDriver** (dev console), or **`ArrayDriver` / `Fake()`** (tests) — and can render `.lyncs` components directly into HTML email bodies or enqueue emails onto `LynQueue`.

---

## 1. Configuring a Mail Driver

```csharp
using Lyn.Mail;

LynMail.DefaultFrom("noreply@example.com");

// Pure-C# TCP SMTP with STARTTLS (port 587)
LynMail.Use(new LynMail.SmtpDriver("smtp.example.com", port: 587)
    .StartTls()
    .Auth(LynEnv.Get("SMTP_USER", ""), LynEnv.Get("SMTP_PASS", "")));

// Or Implicit TLS (port 465)
// LynMail.Use(new LynMail.SmtpDriver("smtp.example.com", port: 465).ImplicitTls().Auth(user, pass));

// Or HTTP API (Resend / Postmark)
// LynMail.Use(new LynMail.HttpApiDriver("resend", LynEnv.Get("RESEND_API_KEY", "")));
// LynMail.Use(new LynMail.HttpApiDriver("postmark", LynEnv.Get("POSTMARK_TOKEN", "")));

// Or development console logger
// LynMail.Use(new LynMail.LogDriver());
```

---

## 2. Sending Text, HTML & `.lyncs` Component Emails

```csharp
// Direct HTML + plain-text email
LynMail.Send(
    to: "alice@example.com",
    subject: "Welcome to Lyn C#",
    html: "<h1>Welcome, Alice!</h1><p>Your workspace is ready.</p>",
    text: "Welcome, Alice! Your workspace is ready."
);

// Render a .lyncs component directly as the HTML email body!
LynMail.SendComponent(
    project: app.Project,
    componentName: "WelcomeEmail",
    props: new Dictionary<string, object?> { ["name"] = "Alice", ["loginUrl"] = "https://app.example.com" },
    to: "alice@example.com",
    subject: "Welcome to Lyn C#"
);
```

---

## 3. Queued Background Mail Delivery

Offload SMTP/HTTP latency to `LynQueue` with one method call:

```csharp
string jobId = LynMail.Queue(
    to: "team@example.com",
    subject: "Daily Digest",
    html: "<h2>Today's Summary</h2>"
);
```

---

## 4. Testing with `LynMail.Fake()`

```csharp
var fake = LynMail.Fake();
LynMail.Send("bob@example.com", "Invoice #42", html: "<p>Paid</p>");

var sent = fake.Sent(); // List<LynMail.Message>
// sent.Count == 1, sent[0].To == "bob@example.com", sent[0].Subject == "Invoice #42"
fake.Clear();
```
