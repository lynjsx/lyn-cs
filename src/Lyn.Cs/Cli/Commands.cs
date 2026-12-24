namespace Lyn.Cli;

/// <summary>The commands of <c>lyncs</c> with the options each takes. Anything else is refused before a command does something.</summary>
internal static class Commands
{
    /// <summary>One command: how it is written, how many words it takes at most, and its options ("--port=" takes a value).</summary>
    internal sealed record Command(string Name, string Usage, int Words, params string[] Options)
    {
        internal string Listed => string.Join(", ", Options.Where(o => o != "--studio=").Select(o => o.TrimEnd('=')));
    }

    /// <summary>Other names that go on working.</summary>
    private static readonly Dictionary<string, string> Also = new(StringComparer.Ordinal)
    {
        ["dev"] = "serve", ["routes"] = "list", ["make"] = "make:component",
        ["-h"] = "help", ["--help"] = "help", ["-v"] = "version", ["--version"] = "version"
    };

    internal static readonly IReadOnlyList<Command> All = new Command[]
    {
        new("new", "lyncs new <dir> [--minimal | --api | --saas] [--ext=lyncs|lcs]", 1, "--minimal", "--api", "--saas", "--ext="),
        new("serve", "lyncs serve [dir] [--port=8080] [--host=127.0.0.1] [--prod] [--admin] [--worker] [--service] [--split[=billing,reports=http://host:port]] [--replicas=N] [--split-port=9001]", 1,
            "--dir=", "--port=", "--host=", "--prod", "--admin", "--worker", "--service", "--split", "--replicas=", "--split-port="),
        new("check", "lyncs check [dir] [--format=text|json|github]", 1, "--format="),
        new("build", "lyncs build [dir]", 1),
        new("clear", "lyncs clear [dir]", 1),
        new("migrate", "lyncs migrate [dir]", 1),
        new("migrate:rollback", "lyncs migrate:rollback [dir] [--step=N]", 1, "--step=", "--steps="),
        new("migrate:status", "lyncs migrate:status [dir]", 1),
        new("make:page", "lyncs make:page <path> [dir] [--force]   (about, users/[id], blog/[...slug])", 2, "--force"),
        new("make:component", "lyncs make:component <Name> [dir] [--force]", 2, "--force"),
        new("make:migration", "lyncs make:migration <name> [dir]   (create_notes writes a Schema.Create, add_done_to_notes an ALTER TABLE)", 2),
        new("make:crud", "lyncs make:crud <name> [dir] [--fields=title:string,price:float,note:text:nullable] [--virtual] [--auth | --public] [--force]", 99,
            "--fields=", "--virtual", "--auth", "--public", "--force"),
        new("make:model", "lyncs make:model <Name> [dir] [--fields=title:string,done:bool] [--migration] [--force]", 2, "--fields=", "--migration", "--force"),
        new("make:job", "lyncs make:job <Name> [dir] [--force]", 2, "--force"),
        new("ui:list", "lyncs ui:list", 0),
        new("ui:add", "lyncs ui:add <Component>|--all [dir] [--force]   |   lyncs ui:add <owner/repo>:<path/Name.lyncs> [dir] [--branch=main] [--force]", 2, "--all", "--branch=", "--force"),
        new("ui:export", "lyncs ui:export <Component|file.lyncs> [dir] [--out=path.lyn-ui.json] [--name=..] [--version=..] [--author=..] [--description=..] [--tags=a,b]", 2,
            "--out=", "--name=", "--version=", "--author=", "--description=", "--tags="),
        new("ui:install", "lyncs ui:install <bundle.json> [dir] [--force]", 2, "--force"),
        new("schedule:list", "lyncs schedule:list [dir]", 1),
        new("schedule:run", "lyncs schedule:run [dir]", 1, "--studio="),
        new("schedule:work", "lyncs schedule:work [dir] [--once]", 1, "--once"),
        new("queue:work", "lyncs queue:work [dir] [--stop-when-empty | --once] [--sleep=ms] [--max-jobs=N] [--lease=s]", 1, "--stop-when-empty", "--once", "--sleep=", "--max-jobs=", "--lease="),
        new("queue:status", "lyncs queue:status [dir]", 1),
        new("queue:failed", "lyncs queue:failed [dir]", 1),
        new("queue:retry", "lyncs queue:retry <job-id|all> [dir] [--force]", 2, "--force"),
        new("list", "lyncs list [dir] [--json]", 1, "--json"),
        new("compile", "lyncs compile <file.lyncs> [--js]", 1, "--js"),
        new("cache", "lyncs cache [dir]", 1),
        new("split:plan", "lyncs split:plan [dir]", 1),
        new("lsp", "lyncs lsp", 0, "--stdio"),
        new("version", "lyncs version", 0),
        new("help", "lyncs help", 1)
    };

    /// <summary>The command with this name, an old one included; null when there is none.</summary>
    internal static Command? Find(string name) => All.FirstOrDefault(c => c.Name == Also.GetValueOrDefault(name, name));

    internal static string Unknown(string name) =>
        $"Unknown command: {Http.LynResponse.LogSafe(name, 60)}. There are {string.Join(", ", All.Select(c => c.Name))} (see lyncs help)";

    /// <summary>One line that says which word the command doesn't take; null when it takes them all.</summary>
    internal static string? Problem(Command c, string[] args)
    {
        int words = 0;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i], shown = Http.LynResponse.LogSafe(a, 60);
            if (!a.StartsWith('-') || a == "-")
            {
                if (++words > c.Words) return $"{c.Name} doesn't take \"{shown}\". Usage: {c.Usage}";
                continue;
            }
            int eq = a.IndexOf('=');
            string name = eq < 0 ? a : a[..eq];
            bool valued = c.Options.Contains(name + "="), optional = name == "--split" && c.Options.Contains(name);
            if (!valued && !(c.Options.Contains(name) && (eq < 0 || optional)))
                return $"Unknown option {shown} for lyncs {c.Name}: {(c.Options.Length == 0 ? "it takes none" : "there are " + c.Listed)} (see lyncs help)";
            if (valued && eq < 0 && ++i >= args.Length) return $"{name} needs a value, as in {name}=... Usage: {c.Usage}";
            if (optional && eq < 0 && i + 1 < args.Length && IsServices(args[i + 1])) i++;
        }
        return null;
    }

    /// <summary>Whether the word after --split names services, and not the app's folder.</summary>
    internal static bool IsServices(string word) => !word.StartsWith('-') && (word.Contains('=') || !Directory.Exists(word));

    /// <summary>Every "--port 8080" as "--port=8080".</summary>
    internal static string[] Joined(Command c, string[] args)
    {
        var all = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            bool next = args[i].StartsWith('-') && !args[i].Contains('=') && (c.Options.Contains(args[i] + "=")
                || args[i] == "--split" && i + 1 < args.Length && IsServices(args[i + 1]));
            all.Add(next ? args[i] + "=" + args[++i] : args[i]);
        }
        return all.ToArray();
    }
}
