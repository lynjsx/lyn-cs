# Editor Setup & LSP (`lyncs lsp`)

**What You'll Learn:** How to get `.lyncs` syntax highlighting, JSX auto-closing tags, snippets, live red-squiggle diagnostics, hover docs, symbol outlines, and go-to-definition in **VS Code, Cursor, Antigravity, JetBrains Rider, Neovim, Helix, and Zed** using Lyn C#'s built-in **LSP 3.17** server (`./bin/lyncs lsp`).

---

## Plain-English Mental Model: What `lyncs lsp` Does

A **Language Server (LSP)** is a tiny background process your editor launches automatically when you open a `.lyncs` file. Every time you pause typing, your editor sends the buffer over stdin/stdout to `lyncs lsp`, which runs Lyn's real `FileCompiler` and `Analyzer` and sends back:

- **Live diagnostics**: JSX tag mismatches, lowercase `onclick={...}` security errors, private RPC violations, and syntax errors highlighted on the exact line and column before you even switch to the browser.
- **Completions**: `state`, `context`, `live`, `call`, `validate`, `isAllowed`, `navigate`, `liveNotify`, `dispatch`, `jobProgress`, `zIndexNext`, `Page.*`, plus every component and server function in your current file.
- **Hover docs, Document Symbols & Go-to-Definition**: Hover over `state` or `live` to read its signature, browse all components in the Outline panel, and jump straight to definitions.

---

## Prerequisite: Build & Expose `lyncs`

Build the Release CLI once so `lyncs lsp` starts in milliseconds:

```bash
cd /path/to/lyn-cs
dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release
./bin/lyncs version
```

For editors that expect `lyncs` directly on your `PATH` (Neovim, Helix, Zed), symlink `./bin/lyncs` into a directory on your `PATH` (such as `/usr/local/bin/lyncs` or `~/.local/bin/lyncs`):

```bash
ln -sf /path/to/lyn-cs/bin/lyncs /usr/local/bin/lyncs
which lyncs
```

---

## 1. VS Code / Cursor / Antigravity

### Recommended: Unified Lyn Multi-Language JSX Extension

Install the unified **Lyn (Multi-Language JSX)** VS Code extension (`phpeir/editors/vscode`, v0.8.0+) for complete first-class `.lyncs` support out of the box:

- Dedicated **C# + JSX TextMate grammar** highlighting attributes (`[Route]`, `[Admin]`, `[Permission]`, `[Auth]`, `[RateLimit]`, `[Service]`), `$"..."` interpolated strings, generics (`List<Dict>`), `LynNode`, JSX tags, `on*` events, and `permission="..."`.
- Light and dark `.lyncs` SVG file icons.
- Built-in C# snippets: `cscomp`, `csscomp`, `csstate`, `cslive`, `cscall`, `csroute`, `csadmin`, `csperm`, `csservice`.
- Automatic **LSP 3.17 stdio attachment** to `lyncs lsp`. If `lyncs` is not on your `PATH`, point directly to your wrapper in VS Code settings:
  ```json
  {
    "lyn.cs.binPath": "/path/to/lyn-cs/bin/lyncs"
  }
  ```
- Auto-closing JSX tags and Command Palette actions (`Lyn: Start Dev Server`, `Lyn: Check Project`, `Lyn: Open Lyn Studio`, `Lyn: Open Admin Console`).

### Quick Fallback (No Extension Installed Yet)

If you want basic C# highlighting immediately before installing the extension, add this to `.vscode/settings.json`:

```json
{
  "files.associations": {
    "*.lyncs": "csharp"
  }
}
```

---

## 2. JetBrains Rider

1. Open **Settings -> Editor -> File Types -> C#** and add `*.lyncs` under **File Name Patterns** for instant C# syntax coloring and brace matching.
2. Add a Rider **External Tool** or **File Watcher** running `./bin/lyncs check --format json` (or plain text `./bin/lyncs check`) whenever a `.lyncs` file is saved so Roslyn diagnostics appear right in Rider's console with clickable `file:line:col` links.

---

## 3. Neovim (`nvim-lspconfig`)

Add this to your `init.lua`:

```lua
vim.filetype.add({
  extension = {
    lyncs = 'lyncs',
  },
})

local configs = require('lspconfig.configs')
if not configs.lyncs then
  configs.lyncs = {
    default_config = {
      cmd = { 'lyncs', 'lsp' },
      filetypes = { 'lyncs' },
      root_dir = require('lspconfig.util').root_pattern('lyn.json', '.git'),
    },
  }
end

require('lspconfig').lyncs.setup({})
```

---

## 4. Helix (`~/.config/helix/languages.toml`)

```toml
[language-server.lyncs-lsp]
command = "lyncs"
args = ["lsp"]

[[language]]
name = "lyncs"
scope = "source.cs"
file-types = ["lyncs"]
language-servers = ["lyncs-lsp"]
```

---

## 5. Zed (`~/.config/zed/settings.json`)

```json
{
  "file_types": {
    "C#": ["lyncs"]
  },
  "lsp": {
    "lyncs-lsp": {
      "binary": {
        "path": "lyncs",
        "arguments": ["lsp"]
      }
    }
  }
}
```

---

## 6. Verifying Your LSP Connection

Open any `.lyncs` file in your editor and temporarily type `<button onclick={x}>Test</button>`. Within a moment, your editor should underline the line with:

```text
<button onclick={...}> in <...> would put data into an inline script; use the camelCase event prop (onClick={...}) for a handler
```

Undo the line — the diagnostic should clear immediately.

---

## Common Mistakes & Troubleshooting

**Editor says `spawn lyncs ENOENT` or LSP never starts**
`lyncs` is not on your shell `PATH`. Either symlink `./bin/lyncs` into `/usr/local/bin/lyncs` or set the absolute path to `/path/to/lyn-cs/bin/lyncs` in your editor config (`lyn.cs.binPath` in VS Code).

**Slow first startup when opening a `.lyncs` file**
If you did not run `dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release`, `./bin/lyncs` falls back to `dotnet run`, which compiles the CLI every time your editor starts LSP. Building Release once makes `lyncs lsp` start instantaneously.

**Neovim does not attach LSP to a standalone `.lyncs` file**
`root_pattern('lyn.json', '.git')` requires either a `lyn.json` file or a `.git` folder in the project root. Make sure you scaffolded the project with `./bin/lyncs new` or created `lyn.json`.

---

## Practice Exercise (Try It Yourself)

1. Configure your editor using the section above and open `examples/taskboard/ui/pages/index.lyncs`.
2. Hover over `live`, `state`, and `validate` to inspect their inline markdown signatures, then use **Go to Definition** on `listTasks` to jump directly to the server function.

---

## Next Steps

- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — explore Studio and automated testing.
- [CLI & Scaffolding (`lyncs`)](cli.md) — run `lyncs check --format github` in CI.
- [Limits & Trade-offs](limits.md) — review current framework boundaries.
