# Editor Setup & LSP (`lyncs lsp`)

Lyn C# ships a built-in **Language Server Protocol (LSP 3.17)** server (`./bin/lyncs lsp`) providing real-time diagnostics, completions, hover docs, document symbols, and go-to-definition for `.lyncs` files.

---

## VS Code / Cursor / Antigravity

Install the unified **Lyn (Multi-Language JSX)** VS Code extension (`phpeir/editors/vscode`, v0.8.0+) for first-class `.lyncs` support out of the box:

- Dedicated **C# + JSX TextMate grammar** (`[Route]`, `[Admin]`, `[Permission]`, `$"..."` interpolated strings, generic types `List<Dict>`, `LynNode`, JSX tags, `on*` events, and `permission="..."`)
- Custom **`.lyncs` light & dark SVG file icons** and idiomatic C# snippets (`cscomp`, `csscomp`, `csstate`, `cslive`, `cscall`, `csroute`, `csadmin`, `csperm`, `csservice`)
- Automatic **LSP 3.17 stdio attachment** to `lyncs lsp` (override path with `lyn.cs.binPath` in settings if `lyncs` is not on `PATH` or in your workspace)
- Auto-closing JSX tags and one-click `Lyn: Start Dev Server`, `Lyn: Check Project`, `Lyn: Open Lyn Studio`, and `Lyn: Open Admin Console` commands

If you don't install the extension yet, you can fall back to basic C# highlighting via `.vscode/settings.json`:

```json
{
  "files.associations": {
    "*.lyncs": "csharp"
  }
}
```

---

## Neovim (`nvim-lspconfig`)

```lua
vim.filetype.add({ extension = { lyncs = 'lyncs' } })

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

## Helix (`~/.config/helix/languages.toml`)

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

## Zed (`~/.config/zed/settings.json`)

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

## JetBrains Rider

1. Open **Settings → Editor → File Types → C#** and add `*.lyncs` to registered file patterns for full syntax highlighting and bracket matching.
2. Run `./bin/lyncs check --format json` as an External Tool or File Watcher for instant Roslyn diagnostics mapped to `.lyncs` line numbers.
