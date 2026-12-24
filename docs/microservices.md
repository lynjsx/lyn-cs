# Microservices, `--split` Mode & Events (`LynService` & `LynEvents`)

**What You'll Learn:** How to build a fast single-process monolith first and later peel heavy domains (`billing`, `reports`, `ai`) into isolated worker services **without rewriting your UI or callers**, how `X-Lyn-Service-Sig-V3` HMAC signing prevents spoofing and replay attacks (and how to upgrade a fleet that still sends V2), how comma-separated replica lists give you automatic round-robin failover, and how to decouple internal domain side effects with `LynEvents`.

---

## Plain-English Mental Model: Monolith First, Split When Needed

Most teams regret splitting into microservices on Day 1 because local development, debugging, and refactoring become slow. Yet later, you might genuinely want `billing` or `pdf-reports` running on separate machines with their own CPU/memory limits.

Lyn C#'s **`[Service("...")]`** attribute gives you both worlds:
- **In monolith mode (default)**: Calling `chargeInvoice(42, 4900)` runs right inside your main `.NET` process — zero network hops, instant stack traces.
- **In `--split` mode**: Without changing a single caller in your `.lyncs` pages, `ServerRegistry.InvokeRpc` detects that `"billing"` is registered on remote workers, signs the call with HMAC-SHA256 (`X-Lyn-Service-Sig-V3`), forwards the call over HTTP with round-robin failover, and returns the exact result!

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

```text
browser handler calls chargeInvoice(...)  -> POST /_lyn/rpc on the app node, forwarded signed to billing
nothing in the browser calls it            -> 404 for visitors; LynService.Call("billing", "chargeInvoice", ...) still works
```

A `[Service]` function is an RPC for visitors only if browser code calls it; the mesh, with a valid `X-Lyn-Service-Sig-V3`, reaches every `[Service]` function.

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

### On One Machine: `--split`

```bash
./bin/lyncs serve my-app --split                  # every [Service] of the app gets its own process
./bin/lyncs serve my-app --split=billing --replicas=2
./bin/lyncs serve my-app --split=billing=http://10.0.0.7:8091   # one that runs elsewhere
```

```text
  Service billing    -> http://127.0.0.1:53817, http://127.0.0.1:53818
```

Each child is `lyncs serve --service` with `LYN_SERVICE` set; the gateway signs with `LYN_SERVICE_SECRET` (a random one when unset) and stops the children when it stops. `--split-port=9100` picks the ports from 9100 up instead of free ones.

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
  ./bin/lyncs serve --dir my-app --port 8080 --split=billing=http://127.0.0.1:8091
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

## 4. Security: `X-Lyn-Service-Sig-V3` & Replay Protection

Every outbound request sent by `LynService.Call(...)` attaches these headers when a secret is configured:
- `X-Lyn-Service-Ts`: current Unix timestamp in seconds.
- `X-Lyn-Service-Sig-V3`: lowercase hex `HMAC-SHA256("{timestamp}.{METHOD}.{path}.{rawBody}", secret)`, for example `HMAC("1797000000.POST./_lyn/rpc.{...json...}")`. The path is the receiver's RPC path (`rpcPath`, default `/_lyn/rpc`).
- `X-Lyn-Service-Sig-V2` (timestamp + body only) and `X-Lyn-Service-Sig` (legacy body-only V1): still sent so nodes running an older Lyn version keep working during an upgrade.

Signing the method and path as well as the body means a captured call can't be re-sent to another path or with another method.

When a node receives `POST /_lyn/rpc` with a signature, `LynApp.CheckServiceSignature` verifies it via `LynService.VerifyRequest(req, secret, maxSkewSeconds: 300, allowV2: ...)`:
1. A **service-only node** (`--service` / `"service_only": true`) accepts **only V3**. Missing `X-Lyn-Service-Ts` or `X-Lyn-Service-Sig-V3` is HTTP `401`.
2. An **app node** (not service-only) accepts V3, or V2 when no V3 header is sent (so older callers still work).
3. The body-only V1 header is **ignored** everywhere: it has no timestamp, so a captured copy could be replayed forever.
4. Timestamps skewed more than **5 minutes (300 seconds)** from server UTC time are rejected.
5. The HMAC is compared in constant time (`CryptographicOperations.FixedTimeEquals`).
6. Each verified signature goes into a bounded 100,000-entry replay cache, so replaying the exact same captured HTTP request a second time is rejected with HTTP `401`. The entries are per process unless `LynCache` uses `FileStore` or `RedisStore`: **if you run several replicas of a service, configure a shared store**, or a captured call could be replayed once at each replica.

Two more safety rules apply to every forwarded call:
- **No redirects**: the service client never follows an HTTP redirect (a signed request must not be carried to another server), and it gives up connecting after 10 seconds.
- **Your own rate limit first**: if the function has `[RateLimit]`, the calling node checks it *before* forwarding the call, so a split service can't be used to get around it.

### Upgrading a Fleet from V2 to V3 (Upgrade Callers First)

Nodes running a Lyn C# build older than the `v0.1.0` tag (before the security hardening) send only V2 + V1. An upgraded **service-only** node refuses those calls (`401 Invalid or replayed service signature`). Roll out in this order:

1. Upgrade the **callers** (the main app and any node that calls `LynService.Call`). They now send V3 and V2, which old *and* new service nodes accept.
2. Then upgrade the **service-only workers** (or upgrade both at the same time).

App nodes that are not service-only keep accepting V2, so they can be upgraded in any order.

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
Check four things: (1) both gateway and worker share the exact same `LYN_SERVICE_SECRET`, (2) server clocks are synced via NTP within 300 seconds, (3) a proxy is not rewriting or re-serializing the raw JSON body (or changing the path) before it reaches the worker, and (4) the caller is upgraded too: a build older than the `v0.1.0` tag sends only V2, which a service-only worker no longer accepts (see [Upgrading a Fleet](#upgrading-a-fleet-from-v2-to-v3-upgrade-callers-first)).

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
