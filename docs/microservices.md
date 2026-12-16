# Microservices, `--split` Mode & Events (`LynService` & `LynEvents`)

**What You'll Learn:** How to build a fast single-process monolith first and later peel heavy domains (`billing`, `reports`, `ai`) into isolated worker services **without rewriting your UI or callers**, how `X-Lyn-Service-Sig-V2` HMAC signing prevents spoofing and replay attacks, how comma-separated replica lists give you automatic round-robin failover, and how to decouple internal domain side effects with `LynEvents`.

---

## Plain-English Mental Model: Monolith First, Split When Needed

Most teams regret splitting into microservices on Day 1 because local development, debugging, and refactoring become slow. Yet later, you might genuinely want `billing` or `pdf-reports` running on separate machines with their own CPU/memory limits.

Lyn C#'s **`[Service("...")]`** attribute gives you both worlds:
- **In monolith mode (default)**: Calling `chargeInvoice(42, 4900)` runs right inside your main `.NET` process — zero network hops, instant stack traces.
- **In `--split` mode**: Without changing a single caller in your `.lyncs` pages, `ServerRegistry.InvokeRpc` detects that `"billing"` is registered on remote workers, signs the JSON body with HMAC-SHA256 (`X-Lyn-Service-Sig-V2`), forwards the call over HTTP with round-robin failover, and returns the exact result!

---

## 1. Annotating Service Functions with `[Service("...")]`

Place `[Service("name")]` above any public lowercase server function in a `.lyncs` file:

```csharp
// ui/api/billing.lyncs

[Service("billing")]
[Auth("billing.charge")]
public Dict chargeInvoice(int invoiceId, int amountCents) {
    validate(
        dict("invoiceId", invoiceId, "amountCents", amountCents),
        stringMap("invoiceId", "required|int|min:1", "amountCents", "required|int|min:50")
    );
    return dict("ok", true, "invoiceId", invoiceId, "charged", amountCents);
}

[Service("reports")]
[Auth]
public Dict buildQuarterlyReport(int year, int quarter) {
    return dict("ok", true, "year", year, "quarter", quarter);
}
```

---

## 2. Inspecting Your Split Topology (`lyncs split:plan`)

Run `./bin/lyncs split:plan` to see every discovered `[Service("...")]` group and its RPC methods:

```bash
./bin/lyncs split:plan ./my-app
```

Expected JSON output:

```json
{
  "services": {
    "billing": [
      "chargeInvoice"
    ],
    "reports": [
      "buildQuarterlyReport"
    ]
  }
}
```

---

## 3. Running Isolated Service Workers & Round-Robin Failover

### Step A: Start One or More Isolated Service Workers

Set `LYN_SERVICE` (identifying which service this node executes locally) and `LYN_SERVICE_SECRET` (the shared 32+ byte HMAC key), and start the worker with `--service` (or `"service_only": true` in `lyn.json`):

```bash
# Billing replica 1
LYN_SERVICE=billing LYN_SERVICE_SECRET="replace-with-64-char-random-secret" \
  ./bin/lyncs serve --dir my-app --service --port 8091

# Billing replica 2
LYN_SERVICE=billing LYN_SERVICE_SECRET="replace-with-64-char-random-secret" \
  ./bin/lyncs serve --dir my-app --service --port 8092
```

### Step B: Point the Primary App at Your Service Replicas

From the CLI with `--split`:

```bash
LYN_SERVICE_SECRET="replace-with-64-char-random-secret" \
  ./bin/lyncs serve --dir my-app --port 8085 --split=billing=http://127.0.0.1:8091
```

Or programmatically in startup C# with **comma-separated replica URLs** for automatic round-robin load balancing and failover:

```csharp
using Lyn.Env;
using Lyn.Service;

LynService.RegisterService(
    name: "billing",
    baseUrlOrCsv: "http://10.0.0.11:8091,http://10.0.0.12:8091",
    secret: LynEnv.Require("LYN_SERVICE_SECRET"),
    rpcPath: "/_lyn/rpc"
);

// You can also invoke a remote service explicitly from plain C#:
object? result = LynService.Call("billing", "chargeInvoice", new List<object?> { 42, 4900 });
```

If replica 1 fails with a network timeout or connection error, `LynService.Call` automatically fails over to replica 2 before returning HTTP `503 Service Unavailable`.

---

## 4. Security: `X-Lyn-Service-Sig-V2` & Replay Protection

Every outbound request sent by `LynService.Call(...)` attaches three headers when a secret is configured:
- `X-Lyn-Service-Ts`: current Unix timestamp in seconds.
- `X-Lyn-Service-Sig-V2`: lowercase hex `HMAC-SHA256("{timestamp}.{rawBody}", secret)`.
- `X-Lyn-Service-Sig`: legacy v1 body HMAC (`HMAC-SHA256(rawBody, secret)`).

When a service node (`--service` / `"service_only": true`) receives `POST /_lyn/rpc`, `LynApp.CheckServiceSignature` verifies the request via `LynService.VerifyRequest(req, secret, maxSkewSeconds: 300)`:
1. Rejects missing `X-Lyn-Service-Ts` or `X-Lyn-Service-Sig-V2` with HTTP `401`.
2. Rejects timestamps skewed more than **5 minutes (300 seconds)** from server UTC time.
3. Compares the HMAC in constant time (`CryptographicOperations.FixedTimeEquals`).
4. Records each verified signature in a bounded 100,000-entry replay cache so replaying the exact same captured HTTP request a second time is rejected with HTTP `401`!

---

## 5. In-Process Domain Event Bus (`LynEvents`)

Even inside a single-process monolith, keep features cleanly decoupled with `Lyn.Events.LynEvents` (and the `.lyncs` shortcut `emitEvent("order.paid", payload)`):

```csharp
using Lyn.Events;
using Lyn.Mail;

// Subscribe permanently
LynEvents.On("order.paid", payload => {
    var data = (Dictionary<string, object?>)payload!;
    string email = data["email"]!.ToString()!;
    LynMail.Queue(email, "Payment Receipt", html: "<p>Thank you for your order!</p>");
});

// Subscribe once (automatically removed after firing)
LynEvents.Once("app.booted", _ => {
    Console.WriteLine("App boot complete");
});

// Emit returns the number of listeners notified
int notified = LynEvents.Emit("order.paid", new Dictionary<string, object?> {
    ["orderId"] = 104,
    ["email"] = "alice@example.com"
});

// Remove all listeners for an event or reset in tests
LynEvents.Off("order.paid");
LynEvents.Reset();
```

---

## Common Mistakes & Troubleshooting

**Running `./bin/lyncs serve --service billing --port 8091` treats `billing` as the project folder**
`--service` is a boolean flag (turning on `service_only` mode). Pass the service name via the `LYN_SERVICE` environment variable: `LYN_SERVICE=billing LYN_SERVICE_SECRET="..." ./bin/lyncs serve --dir my-app --service --port 8091`.

**`A service node (--service / "service_only": true) needs LYN_SERVICE_SECRET`**
Service nodes refuse to boot without `LYN_SERVICE_SECRET` so internal RPCs can never be called unauthenticated. Generate a 32+ byte secret and provide the identical value to both the gateway and workers.

**Cross-service calls fail with `401 Invalid or replayed service signature`**
Check three things: (1) both gateway and worker share the exact same `LYN_SERVICE_SECRET`, (2) server clocks are synced via NTP within 300 seconds, and (3) a proxy is not rewriting or re-serializing the raw JSON body before it reaches the worker.

**Circular calls when running a service worker**
If a worker has `LYN_SERVICE=billing` AND also called `LynService.RegisterService("billing", ...)`, `LynService.IsLocalService("billing")` detects it is the local owner and executes locally rather than looping over HTTP.

---

## Practice Exercise (Try It Yourself)

1. Annotate a server function in a test app with `[Service("math")]` (for example `public int addRemote(int a, int b) => a + b;`).
2. Run `./bin/lyncs split:plan` and confirm `"math": ["addRemote"]` appears.
3. Start a worker on port `8091` with `LYN_SERVICE=math LYN_SERVICE_SECRET=test-secret-key-at-least-32-bytes-long ./bin/lyncs serve --service --port 8091`, and test calling it from a second server started with `--split=math=http://127.0.0.1:8091`.

---

## Next Steps

- [ASP.NET Core & Razor Integration](aspnetcore.md) — host `LynApp` inside Kestrel and ASP.NET Core.
- [Durable Job Queue & Live Progress](queue.md) — pair services with asynchronous background jobs.
- [CLI & Scaffolding (`lyncs`)](cli.md) — review `--service`, `--split`, and `split:plan`.
