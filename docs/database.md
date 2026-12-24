# Database, Migrations & ActiveRecord ORM (`LynDb`)

**What You'll Learn:** How to connect to SQLite (zero NuGet packages) or any ADO.NET database (PostgreSQL, SQL Server, MySQL), how to write SQL-injection-proof queries with `LynDb.Query`, how transactions and migrations protect your data, how the fail-closed ActiveRecord `LynDb.Model` ORM prevents mass-assignment bugs and N+1 queries, and how queries automatically wire into realtime `live()` channels.

---

## Plain-English Database Glossary

| Concept | Plain-English Explanation |
| --- | --- |
| **SQL Injection** | An attack where user input like `"' OR 1=1 --"` is concatenated directly into SQL text. `LynDb` prevents this by quoting every identifier through `QuoteIdent` and parameterizing every value. |
| **Migration** | A versioned, repeatable script (`Up` / `Down`) that creates or changes tables and records which versions have already run in `lyn_migrations`. |
| **ORM (Object-Relational Mapping)** | A layer (`LynDb.Model`) that wraps a table with higher-level rules: fillable columns, hidden secret columns, automatic type casting, soft deletes, and relationships. |
| **Mass Assignment** | A classic bug where passing raw user JSON directly to `Create(body)` lets an attacker set `is_admin = true`. `LynDb.Model` is **fail-closed**: it throws an error until you declare `.Fillable(...)` or `.Guarded(...)`. |
| **N+1 Query Problem** | Loading 50 users (1 query) and then running 1 query per user to load their posts (50 extra queries = 51 total). Eager loading (`Users.All("posts")`) batches that into **2 queries total**. |

---

## 1. Connecting & Multiple Connections

### Built-In SQLite3 (Zero NuGet Dependencies)

```csharp
using Lyn.Db;

// Connect immediately (enables WAL journal mode for smoother concurrent reads/writes)
LynDb.Connect("storage/app.sqlite", name: "default", wal: true);

// Or register lazily (opens only when the first query runs)
LynDb.Register(
    () => new LynDb.Conn("storage/analytics.sqlite", wal: true, ado: null),
    name: "analytics"
);

// The same for another database: the dialect tells Lyn Studio what it is before it is opened
LynDb.Register(() => new LynDb.Conn(":ado:", false, OpenReports(), LynDb.SqlDialect.Postgres), "reports", LynDb.SqlDialect.Postgres);
```

```csharp
var conn = LynDb.Connection();
conn.QueryRows("SELECT * FROM notes WHERE title = ? AND note <> 'why?'", new object?[] { "it's \\ fine" });
// sent to sqlite3 as:  .parameter set ?1 "CAST(X'697427...' AS TEXT)"
//                      SELECT * FROM notes WHERE title = ?1 AND note <> 'why?'
```

Both drivers bind values: on the `sqlite3` CLI each one goes into the shell's parameter table as hex, so no value is ever part of the SQL text. A `?` inside a string literal, a quoted name or a comment is text, not a placeholder.

### Pluggable ADO.NET (`DbConnection`) for Production Databases

Pass any standard .NET `DbConnection` — `Microsoft.Data.Sqlite`, `Npgsql` (PostgreSQL), `Microsoft.Data.SqlClient` (SQL Server), or `MySqlConnector` (MySQL/MariaDB):

```csharp
using Lyn.Db;
// Example with Npgsql or Microsoft.Data.SqlClient:
// var pg = new NpgsqlConnection(LynEnv.Require("DATABASE_URL"));
// LynDb.ConnectAdo(pg, name: "default");
```

```csharp
LynDb.ConnectAdo(new MySqlConnection(cs));                                  // dialect from the type: MySql
LynDb.ConnectAdo(conn, dialect: LynDb.SqlDialect.Postgres);                 // or named
```

| Dialect | Identifiers | `t.Id()` | `Insert` id | `Upsert` | `Limit`/`Offset` |
| --- | --- | --- | --- | --- | --- |
| `Sqlite` | `"name"` | `INTEGER PRIMARY KEY AUTOINCREMENT` | `last_insert_rowid()` | `ON CONFLICT` | `LIMIT`/`OFFSET` |
| `Postgres` | `"name"` | `BIGSERIAL PRIMARY KEY` | `RETURNING "id"` | `ON CONFLICT` | `LIMIT`/`OFFSET` |
| `MySql` | `` `name` `` | `BIGINT AUTO_INCREMENT PRIMARY KEY` | `LAST_INSERT_ID()` | `ON DUPLICATE KEY UPDATE` | `LIMIT`/`OFFSET` |
| `SqlServer` | `"name"` | `BIGINT IDENTITY(1,1) PRIMARY KEY` | `SCOPE_IDENTITY()` | not supported | `OFFSET`/`FETCH` |

The query builder, schema builder, `Migrator`, RBAC tables and `HasTable`/`Columns` (through `information_schema`) follow the dialect. The test suite checks the SQL against a fake connection, not against live servers.

Inside `.lyncs` files, `db("tasks")` is a built-in shortcut for `LynDb.Table("tasks")`. To query a secondary connection, pass `connName`: `LynDb.Table("events", connName: "analytics")`. A name that isn't connected throws; the default connection never stands in for it. Lyn Studio's **Database** tab shows the tables of each connection.

All requests share the connection you pass in, and a `DbConnection` can only do one thing at a time, so Lyn runs statements on it one after another. A `Transaction(...)` keeps the connection until it ends: other requests wait for it (up to 30 seconds, then `TimeoutException`), and their writes are never part of it. Use the connection only through `LynDb`, not from your own code at the same time.

---

## 2. SQL-Injection-Hardened `Query` Builder

Every table name and column name passes through `LynDb.QuoteIdent()` (which only accepts `^[A-Za-z_][A-Za-z0-9_]{0,127}$` and throws `ArgumentException` on quotes, spaces, semicolons, or dots). Every operator is checked against an explicit allowlist (`=`, `!=`, `<>`, `<`, `<=`, `>`, `>=`, `LIKE`, `NOT LIKE`, `IN`, `NOT IN`, `IS`, `IS NOT`), and every value is safely parameterized/escaped.

```csharp
// SELECT with filters, ordering, and pagination
var openTasks = LynDb.Table("tasks")
    .Select("id", "title", "status", "assignee_id")
    .Where("status", "todo")
    .WhereNotNull("assignee_id")
    .OrderBy("id", "DESC")
    .Limit(20)
    .Offset(0)
    .Get();

// Single row, Find by ID, Count, Exists
var task = LynDb.Table("tasks").Find(42);
var first = LynDb.Table("tasks").Where("status", "doing").First();
long doneCount = LynDb.Table("tasks").Where("status", "done").Count();
bool anyOpen = LynDb.Table("tasks").Where("status", "todo").Exists();

// Paginated response: { items, total, page, perPage, lastPage }
var pageData = LynDb.Table("tasks")
    .OrderBy("id", "DESC")
    .Paginate(page: 1, perPage: 15);

// JOIN & WHERE IN (pass plain column names — Lyn prefixes table names automatically!)
var joined = LynDb.Table("tasks")
    .Join("users", leftCol: "user_id", rightCol: "id", kind: "LEFT")
    .WhereIn("status", new object?[] { "todo", "doing" })
    .Get();

// INSERT (returns new row ID), UPDATE, DELETE
long newId = LynDb.Table("tasks").Insert(new Dictionary<string, object?> {
    ["title"] = "Ship Lyn C# docs",
    ["status"] = "todo",
    ["user_id"] = 1
});

LynDb.Table("tasks")
    .Where("id", newId)
    .Update(new Dictionary<string, object?> { ["status"] = "done" });

LynDb.Table("tasks").Where("id", newId).Delete();
```

`Update` and `Delete` change every row that the conditions match. After `Limit`, `Offset`, `Join`, `GroupBy` or `Having` they throw and change nothing: read the ids first, then `WhereIn("id", ids)`.

```csharp
List<object?> titles = LynDb.Table("tasks").OrderBy("id").Pluck("title");
object? spent = LynDb.Table("orders").Where("customer_id", 7).Sum("total");      // Avg, Min, Max too
var perCustomer = LynDb.Table("orders")
    .Select("customer_id", "COUNT(*) AS n", "SUM(total) AS spent")
    .GroupBy("customer_id").Having("COUNT(*)", ">", 1).Get();
LynDb.Table("stock").Upsert(rows, uniqueBy: new[] { "sku" }, update: new[] { "qty" });
```

`Count`, `Exists` and the total of `Paginate` count the rows that `Get` would give, without `Limit` and `Offset`: after `Join` the joined rows, after `GroupBy` or `Having` the groups. `Sum`, `Avg`, `Min` and `Max` include joined rows as well; after `GroupBy` or `Having` they throw, because there is one value per group: `Select("SUM(total) AS spent")` reads them, as above.

`Select` takes a column, `col AS alias`, or `COUNT|SUM|AVG|MIN|MAX(col or *) AS alias`, nothing else; `Upsert` needs a unique index on the `uniqueBy` columns.

### Automatic `LiveHub` Tracking & Notifications

`LynDb.Query` integrates seamlessly with [Realtime `live()` Subscriptions](live.md):
- **On reads (`Get`, `First`, `Find`, `Count`)** inside 1-argument `live(listTasks())`, `LynDb` automatically calls `LiveHub.TrackTable("tasks")` (and `LiveHub.TrackRow("tasks", 42)` for `Where("id", 42)`), subscribing the browser to `"table:tasks"` (and `"table:tasks:42"`).
- **On writes (`Insert`, `Update`, `Delete`)**, `LynDb` automatically notifies `LiveHub.Global.Notify("table:tasks", ...)` (and `"table:tasks:42"` when targeting an `id`), refreshing subscribed browsers automatically!
- **Inside a transaction**, those notifications wait until the outermost `COMMIT` and are dropped on `ROLLBACK`, so browsers never refresh to see a row that was rolled back (see section 3).

---

## 3. Transactions & Nested Savepoints

Wrap multi-step writes in `LynDb.Transaction(...)` so either every statement succeeds together or everything rolls back if an exception is thrown:

```csharp
long orderId = LynDb.Transaction(conn => {
    long id = conn.Table("orders").Insert(new Dictionary<string, object?> {
        ["customer_id"] = 7,
        ["total_cents"] = 4900
    });
    conn.Table("audit_logs").Insert(new Dictionary<string, object?> {
        ["action"] = "order.created",
        ["order_id"] = id
    });
    return id;
}, immediate: true);
```

What happens, step by step:
- **Same rules on both drivers**: the built-in `sqlite3` CLI driver and ADO.NET behave the same way. On the CLI driver, one `sqlite3` process stays open for the whole transaction, so it really is one transaction: if the second insert throws, the first one is undone too.
- **Nested calls use savepoints**: a `Transaction(...)` inside another one becomes `SAVEPOINT` / `RELEASE SAVEPOINT` / `ROLLBACK TO SAVEPOINT`. An exception inside the inner call undoes only the inner work (if you catch it); an exception that escapes the outer call undoes everything.
- **Live updates wait for `COMMIT`**: table notifications from `Insert`/`Update`/`Delete` and `Model` writes inside the transaction are sent once, after the outermost `COMMIT`, and dropped on `ROLLBACK`.
- **Raw SQL joins in**: `conn.Execute("BEGIN")` ... `conn.Execute("COMMIT")` is tracked the same way (notifications wait for your `COMMIT`). Prefer `Transaction(...)`, which can't forget the rollback.
- **Check if you're inside one**: `LynDb.InTransaction()` (or `conn.InTransaction`) is `true` while a transaction is open in the current request.
- `.LockForUpdate()` appends `FOR UPDATE` inside a transaction (on databases that support it).

```csharp
try {
    LynDb.Transaction(conn => {
        conn.Table("orders").Insert(new Dictionary<string, object?> { ["customer_id"] = 7, ["total_cents"] = 4900 });
        throw new InvalidOperationException("payment failed");
    });
} catch (InvalidOperationException) {
    // The order insert was rolled back, and no "table:orders" live update was sent
}
```

```csharp
LynDb.Transaction(conn => {
    long id = conn.Table("orders").Insert(order);
    conn.AfterCommit(() => LynMail.Queue(email, "Order received", text: $"#{id}"));   // or LynDb.AfterCommit(...)
});
```

`AfterCommit` runs once the outermost `COMMIT` is done, never after a rollback (or a rolled-back savepoint), and at once outside a transaction.

> **Keep transactions short.** While a transaction is open on SQLite, other writers wait (up to 5 seconds on the CLI driver, then fail). Don't call slow web APIs or send emails inside one: do that after it returns.

---

## 4. Schema Builder & `Migrator`

Define database schemas in readable C# without hand-writing dialect boilerplate:

```csharp
using Lyn.Db;

LynDb.Schema.Create("users", t => {
    t.Id();                                        // id INTEGER PRIMARY KEY AUTOINCREMENT
    t.String("name", length: 120);                 // VARCHAR(120) NOT NULL
    t.String("email", length: 190);
    t.String("password_hash");
    t.Text("bio", nullable: true);                 // TEXT
    t.Integer("login_count", defaultVal: 0);
    t.Float("rating", defaultVal: 5.0);
    t.Boolean("is_admin", defaultVal: false);
    t.Timestamps();                                // created_at TEXT, updated_at TEXT
    t.SoftDeletes();                               // deleted_at TEXT
    t.Unique("email");
});
```

Track incremental schema changes safely with `LynDb.Migrator` (persists applied versions in the `lyn_migrations` table):

```csharp
var migrator = new LynDb.Migrator()
    .Add("001_create_users",
        up: conn => LynDb.Schema.Create("users", t => {
            t.Id();
            t.String("name");
            t.String("email");
            t.String("password_hash");
            t.Text("meta", nullable: true);
            t.Timestamps();
            t.SoftDeletes();
            t.Unique("email");
        }),
        down: conn => LynDb.Schema.DropIfExists("users"))
    .Add("002_create_posts",
        up: conn => LynDb.Schema.Create("posts", t => {
            t.Id();
            t.Integer("user_id");
            t.String("title");
            t.Text("body");
            t.Timestamps();
            t.SoftDeletes();
        }),
        down: conn => LynDb.Schema.DropIfExists("posts"));

List<string> ran = migrator.Up();        // Runs only pending migrations
var status = migrator.Status();          // [{ name, status: "applied" or "pending" }]
List<string> rolled = migrator.Down(1);  // Rolls back the last 1 migration
```

Or let `lyncs migrate` find them: any `LynDb.IMigration` class in `database/migrations/` or `app/` (`lyncs make:migration create_posts_table` writes one).

```csharp
public sealed class M20261218093000_create_posts : LynDb.IMigration
{
    public void Up(LynDb.Conn db) => LynDb.Schema.Create(db, "posts", t => t.Id().String("title").Timestamps());
    public void Down(LynDb.Conn db) => LynDb.Schema.DropIfExists(db, "posts");
}
```

---

## 5. ActiveRecord ORM (`LynDb.Model`)

`LynDb.Model` gives you declarative mass-assignment protection, hidden columns, type casts, soft deletes, live channel broadcasting, and N+1-free eager loading.

```csharp
using Lyn.Auth;
using Lyn.Db;
using Lyn.Json;

var Users = new LynDb.Model("users")
    .Fillable("name", "email", "password_hash", "meta") // Fail-closed allowlist!
    .Hidden("password_hash")                            // Never returned in queries
    .Cast("meta", "json")                               // Supported: int, bool, double, float, json
    .SoftDeletes();                                     // Queries ignore rows where deleted_at IS NOT NULL

var Posts = new LynDb.Model("posts")
    .Fillable("user_id", "title", "body")
    .LiveChannel("posts")                               // Auto-notifies LiveHub on Create/Update/Delete
    .SoftDeletes()
    .BelongsTo("author", Users, foreignKey: "user_id");

Users.HasMany("posts", Posts, foreignKey: "user_id");

// Create (unknown keys like "is_admin" are silently stripped!)
var alice = Users.Create(new Dictionary<string, object?> {
    ["name"] = "Alice",
    ["email"] = "alice@example.com",
    ["password_hash"] = LynAuth.HashPassword("correct-horse-battery-staple"),
    ["meta"] = LynJson.Stringify(new Dictionary<string, object?> { ["plan"] = "pro" }),
    ["is_admin"] = 1 // Stripped automatically because "is_admin" is not in Fillable!
});
// alice["password_hash"] is NOT present (stripped by Hidden)
// alice["meta"] is automatically parsed back into a Dictionary (Cast "json")

Posts.Create(new Dictionary<string, object?> {
    ["user_id"] = alice["id"],
    ["title"] = "Hello Lyn C#",
    ["body"] = "Zero external NuGet packages."
});

// N+1-free batched eager loading (2 queries total regardless of row count!)
var usersWithPosts = Users.All("posts");
var postWithAuthor = Posts.FindOrFail(1, "author"); // Throws HttpError 404 if missing

// Soft delete sets deleted_at timestamp instead of physically removing the row
Users.Delete(alice["id"]!);
```

### `LynDb.Model` API Reference

| Method | Behavior |
| --- | --- |
| `.Fillable(params string[] cols)` | Allowlist of columns permitted in `Create()` and `Update()` (names compared ignoring case, spaces and quotes) |
| `.Guarded(params string[] cols)` | Denylist of columns blocked in `Create()` and `Update()` (mutually exclusive with `Fillable`; `Guarded("is_admin")` also blocks `IS_ADMIN`, because SQLite column names ignore case) |
| `.Hidden(params string[] cols)` | Strips sensitive columns (like `password_hash`) from all hydrated query results |
| `.Cast(col, type)` | Casts column on read (`"int"`, `"bool"`, `"double"`, `"float"`, `"json"`) |
| `.SoftDeletes(true)` | Filters out rows with `deleted_at IS NOT NULL`; `Delete(id)` stamps `deleted_at` |
| `.LiveChannel(channel)` | Broadcasts `LiveHub.Global.Notify(channel, ...)` on `Create`, `Update`, `Delete` (after `COMMIT` when inside a transaction) |
| `.HasMany(name, target, fk, localKey = "id")` | Declares 1-to-many eager-loadable relationship |
| `.HasOne(name, target, fk, localKey = "id")` | Declares 1-to-1 eager-loadable relationship |
| `.BelongsTo(name, target, fk, ownerKey = "id")` | Declares inverse foreign-key relationship |
| `.All(params string[] withRelations)` | Fetches all rows and batch-loads named relations |
| `.Find(id, params string[] withRelations)` | Fetches one row by `PrimaryKey` or `null` |
| `.FindOrFail(id, params string[] withRelations)` | Like `Find`, or throws `LynErrors.HttpError(..., 404)` |
| `.Create(data)` / `.Update(id, data)` / `.Delete(id)` | Mass-assignment-filtered writes with optional `LiveChannel` notification |
| `.Dirty(original, current)` / `.IsDirty(original, current, column?)` | The columns that changed between a row read earlier and your copy |
| `.Save(original, current)` | Writes only those columns (`0` and no query when nothing changed) |

```csharp
var before = Tasks.FindOrFail(id);
var task = new Dictionary<string, object?>(before) { ["title"] = "Renamed" };
Tasks.Dirty(before, task);   // { "title": "Renamed" }
Tasks.Save(before, task);    // UPDATE "tasks" SET "title" = ? WHERE "id" = ?
```

---

## Common Mistakes & Troubleshooting

**`Model 'tasks' is closed for mass assignment; call .Fillable(...) or .Guarded(...) first.`**
`LynDb.Model` is intentionally fail-closed. Chain `.Fillable("title", "status")` on your model definition before calling `.Create(...)` or `.Update(...)`.

**`NUL byte in an SQL text value`**
On the built-in `sqlite3` CLI driver, a string you tried to save contains the invisible `\0` character. The value would be stored, but `sqlite3` prints text only up to that point, so it would read back cut short: Lyn refuses it. Strip it first (`value.Replace("\0", "")`), store it as `byte[]`, or use `LynDb.ConnectAdo(...)`.

**`Invalid SQL identifier: tasks.user_id` when calling `.Join(...)` or `.Where(...)`**
`QuoteIdent` rejects dots so untrusted input cannot inject table qualifiers. Pass plain column names: `.Join("users", "user_id", "id", kind: "LEFT")` (Lyn qualifies both sides automatically: `"tasks"."user_id" = "users"."id"`).

**Data disappears when using `LynDb.Connect(":memory:")` in SQLite CLI mode**
Outside a transaction, the zero-dependency `sqlite3` CLI driver spawns `sqlite3` per statement, so `":memory:"` resets between statements. Always pass a real file path like `"storage/app.sqlite"` (or a temp file in tests) when using the CLI driver, or pass an in-memory `Microsoft.Data.Sqlite` `SqliteConnection` to `LynDb.ConnectAdo(...)`.

**`Cast("meta", "json")` returned a string instead of a dictionary**
Make sure the JSON stored in the column is valid JSON text created via `LynJson.Stringify(...)` when inserting.

**`sqlite3 CLI not found in PATH`**
On Windows (or minimal Linux containers), either install the `sqlite3` CLI binary onto `PATH` or connect any ADO.NET provider (`Microsoft.Data.Sqlite`, `Npgsql`, `Microsoft.Data.SqlClient`) via `LynDb.ConnectAdo(...)`.

---

## Practice Exercise (Try It Yourself)

1. Create a `books` table with `LynDb.Schema.Create` containing `id`, `title`, `author`, `pages`, `published` (boolean), and `timestamps`.
2. Wrap it in a `LynDb.Model("books").Fillable("title", "author", "pages", "published").Cast("published", "bool")`.
3. Insert 3 books, paginate them with `LynDb.Table("books").OrderBy("pages", "DESC").Paginate(1, 2)`, and verify that attempting to pass `"id": 999` in `Create(...)` is safely ignored by `.Fillable(...)`.

---

## Next Steps

- [Realtime `live()` Subscriptions](live.md) — watch `LynDb` queries push live updates to connected browsers.
- [Caching (`LynCache`)](cache.md) — cache expensive aggregate queries with `LynCache.Remember`.
- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — persist RBAC roles and groups automatically in `LynDb`.
