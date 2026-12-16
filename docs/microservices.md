# Microservices, `--split` Mode & Events (`LynService` & `LynEvents`)

Start as a fast, zero-overhead monolith — then peel off heavy domains (`billing`, `reports`, `ai`) into isolated worker services **without rewriting a single caller** using `[Service("...")]`.

---

## 1. Annotating Service Functions

Tag any server function in `.lyncs` with `[Service("name")]`:

```csharp
// ui/api/billing.lyncs

[Service("billing")]
[Auth("billing.charge")]
public Dict chargeInvoice(int invoiceId, int amountCents) {
    // Runs locally in monolith mode, or transparently forwards to the "billing" worker pool in split mode!
    return dict("ok", true, "invoiceId", invoiceId, "charged", amountCents);
}
```

---

## 2. Inspecting the Split Topology (`lyncs split:plan`)

```bash
./bin/lyncs split:plan
```

Outputs every discovered `[Service("...")]` group, its methods, and the exact `LYN_SERVICE` + `LYN_SPLIT_SERVICES` environment variables needed to run isolated replicas in production.

---

## 3. Running Isolated Service Workers & Routing

Start a worker serving only the `billing` service:

```bash
LYN_SERVICE_SECRET="super-secret-key" ./bin/lyncs serve --service billing --port 8081
```

Register one or more replica URLs (comma-separated for automatic **round-robin load balancing and failover**) on the primary app:

```csharp
using Lyn.Service;

LynService.RegisterService(
    name: "billing",
    baseUrlOrCsv: "http://10.0.0.11:8081,http://10.0.0.12:8081",
    secret: LynEnv.Get("LYN_SERVICE_SECRET")
);
```

Or configure via environment variables:
- `LYN_SERVICE=billing` — restricts an instance to handle only `billing` RPCs.
- `LYN_SPLIT_SERVICES=billing=http://10.0.0.11:8081,http://10.0.0.12:8081;reports=http://10.0.0.21:8082`
- `LYN_SERVICE_SECRET=...` — shared HMAC key.

### Signed Service-to-Service Auth (`X-Lyn-Service-Sig-V2`)

Every cross-service RPC call signs `timestamp + "." + body` with HMAC-SHA256 in `X-Lyn-Service-Sig-V2` + `X-Lyn-Service-Ts`. Workers verify signatures via `LynService.VerifyRequest(req, secret, maxSkewSeconds: 300)` — rejecting tampered payloads and stale replay attacks (`> 5 min` skew) automatically.

---

## 4. In-Process Event Bus (`LynEvents`)

Decouple domain side effects cleanly with `Lyn.Events.LynEvents`:

```csharp
using Lyn.Events;

LynEvents.On("order.paid", payload =>
{
    var data = (Dictionary<string, object?>)payload!;
    LynMail.Queue(data["email"]!.ToString()!, "Receipt", html: "<p>Thank you!</p>");
});

LynEvents.Once("app.booted", _ => Console.WriteLine("Boot complete"));

LynEvents.Emit("order.paid", new Dictionary<string, object?> { ["email"] = "alice@example.com" });
```
