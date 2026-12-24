# Mail & Notifications (`LynMail`)

**What You'll Learn:** How transactional email works in web applications, how to configure Lyn C#'s four zero-dependency mail drivers (`ArrayDriver` / `Fake()`, `LogDriver`, pure-C# TCP `SmtpDriver` with STARTTLS/Implicit TLS, and `HttpApiDriver` for Resend/Postmark), how to render `.lyncs` components directly into HTML email bodies, how to offload slow email sending to `LynQueue`, and how to assert outgoing emails in automated tests.

---

## Mental Model: Choosing a Mail Driver

Your app sends **transactional emails** (welcome messages, password resets, order receipts, approval alerts) in response to user actions. Rather than hardcoding one provider, `Lyn.Mail.LynMail` lets you swap drivers at startup while keeping every `LynMail.Send(...)` call identical:

| Driver | Transport | Best Used In |
| --- | --- | --- |
| `ArrayDriver` (`LynMail.Fake()`) | Stores `LynMail.Message` records in RAM | Automated unit/integration tests (default before configuring a real driver) |
| `LogDriver` | Writes `To`, `From`, and `Subject` to `Console.Out` (or any `TextWriter`) | Local development when you don't want to send real emails |
| `SmtpDriver` | Pure-C# TCP SMTP (`STARTTLS` on port `587`, `ImplicitTls` on port `465`, `AUTH PLAIN`) | Any standard mail server (Mailpit, Mailgun SMTP, Amazon SES, Fastmail, Postfix) |
| `HttpApiDriver` | HTTPS JSON API via built-in `HttpClient` | Cloud transactional email APIs (**Resend**, **Postmark**, or custom JSON endpoint) |

---

## 1. Configuring a Mail Driver

Set your default sender address and active driver once at startup:

```csharp
using Lyn.Env;
using Lyn.Mail;

LynMail.DefaultFrom(LynEnv.Get("MAIL_FROM", "no-reply@example.com")!);

string driver = LynEnv.Get("MAIL_DRIVER", "log")!;

if (driver == "smtp") {
    LynMail.Use(
        new LynMail.SmtpDriver(
            host: LynEnv.Require("SMTP_HOST"),
            port: LynEnv.GetInt("SMTP_PORT", 587),
            domain: LynEnv.Get("SMTP_DOMAIN", "example.com")!
        )
        .StartTls() // Or .ImplicitTls() for port 465
        .Auth(LynEnv.Require("SMTP_USER"), LynEnv.Require("SMTP_PASS"))
    );
} else if (driver == "resend") {
    LynMail.Use(new LynMail.HttpApiDriver("resend", LynEnv.Require("RESEND_API_KEY")));
} else if (driver == "postmark") {
    LynMail.Use(new LynMail.HttpApiDriver("postmark", LynEnv.Require("POSTMARK_TOKEN")));
} else {
    LynMail.Use(new LynMail.LogDriver());
}
```

> **Built-In SMTP Security Guards:**
> 1. **No plaintext passwords over the network**: `SmtpDriver` refuses to send `AUTH PLAIN` credentials to any non-loopback host unless `.StartTls()` or `.ImplicitTls()` is enabled (throws `IOException`).
> 2. **Header injection protection**: `From`, `To`, and `Subject` containing `\r` or `\n` are rejected with `ArgumentException` before opening a socket.
> 3. **RFC 5321 dot-stuffing**: Every line break (including a lone `\r` or `\n`) is turned into `\r\n` first, then lines starting with `.` (the very first line included) are escaped automatically (`..`), so content can never prematurely terminate SMTP `DATA`.
> 4. **Timeouts and no redirects**: `SmtpDriver` gives up connecting after 10 seconds, and `HttpApiDriver` never follows an HTTP redirect (that would carry your API key to another server).

---

## 2. Sending Plain-Text, HTML & `.lyncs` Component Emails

### Direct `LynMail.Send`

```csharp
LynMail.Send(
    to: "alice@example.com",
    subject: "Welcome to Lyn C#",
    html: "<h1>Welcome, Alice!</h1><p>Your workspace is ready.</p>",
    text: "Welcome, Alice! Your workspace is ready.",
    from: "team@example.com" // optional; defaults to LynMail.DefaultFrom(...)
);
```

### Rendering a `.lyncs` Component as an HTML Email

Instead of concatenating fragile HTML strings in C#, write a static `.lyncs` component (automatic HTML escaping included!) and send it with `LynMail.SendComponent`:

```csharp
// ui/components/WelcomeEmail.lyncs
public LynNode WelcomeEmail(string name, string loginUrl) {
    return (
        <div style="font-family:system-ui,sans-serif;max-width:560px;margin:0 auto;padding:24px;color:#0f172a">
            <h1>Welcome, {name}!</h1>
            <p>Your account is active and ready to use.</p>
            <p>
                <a
                    href={loginUrl}
                    style="display:inline-block;padding:10px 18px;background:#512bd4;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:600"
                >Open Your Workspace</a>
            </p>
        </div>
    );
}
```

Send it from C#:

```csharp
LynMail.SendComponent(
    project: app.Project,
    componentName: "WelcomeEmail",
    props: new Dictionary<string, object?> {
        ["name"] = "Alice",
        ["loginUrl"] = "https://app.example.com/login"
    },
    to: "alice@example.com",
    subject: "Welcome to Lyn C#"
);
```

---

## 3. Queued Background Mail Delivery (`LynMail.Queue`)

Sending an email over SMTP or HTTPS can take 300 ms to 2 seconds — which makes a signup form feel sluggish if you block the HTTP response waiting for the mail server.

`LynMail.Queue(...)` registers the `"lyn:mail"` queue handler (with `maxAttempts: 3` and exponential retry backoff) and dispatches the email asynchronously onto `LynQueue`:

```csharp
// Returns immediately with a durable job ID (e.g. "job_9f4b...")
string jobId = LynMail.Queue(
    to: "team@example.com",
    subject: "Daily Digest",
    html: "<h2>Today's Summary</h2><p>14 tasks completed.</p>"
);
```

In development, Lyn Studio (`/_lyn/studio` → **Activity** → **Sent Mail**) shows each message with its text, its HTML and what the driver said, also those a queue worker sent. They are kept for a day in `.lyn-cache/studio/`, never in production: see [Activity](studio-lsp-testing.md#activity-live-events-scheduled-tasks-and-mail).

Run `./bin/lyncs queue:work` (or `lyncs serve --worker`) to deliver queued emails reliably with automatic retries on transient network hiccups.

---

## 4. Testing Emails with `LynMail.Fake()`

Never hit real SMTP servers in unit tests. Call `LynMail.Fake()` to install a fresh in-memory `ArrayDriver` and assert on sent messages:

```csharp
using Lyn.Mail;

var fake = LynMail.Fake();
LynMail.DefaultFrom("noreply@acme.test");

LynMail.Send("bob@acme.test", "Invoice #42", html: "<p>Paid in full.</p>");

List<LynMail.Message> sent = fake.Sent();
// sent.Count == 1
// sent[0].To == "bob@acme.test"
// sent[0].From == "noreply@acme.test"
// sent[0].Subject == "Invoice #42"
// sent[0].Html == "<p>Paid in full.</p>"

fake.Clear();
```

---

## `LynMail` API Reference

| Member | Behavior |
| --- | --- |
| `LynMail.DefaultFrom(address)` | Sets fallback `From` header (default `"no-reply@localhost"`) |
| `LynMail.Use(IDriver)` | Sets the active delivery driver |
| `LynMail.Fake()` | Installs and returns a fresh `ArrayDriver` for tests |
| `LynMail.Send(to, subject, html?, text?, from?)` | Delivers a `LynMail.Message` synchronously via the active driver |
| `LynMail.SendComponent(project, componentName, props, to, subject, from?)` | Renders a `.lyncs` component to HTML and delivers it |
| `LynMail.Queue(to, subject, html?, text?, from?)` | Enqueues delivery onto `LynQueue` (`"lyn:mail"`, 3 attempts) and returns `jobId` |
| `LynMail.Reset()` | Resets driver to empty `ArrayDriver` and default `From` |

---

## Common Mistakes & Troubleshooting

**`Refusing to send SMTP credentials to smtp.example.com without TLS`**
Call `.StartTls()` (port 587) or `.ImplicitTls()` (port 465) before `.Auth(user, pass)`. Plaintext auth is only permitted on loopback (`127.0.0.1` / `localhost`) for local mail catchers like Mailpit.

**`SMTP server ... does not offer STARTTLS`**
Your mail server on that port either uses Implicit TLS (port 465 -> switch `.StartTls()` to `.ImplicitTls()`) or is a local dev catcher with no TLS (remove `.StartTls()` on `127.0.0.1:1025`).

**Queued emails stay in `"queued"` state and never arrive**
`LynMail.Queue(...)` enqueues jobs into `LynQueue`. Make sure you process jobs via `./bin/lyncs queue:work` or a background `LynQueue.WorkAll()` loop.

**Dynamic links in `WelcomeEmail.lyncs` became `about:invalid#lyn-blocked`**
Lyn's JSX URL sanitizer runs on email components too! Make sure `loginUrl` begins with `https://` or `http://` (never `javascript:`).

---

## Practice Exercise (Try It Yourself)

1. Create `ui/components/OrderReceiptEmail.lyncs` accepting `int orderId`, `string customerName`, and `double total`.
2. Write a short C# test using `var fake = LynMail.Fake();` that calls `LynMail.SendComponent(...)`, verifies `fake.Sent().Count == 1`, and checks that `<script>` passed inside `customerName` was automatically HTML-escaped in `fake.Sent()[0].Html`.

---

## Next Steps

- [Durable Job Queue & Live Progress](queue.md) — run background workers and recover failed mail deliveries.
- [Scheduled Tasks & Cron](schedule.md) — send automated daily or weekly digest emails on a cron schedule.
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — inspect queued and failed jobs in `/_lyn/studio`.
