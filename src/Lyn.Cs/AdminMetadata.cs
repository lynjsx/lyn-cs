using System.Collections.Concurrent;
using Lyn.Http;

namespace Lyn;

public sealed class AdminMeta
{
    public string Group { get; set; } = "General";
    public string Type { get; set; } = AdminType.Action;
    public string? Title { get; set; }
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "";
    public int Order { get; set; } = 100;
    public int? GroupOrder { get; set; }
    public string? Ability { get; set; }
    public Dictionary<string, Dictionary<string, object?>> Fields { get; set; } = new(StringComparer.Ordinal);
    public List<string> Columns { get; set; } = new();
    public string? Confirm { get; set; }
    public bool Danger { get; set; }
    public bool? AutoLoad { get; set; }
    public string? SubmitLabel { get; set; }
    public bool Hidden { get; set; }

    public static bool DefaultAutoLoad(string type) =>
        type is AdminType.Table or AdminType.Stats or AdminType.Chart or AdminType.Log or AdminType.Detail or AdminType.Custom;
}

public static class AdminGroups
{
    public sealed record GroupMeta(string Name, string Icon, int Order, string Description);

    private static readonly ConcurrentDictionary<string, GroupMeta> GroupsMap = new(StringComparer.OrdinalIgnoreCase);

    public static void Group(string name, string icon = "", int order = 100, string description = "")
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        string clean = name.Trim();
        GroupsMap[clean] = new GroupMeta(clean, icon ?? "", order, description ?? "");
    }

    public static Dictionary<string, GroupMeta> Groups() =>
        new(GroupsMap, StringComparer.OrdinalIgnoreCase);

    public static void Reset() => GroupsMap.Clear();
}

public static class AdminRegistry
{
    public sealed record ParamSpec(
        string Name,
        string CsType = "string",
        bool Required = true,
        bool Nullable = false,
        object? DefaultValue = null);

    public sealed class RegisteredItem
    {
        public string Id { get; }
        public AdminMeta Meta { get; }
        public List<ParamSpec> Params { get; }
        public Func<Dictionary<string, object?>, LynRequest, object?> Handler { get; }
        public string Source { get; }

        public RegisteredItem(
            string id,
            AdminMeta meta,
            List<ParamSpec> parameters,
            Func<Dictionary<string, object?>, LynRequest, object?> handler,
            string source = "AdminRegistry")
        {
            Id = id;
            Meta = meta;
            Params = parameters;
            Handler = handler;
            Source = source;
        }
    }

    private static readonly ConcurrentDictionary<string, RegisteredItem> Items = new(StringComparer.Ordinal);

    public static void Register(RegisteredItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Id))
            throw new ArgumentException("Admin item id cannot be empty");
        Items[item.Id.Trim()] = item;
    }

    public static void Register(
        string id,
        string group,
        string type,
        string title,
        Func<Dictionary<string, object?>, LynRequest, object?> handler,
        List<ParamSpec>? parameters = null,
        string? description = null,
        string? ability = null,
        List<string>? columns = null,
        string? confirm = null,
        bool danger = false,
        int order = 100)
    {
        var meta = new AdminMeta
        {
            Group = group,
            Type = type,
            Title = title,
            Description = description ?? "",
            Ability = ability,
            Columns = columns ?? new List<string>(),
            Confirm = confirm,
            Danger = danger,
            Order = order
        };
        Register(new RegisteredItem(id, meta, parameters ?? new List<ParamSpec>(), handler));
    }

    public static Dictionary<string, RegisteredItem> Registered() => new(Items, StringComparer.Ordinal);

    public static void Reset() => Items.Clear();
}
