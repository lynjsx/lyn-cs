# ASP.NET Core & Razor Integration (`AspNetCoreAdapter`)

You don't need to rewrite an existing ASP.NET Core Minimal API, MVC, or Razor Pages app to use Lyn C#. `Lyn.Integration.AspNetCoreAdapter` bridges `Microsoft.AspNetCore.Http.HttpContext` via reflection (keeping `Lyn.Cs` at **zero external NuGet dependencies**) so you can:

1. Mount `/_lyn/*` (RPC, Live SSE, runtime assets, Studio, Admin Console) on your existing ASP.NET Core pipeline.
2. Drop interactive `.lyncs` islands directly into any `.cshtml` Razor view!

---

## 1. Wiring into `Program.cs` (Minimal API / MVC / Razor Pages)

```csharp
using Lyn.Integration;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorPages();

// Load your .lyncs project once as a singleton
var lyn = AspNetCoreAdapter.FromDir(builder.Environment.ContentRootPath);
builder.Services.AddSingleton(lyn);

var app = builder.Build();

// Forward /_lyn/* (RPC, Live SSE, Assets, Admin, Studio) to LynApp
app.Use(async (httpContext, next) =>
{
    object? user = httpContext.User?.Identity?.IsAuthenticated == true
        ? new Dictionary<string, object?> { ["id"] = httpContext.User.Identity.Name }
        : null;

    bool handled = await lyn.TryHandleHttpContextAsync(
        httpContext,
        currentUser: user,
        handleOnlyLynPrefix: true // set false to also serve Lyn file-based pages & [Route] endpoints
    );
    if (!handled) await next();
});

app.MapRazorPages();
app.Run();
```

---

## 2. Embedding `.lyncs` Islands Inside Razor Views (`.cshtml`)

Inject `AspNetCoreAdapter` into your Razor Page or MVC View and create a per-request `ViewHelper`:

```html
@inject Lyn.Integration.AspNetCoreAdapter Lyn
@{
    var lynView = Lyn.NewViewHelper(currentUser: User?.Identity?.Name);
}

<h1>Order Dashboard</h1>

<!-- Render one or more reactive .lyncs islands -->
@Html.Raw(lynView.Render("TaskBoard", new Dictionary<string, object?> { ["team"] = "Core" }))

<!-- Emit deduplicated, tree-shaken runtime & component scripts once before </body> -->
@Html.Raw(lynView.Scripts())
```

For a single self-contained fragment (e.g. a Partial View), call `lynView.RenderWithScripts("Counter", props)`.

In development (`Config.Dev == true`), `ViewHelper.Render(...)` automatically checks `.lyncs` mtimes and hot-reloads changed components into a fresh collectible `AssemblyLoadContext` without restarting `dotnet run`!
