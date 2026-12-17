using System.Collections;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Lyn.Auth;
using Lyn.Db;

namespace Lyn;

/// <summary>
/// Granular RBAC &amp; Permission Objects Engine for Lyn C# (.lyncs).
///
/// Developers define Permission Objects anywhere in their app:
///   1. JSX element tag:        &lt;div permission="tasks.delete"&gt;...&lt;/div&gt;
///   2. JSX component tag:      &lt;BillingPanel permission="billing.view" /&gt;
///   3. Component/route/RPC:    [Permission("analytics.view", Label = "View Analytics", Group = "Analytics")]
///   4. Body or JSX flow:       isAllowed("tasks.create") / is_allowed("tasks.create")
///   5. Programmatic registry:  Permissions.Define("reports.export", ...)
///
/// Persists Roles, User Groups, Memberships, and Custom Permissions via 7 lyn_* SQL tables
/// when LynDb is connected, with a thread-safe in-memory fallback when no DB is attached.
/// </summary>
public static class Permissions
{
    public const string TablePermissions = "lyn_permission_objects";
    public const string TableRoles = "lyn_roles";
    public const string TableRolePermissions = "lyn_role_permissions";
    public const string TableGroups = "lyn_user_groups";
    public const string TableGroupMembers = "lyn_user_group_members";
    public const string TableGroupRoles = "lyn_group_roles";
    public const string TableUserRoles = "lyn_user_roles";

    private static readonly Regex ValidPermKeyRe = new(@"^[a-z0-9][a-z0-9._:*-]{0,188}\z", RegexOptions.Compiled);
    private static readonly Regex JsxPermAttrRe = new(@"<([A-Za-z][A-Za-z0-9_.:-]*)\b[^>]*?\bpermission\s*=\s*(?:""([^""]+)""|'([^']+)')", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CallPermRe = new(@"(?:\b(?:isAllowed|is_allowed)|Permissions\.Allowed)\s*\(\s*(?:""([^""]+)""|'([^']+)')", RegexOptions.Compiled);
    private static readonly Regex SlugBadRe = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, Dictionary<string, object?>> DefinedMap = new(StringComparer.Ordinal);
    private static volatile Func<object?, List<string>>? _resolver;
    // Per request / async flow: as one value for the process, a Grant during one request granted it to everyone
    private static readonly AsyncLocal<List<string>?> GrantedOverride = new();
    private static readonly ConcurrentDictionary<string, (List<string> Keys, long At)> Cache = new(StringComparer.Ordinal);
    // Another process may change roles in the shared database: grants read from it are used this long
    private const long CacheTtlMs = 30_000;
    private static volatile bool _tablesEnsured;

    // Thread-safe in-memory fallback store when no LynDb connection is attached
    private static readonly object MemLock = new();
    private static int _memRoleSeq;
    private static int _memGroupSeq;
    private static readonly Dictionary<string, Dictionary<string, object?>> MemPerms = new(StringComparer.Ordinal);
    private static readonly Dictionary<int, MemRole> MemRoles = new();
    private static readonly Dictionary<int, MemGroup> MemGroups = new();
    private static readonly Dictionary<string, HashSet<int>> MemUserRoles = new(StringComparer.Ordinal);

    private sealed class MemRole
    {
        public int Id { get; }
        public string Slug { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public bool IsSystem { get; }
        public HashSet<string> Perms { get; } = new(StringComparer.Ordinal);

        public MemRole(int id, string slug, string name, string description, bool isSystem)
        {
            Id = id; Slug = slug; Name = name; Description = description; IsSystem = isSystem;
        }
    }

    private sealed class MemGroup
    {
        public int Id { get; }
        public string Slug { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public HashSet<int> RoleIds { get; } = new();
        public HashSet<string> MemberIds { get; } = new(StringComparer.Ordinal);

        public MemGroup(int id, string slug, string name, string description)
        {
            Id = id; Slug = slug; Name = name; Description = description;
        }
    }

    // --- Definition, Overrides & Evaluation ---

    public static void Define(string key, string label = "", string category = "", string description = "")
    {
        string clean = NormalizeKey(key);
        if (clean.Length == 0) throw new ArgumentException("Permission key cannot be empty");
        DefinedMap[clean] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["key"] = clean,
            ["label"] = string.IsNullOrWhiteSpace(label) ? HumanizeKey(clean) : label.Trim(),
            ["category"] = string.IsNullOrWhiteSpace(category) ? CategoryOf(clean) : category.Trim(),
            ["description"] = (description ?? "").Trim()
        };
    }

    public static Dictionary<string, Dictionary<string, object?>> Defined() => new(DefinedMap, StringComparer.Ordinal);

    public static void ResolveUsing(Func<object?, List<string>>? customResolver)
    {
        _resolver = customResolver;
        ClearCache();
    }

    /// <summary>Replaces the current user's permissions for the rest of this request (or async flow); null ends it.
    /// For permissions that hold for every request, use ResolveUsing.</summary>
    public static void Grant(params string[]? permissions) =>
        GrantedOverride.Value = permissions is null ? null : NormalizeList(permissions);

    public static void Grant(IEnumerable<string>? permissions) =>
        GrantedOverride.Value = permissions is null ? null : NormalizeList(permissions);

    public static void ClearCache() => Cache.Clear();

    /// <summary>Called when LynDb connects to, registers or drops a database: cached grants and the "tables
    /// ensured" flag came from the previous one.</summary>
    public static void ResetDatabaseCaches()
    {
        Cache.Clear();
        _tablesEnsured = false;
    }

    public static void Reset()
    {
        DefinedMap.Clear();
        _resolver = null;
        GrantedOverride.Value = null;
        Cache.Clear();
        _tablesEnsured = false;
        lock (MemLock)
        {
            _memRoleSeq = 0;
            _memGroupSeq = 0;
            MemPerms.Clear();
            MemRoles.Clear();
            MemGroups.Clear();
            MemUserRoles.Clear();
        }
    }

    public static bool Allowed(string permission) => AllowedInternal(permission, null, false);
    public static bool Allowed(string permission, object? user) => AllowedInternal(permission, user, true);

    private static bool AllowedInternal(string permission, object? user, bool userSpecified)
    {
        var wanted = SplitKeys(permission);
        if (wanted.Count == 0) return false;
        var effective = userSpecified ? EffectivePermissions(user) : EffectivePermissions();
        if (effective.Count == 0) return false;
        foreach (string needle in wanted)
            foreach (string grant in effective)
                if (Matches(grant, needle)) return true;
        return false;
    }

    public static bool AllowedAll(IEnumerable<string> permissions, object? user = null)
    {
        var list = permissions.ToList();
        if (list.Count == 0) return false;
        return user is null ? list.All(Allowed) : list.All(p => Allowed(p, user));
    }

    public static List<string> EffectivePermissions()
    {
        var ov = GrantedOverride.Value;
        if (ov is not null) return new List<string>(ov);
        return EffectivePermissions(LynAuth.User());
    }

    public static List<string> EffectivePermissions(object? user)
    {
        object? target = user ?? LynAuth.User();
        var res = _resolver;
        if (res is not null) return NormalizeList(res(target));
        var ov = GrantedOverride.Value;
        if (ov is not null) return new List<string>(ov);
        if (target is null) return new List<string>();

        object? inline = ExtractField(target, "permissions");
        // Inline grants are part of the user value itself, which the id/role key doesn't capture: not cached
        string? cacheKey = inline is null ? UserCacheKey(target) : null;
        if (cacheKey is not null && Cache.TryGetValue(cacheKey, out var cached) && Environment.TickCount64 - cached.At < CacheTtlMs)
            return new List<string>(cached.Keys);

        var perms = new List<string>();
        if (inline is IEnumerable en && inline is not string)
        {
            foreach (object? p in en)
            {
                string k = NormalizeKey(p?.ToString());
                if (k.Length > 0) perms.Add(k);
            }
        }

        if (UseDb())
        {
            if (HasTables())
            {
                var roleIds = DbUserRoleIds(target);
                if (roleIds.Count > 0)
                {
                    var rows = LynDb.Table(TableRolePermissions).WhereIn("role_id", roleIds.Cast<object?>()).Get();
                    foreach (var row in rows)
                    {
                        string k = NormalizeKey(row.GetValueOrDefault("permission_key")?.ToString());
                        if (k.Length > 0) perms.Add(k);
                    }
                }
            }
        }
        else
        {
            lock (MemLock)
            {
                foreach (int rid in MemUserRoleIds(target))
                    if (MemRoles.TryGetValue(rid, out var r)) perms.AddRange(r.Perms);
            }
        }

        var result = NormalizeList(perms);
        if (cacheKey is not null)
        {
            if (Cache.Count > 10_000) Cache.Clear();
            Cache[cacheKey] = (result, Environment.TickCount64);
        }
        return new List<string>(result);
    }

    public static bool IsActive()
    {
        if (_resolver is not null || GrantedOverride.Value is not null || !DefinedMap.IsEmpty) return true;
        if (UseDb()) return HasTables();
        lock (MemLock) return MemRoles.Count > 0 || MemGroups.Count > 0 || MemPerms.Count > 0;
    }

    private static bool UseDb() => LynDb.HasConnection();

    public static bool HasTables() => UseDb() && LynDb.HasTable(TableRoles) && LynDb.HasTable(TableRolePermissions);

    public static void EnsureTables()
    {
        if (!UseDb() || (_tablesEnsured && HasTables())) return;
        var conn = LynDb.Connection();
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TablePermissions}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, perm_key VARCHAR(190) NOT NULL UNIQUE, label VARCHAR(190) NOT NULL DEFAULT '', category VARCHAR(120) NOT NULL DEFAULT 'General', description TEXT, is_custom INTEGER NOT NULL DEFAULT 1, created_at TEXT, updated_at TEXT);");
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TableRoles}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, slug VARCHAR(120) NOT NULL UNIQUE, name VARCHAR(160) NOT NULL, description TEXT, is_system INTEGER NOT NULL DEFAULT 0, created_at TEXT, updated_at TEXT);");
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TableRolePermissions}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, role_id INTEGER NOT NULL, permission_key VARCHAR(190) NOT NULL, UNIQUE(role_id, permission_key));");
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TableGroups}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, slug VARCHAR(120) NOT NULL UNIQUE, name VARCHAR(160) NOT NULL, description TEXT, created_at TEXT, updated_at TEXT);");
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TableGroupMembers}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, group_id INTEGER NOT NULL, user_id VARCHAR(120) NOT NULL, UNIQUE(group_id, user_id));");
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TableGroupRoles}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, group_id INTEGER NOT NULL, role_id INTEGER NOT NULL, UNIQUE(group_id, role_id));");
        conn.Execute($"CREATE TABLE IF NOT EXISTS \"{TableUserRoles}\" (id INTEGER PRIMARY KEY AUTOINCREMENT, user_id VARCHAR(120) NOT NULL, role_id INTEGER NOT NULL, UNIQUE(user_id, role_id));");
        _tablesEnsured = true;
    }

    // --- Custom Permissions CRUD ---

    public static Dictionary<string, object?> SaveCustomPermission(string key, string label = "", string category = "", string description = "")
    {
        string clean = NormalizeKey(key);
        if (!ValidPermKeyRe.IsMatch(clean))
            throw new ArgumentException($"Invalid permission key '{key}'");
        string lbl = string.IsNullOrWhiteSpace(label) ? HumanizeKey(clean) : label.Trim();
        string cat = string.IsNullOrWhiteSpace(category) ? CategoryOf(clean) : category.Trim();
        string desc = (description ?? "").Trim();
        string now = NowTs();

        if (UseDb())
        {
            EnsureTables();
            var existing = LynDb.Table(TablePermissions).Where("perm_key", clean).First();
            if (existing is not null)
            {
                LynDb.Table(TablePermissions).Where("perm_key", clean).Update(new Dictionary<string, object?>
                {
                    ["label"] = lbl, ["category"] = cat, ["description"] = desc, ["updated_at"] = now
                });
            }
            else
            {
                LynDb.Table(TablePermissions).Insert(new Dictionary<string, object?>
                {
                    ["perm_key"] = clean, ["label"] = lbl, ["category"] = cat, ["description"] = desc,
                    ["is_custom"] = 1, ["created_at"] = now, ["updated_at"] = now
                });
            }
        }
        else
        {
            lock (MemLock)
            {
                MemPerms[clean] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["key"] = clean, ["label"] = lbl, ["category"] = cat, ["description"] = desc, ["isCustom"] = true
                };
            }
        }
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["key"] = clean, ["label"] = lbl, ["category"] = cat, ["description"] = desc, ["isCustom"] = true
        };
    }

    public static bool DeleteCustomPermission(string key)
    {
        string clean = NormalizeKey(key);
        if (clean.Length == 0) return false;
        if (UseDb())
        {
            if (!HasTables()) return false;
            return LynDb.Table(TablePermissions).Where("perm_key", clean).Delete() > 0;
        }
        lock (MemLock) return MemPerms.Remove(clean);
    }

    // --- Roles CRUD ---

    public static Dictionary<string, object?> CreateRole(string name, string? slug = null, string description = "", IEnumerable<string>? permissions = null, bool isSystem = false)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Role name is required");
        string cleanName = name.Trim();
        string cleanSlug = string.IsNullOrWhiteSpace(slug) ? Slugify(cleanName) : Slugify(slug);
        var normPerms = NormalizeList(permissions ?? Array.Empty<string>());
        string now = NowTs();

        if (UseDb())
        {
            EnsureTables();
            long id = LynDb.Table(TableRoles).Insert(new Dictionary<string, object?>
            {
                ["slug"] = cleanSlug, ["name"] = cleanName, ["description"] = description ?? "",
                ["is_system"] = isSystem ? 1 : 0, ["created_at"] = now, ["updated_at"] = now
            });
            SetRolePermissions((int)id, normPerms);
            return GetRole((int)id)!;
        }

        lock (MemLock)
        {
            if (MemRoles.Values.Any(r => r.Slug.Equals(cleanSlug, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Role slug '{cleanSlug}' already exists");
            int id = ++_memRoleSeq;
            var r = new MemRole(id, cleanSlug, cleanName, description ?? "", isSystem);
            foreach (var p in normPerms) r.Perms.Add(p);
            MemRoles[id] = r;
            ClearCache();
            return RoleToMap(r);
        }
    }

    public static Dictionary<string, object?> UpdateRole(int id, string name, string description = "", IEnumerable<string>? permissions = null, string? slug = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Role name is required");
        string cleanName = name.Trim();
        var normPerms = permissions is not null ? NormalizeList(permissions) : null;

        if (UseDb())
        {
            EnsureTables();
            var upd = new Dictionary<string, object?> { ["name"] = cleanName, ["description"] = description ?? "", ["updated_at"] = NowTs() };
            if (!string.IsNullOrWhiteSpace(slug)) upd["slug"] = Slugify(slug);
            // Permissions written for a role id that doesn't exist yet would go to whichever role gets that id later
            if (GetRole(id) is null) throw new ArgumentException($"Role #{id} not found");
            LynDb.Table(TableRoles).Where("id", id).Update(upd);
            if (normPerms is not null) SetRolePermissions(id, normPerms);
            ClearCache();
            return GetRole(id) ?? throw new ArgumentException($"Role #{id} not found");
        }

        lock (MemLock)
        {
            if (!MemRoles.TryGetValue(id, out var r)) throw new ArgumentException($"Role #{id} not found");
            r.Name = cleanName;
            r.Description = description ?? "";
            if (!string.IsNullOrWhiteSpace(slug)) r.Slug = Slugify(slug);
            if (normPerms is not null) { r.Perms.Clear(); foreach (var p in normPerms) r.Perms.Add(p); }
            ClearCache();
            return RoleToMap(r);
        }
    }

    public static void SetRolePermissions(int roleId, IEnumerable<string> permissions)
    {
        var norm = NormalizeList(permissions);
        if (UseDb())
        {
            EnsureTables();
            LynDb.Table(TableRolePermissions).Where("role_id", roleId).Delete();
            foreach (string p in norm)
                LynDb.Table(TableRolePermissions).Insert(new Dictionary<string, object?> { ["role_id"] = roleId, ["permission_key"] = p });
        }
        else
        {
            lock (MemLock)
            {
                if (MemRoles.TryGetValue(roleId, out var r))
                {
                    r.Perms.Clear();
                    foreach (string p in norm) r.Perms.Add(p);
                }
            }
        }
        ClearCache();
    }

    public static bool DeleteRole(int id)
    {
        if (UseDb())
        {
            if (!HasTables()) return false;
            LynDb.Table(TableRolePermissions).Where("role_id", id).Delete();
            LynDb.Table(TableGroupRoles).Where("role_id", id).Delete();
            LynDb.Table(TableUserRoles).Where("role_id", id).Delete();
            bool ok = LynDb.Table(TableRoles).Where("id", id).Delete() > 0;
            ClearCache();
            return ok;
        }
        lock (MemLock)
        {
            bool ok = MemRoles.Remove(id);
            foreach (var g in MemGroups.Values) g.RoleIds.Remove(id);
            foreach (var set in MemUserRoles.Values) set.Remove(id);
            ClearCache();
            return ok;
        }
    }

    public static Dictionary<string, object?>? GetRole(int id) => ListRoles().FirstOrDefault(r => Convert.ToInt32(r["id"]) == id);

    public static List<Dictionary<string, object?>> ListRoles()
    {
        if (UseDb())
        {
            if (!HasTables()) return new List<Dictionary<string, object?>>();
            var roles = LynDb.Table(TableRoles).OrderBy("name").Get();
            var rps = LynDb.Table(TableRolePermissions).Get();
            var byRole = rps.GroupBy(r => Convert.ToInt32(r["role_id"])).ToDictionary(
                g => g.Key, g => g.Select(x => x["permission_key"]?.ToString() ?? "").OrderBy(x => x, StringComparer.Ordinal).ToList());
            return roles.Select(r =>
            {
                int id = Convert.ToInt32(r["id"]);
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["slug"] = r.GetValueOrDefault("slug")?.ToString() ?? "",
                    ["name"] = r.GetValueOrDefault("name")?.ToString() ?? "",
                    ["description"] = r.GetValueOrDefault("description")?.ToString() ?? "",
                    ["isSystem"] = Convert.ToInt32(r.GetValueOrDefault("is_system") ?? 0) != 0,
                    ["permissions"] = byRole.GetValueOrDefault(id, new List<string>())
                };
            }).ToList();
        }
        lock (MemLock) return MemRoles.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(RoleToMap).ToList();
    }

    private static Dictionary<string, object?> RoleToMap(MemRole r) => new(StringComparer.Ordinal)
    {
        ["id"] = r.Id, ["slug"] = r.Slug, ["name"] = r.Name, ["description"] = r.Description,
        ["isSystem"] = r.IsSystem, ["permissions"] = r.Perms.OrderBy(x => x, StringComparer.Ordinal).ToList()
    };

    // --- User Groups CRUD & Assignments ---

    public static Dictionary<string, object?> CreateUserGroup(string name, string? slug = null, string description = "", IEnumerable<int>? roleIds = null, IEnumerable<string>? memberIds = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Group name is required");
        string cleanName = name.Trim();
        string cleanSlug = string.IsNullOrWhiteSpace(slug) ? Slugify(cleanName) : Slugify(slug);
        string now = NowTs();

        if (UseDb())
        {
            EnsureTables();
            long id = LynDb.Table(TableGroups).Insert(new Dictionary<string, object?>
            {
                ["slug"] = cleanSlug, ["name"] = cleanName, ["description"] = description ?? "",
                ["created_at"] = now, ["updated_at"] = now
            });
            if (roleIds is not null) foreach (int rid in roleIds.Distinct()) AssignRoleToGroup((int)id, rid);
            if (memberIds is not null) foreach (string uid in memberIds.Distinct()) AddUserToGroup(uid, (int)id);
            ClearCache();
            return ListUserGroups().First(g => Convert.ToInt32(g["id"]) == (int)id);
        }

        lock (MemLock)
        {
            int id = ++_memGroupSeq;
            var g = new MemGroup(id, cleanSlug, cleanName, description ?? "");
            if (roleIds is not null) foreach (int rid in roleIds) g.RoleIds.Add(rid);
            if (memberIds is not null) foreach (string uid in memberIds) if (!string.IsNullOrWhiteSpace(uid)) g.MemberIds.Add(uid.Trim());
            MemGroups[id] = g;
            ClearCache();
            return GroupToMap(g);
        }
    }

    public static Dictionary<string, object?> UpdateUserGroup(int id, string name, string description = "", IEnumerable<int>? roleIds = null, IEnumerable<string>? memberIds = null, string? slug = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Group name is required");
        string cleanName = name.Trim();

        if (UseDb())
        {
            EnsureTables();
            var upd = new Dictionary<string, object?> { ["name"] = cleanName, ["description"] = description ?? "", ["updated_at"] = NowTs() };
            if (!string.IsNullOrWhiteSpace(slug)) upd["slug"] = Slugify(slug);
            if (!LynDb.Table(TableGroups).Where("id", id).Exists()) throw new ArgumentException($"Group #{id} not found");
            LynDb.Table(TableGroups).Where("id", id).Update(upd);
            if (roleIds is not null)
            {
                LynDb.Table(TableGroupRoles).Where("group_id", id).Delete();
                foreach (int rid in roleIds.Distinct()) AssignRoleToGroup(id, rid);
            }
            if (memberIds is not null)
            {
                LynDb.Table(TableGroupMembers).Where("group_id", id).Delete();
                foreach (string uid in memberIds.Distinct()) AddUserToGroup(uid, id);
            }
            ClearCache();
            return ListUserGroups().First(g => Convert.ToInt32(g["id"]) == id);
        }

        lock (MemLock)
        {
            if (!MemGroups.TryGetValue(id, out var g)) throw new ArgumentException($"Group #{id} not found");
            g.Name = cleanName;
            g.Description = description ?? "";
            if (!string.IsNullOrWhiteSpace(slug)) g.Slug = Slugify(slug);
            if (roleIds is not null) { g.RoleIds.Clear(); foreach (int rid in roleIds) g.RoleIds.Add(rid); }
            if (memberIds is not null) { g.MemberIds.Clear(); foreach (string uid in memberIds) if (!string.IsNullOrWhiteSpace(uid)) g.MemberIds.Add(uid.Trim()); }
            ClearCache();
            return GroupToMap(g);
        }
    }

    public static void AssignRoleToGroup(int groupId, int roleId)
    {
        if (UseDb())
        {
            EnsureTables();
            try { LynDb.Table(TableGroupRoles).Insert(new Dictionary<string, object?> { ["group_id"] = groupId, ["role_id"] = roleId }); }
            catch { /* unique duplicate */ }
        }
        else lock (MemLock) { if (MemGroups.TryGetValue(groupId, out var g)) g.RoleIds.Add(roleId); }
        ClearCache();
    }

    public static void AddUserToGroup(object userId, int groupId)
    {
        string uid = userId.ToString()!.Trim();
        if (UseDb())
        {
            EnsureTables();
            try { LynDb.Table(TableGroupMembers).Insert(new Dictionary<string, object?> { ["group_id"] = groupId, ["user_id"] = uid }); }
            catch { /* unique duplicate */ }
        }
        else lock (MemLock) { if (MemGroups.TryGetValue(groupId, out var g)) g.MemberIds.Add(uid); }
        ClearCache();
    }

    public static void AssignRoleToUser(object userId, int roleId)
    {
        string uid = userId.ToString()!.Trim();
        if (UseDb())
        {
            EnsureTables();
            try { LynDb.Table(TableUserRoles).Insert(new Dictionary<string, object?> { ["user_id"] = uid, ["role_id"] = roleId }); }
            catch { /* unique duplicate */ }
        }
        else lock (MemLock)
        {
            if (!MemUserRoles.TryGetValue(uid, out var set)) { set = new HashSet<int>(); MemUserRoles[uid] = set; }
            set.Add(roleId);
        }
        ClearCache();
    }

    public static bool DeleteUserGroup(int id)
    {
        if (UseDb())
        {
            if (!HasTables()) return false;
            LynDb.Table(TableGroupRoles).Where("group_id", id).Delete();
            LynDb.Table(TableGroupMembers).Where("group_id", id).Delete();
            bool ok = LynDb.Table(TableGroups).Where("id", id).Delete() > 0;
            ClearCache();
            return ok;
        }
        lock (MemLock)
        {
            bool ok = MemGroups.Remove(id);
            ClearCache();
            return ok;
        }
    }

    public static List<Dictionary<string, object?>> ListUserGroups()
    {
        if (UseDb())
        {
            if (!HasTables()) return new List<Dictionary<string, object?>>();
            var groups = LynDb.Table(TableGroups).OrderBy("name").Get();
            var grs = LynDb.Table(TableGroupRoles).Get();
            var gms = LynDb.Table(TableGroupMembers).Get();
            var rByG = grs.GroupBy(x => Convert.ToInt32(x["group_id"])).ToDictionary(g => g.Key, g => g.Select(x => Convert.ToInt32(x["role_id"])).ToList());
            var mByG = gms.GroupBy(x => Convert.ToInt32(x["group_id"])).ToDictionary(g => g.Key, g => g.Select(x => x["user_id"]?.ToString() ?? "").ToList());
            return groups.Select(g =>
            {
                int id = Convert.ToInt32(g["id"]);
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id, ["slug"] = g.GetValueOrDefault("slug")?.ToString() ?? "",
                    ["name"] = g.GetValueOrDefault("name")?.ToString() ?? "",
                    ["description"] = g.GetValueOrDefault("description")?.ToString() ?? "",
                    ["roleIds"] = rByG.GetValueOrDefault(id, new List<int>()),
                    ["memberIds"] = mByG.GetValueOrDefault(id, new List<string>())
                };
            }).ToList();
        }
        lock (MemLock) return MemGroups.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(GroupToMap).ToList();
    }

    private static Dictionary<string, object?> GroupToMap(MemGroup g) => new(StringComparer.Ordinal)
    {
        ["id"] = g.Id, ["slug"] = g.Slug, ["name"] = g.Name, ["description"] = g.Description,
        ["roleIds"] = g.RoleIds.OrderBy(x => x).ToList(),
        ["memberIds"] = g.MemberIds.OrderBy(x => x, StringComparer.Ordinal).ToList()
    };

    // --- Discovery & Inspection ---

    public static List<Dictionary<string, object?>> DiscoverInProject(LynProject? project)
    {
        var catalog = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);

        void Upsert(string key, string label, string category, string desc, string source, bool isCustom = false)
        {
            string clean = NormalizeKey(key);
            if (clean.Length == 0) return;
            if (!catalog.TryGetValue(clean, out var entry))
            {
                entry = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["key"] = clean,
                    ["label"] = string.IsNullOrWhiteSpace(label) ? HumanizeKey(clean) : label.Trim(),
                    ["category"] = string.IsNullOrWhiteSpace(category) ? CategoryOf(clean) : category.Trim(),
                    ["description"] = desc ?? "",
                    ["isCustom"] = isCustom,
                    ["sources"] = new List<string>()
                };
                catalog[clean] = entry;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(label) && entry["label"]?.ToString() == HumanizeKey(clean))
                    entry["label"] = label.Trim();
                if (!string.IsNullOrWhiteSpace(desc) && string.IsNullOrEmpty(entry["description"]?.ToString()))
                    entry["description"] = desc;
            }
            var sources = (List<string>)entry["sources"]!;
            if (!string.IsNullOrEmpty(source) && !sources.Contains(source)) sources.Add(source);
        }

        // 1. Programmatically defined
        foreach (var kv in DefinedMap)
        {
            var d = kv.Value;
            Upsert(kv.Key, d["label"]?.ToString() ?? "", d["category"]?.ToString() ?? "", d["description"]?.ToString() ?? "", "Permissions.Define");
        }

        // 2. Stored custom permissions
        if (UseDb() && HasTables())
        {
            foreach (var row in LynDb.Table(TablePermissions).Get())
            {
                Upsert(row["perm_key"]?.ToString() ?? "", row.GetValueOrDefault("label")?.ToString() ?? "",
                    row.GetValueOrDefault("category")?.ToString() ?? "", row.GetValueOrDefault("description")?.ToString() ?? "", "Custom", true);
            }
        }
        else lock (MemLock)
        {
            foreach (var kv in MemPerms)
            {
                var d = kv.Value;
                Upsert(kv.Key, d["label"]?.ToString() ?? "", d["category"]?.ToString() ?? "", d["description"]?.ToString() ?? "", "Custom", true);
            }
        }

        // 3. Project .lyncs components, routes, RPCs, JSX tags & isAllowed calls
        if (project is not null)
        {
            foreach (var comp in project.Components.Values)
            {
                string src = project.DisplayPath(comp.File) + ":" + comp.Line;
                foreach (var p in comp.Permissions)
                    Upsert(p.Key, p.Label, p.Group, p.Description, $"[Permission] <{comp.Name}> ({src})");
            }
            foreach (var ep in project.Endpoints)
            {
                string src = project.DisplayPath(ep.File) + ":" + ep.Line;
                foreach (var p in ep.Permissions)
                    Upsert(p.Key, p.Label, p.Group, p.Description, $"[Permission] {ep.Pattern} ({src})");
            }
            foreach (var rpc in project.ServerRegistry.All())
            {
                string src = project.DisplayPath(rpc.File) + ":" + rpc.Line;
                foreach (var p in rpc.Permissions)
                    Upsert(p.Key, p.Label, p.Group, p.Description, $"[Permission] {rpc.Name}() ({src})");
            }
            foreach (var kv in project.CompiledFiles)
            {
                string disp = project.DisplayPath(kv.Key);
                string raw = kv.Value.Analysis.RawSource;
                foreach (Match m in JsxPermAttrRe.Matches(raw))
                {
                    string tag = m.Groups[1].Value;
                    string key = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                    foreach (string k in SplitKeys(key))
                        Upsert(k, "", "", "", $"<{tag} permission> ({disp})");
                }
                foreach (Match m in CallPermRe.Matches(raw))
                {
                    string key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    foreach (string k in SplitKeys(key))
                        Upsert(k, "", "", "", $"isAllowed() ({disp})");
                }
            }
        }

        return catalog.Values
            .OrderBy(x => x["category"]?.ToString(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x["key"]?.ToString(), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static Dictionary<string, object?> InspectUser(object userId)
    {
        string uid = userId.ToString()!.Trim();
        var accs = LynAuth.ImpersonatableAccounts(200);
        var user = accs.FirstOrDefault(u =>
            string.Equals((u.GetValueOrDefault(LynAuth.IdColumn) ?? u.GetValueOrDefault("id"))?.ToString(), uid, StringComparison.Ordinal))
            ?? new Dictionary<string, object?> { ["id"] = uid };

        var allRoles = ListRoles().ToDictionary(r => Convert.ToInt32(r["id"]));
        var roleIds = UseDb() && HasTables() ? DbUserRoleIds(user) : MemUserRoleIdsLocked(user);
        var groups = ListUserGroups().Where(g => ((List<string>)g["memberIds"]!).Contains(uid)).ToList();
        var roles = roleIds.Where(allRoles.ContainsKey).Select(id => allRoles[id]).ToList();
        var perms = EffectivePermissions(user);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["user"] = user,
            ["groups"] = groups,
            ["roles"] = roles,
            ["permissions"] = perms
        };
    }

    // --- Internal Matching & Lookups ---

    private static List<int> DbUserRoleIds(object user)
    {
        var ids = new HashSet<int>();
        string? uid = ExtractField(user, LynAuth.IdColumn)?.ToString() ?? ExtractField(user, "id")?.ToString();
        if (!string.IsNullOrEmpty(uid))
        {
            foreach (var r in LynDb.Table(TableUserRoles).Where("user_id", uid).Get())
                ids.Add(Convert.ToInt32(r["role_id"]));
            var gids = LynDb.Table(TableGroupMembers).Where("user_id", uid).Get().Select(x => x["group_id"]).Where(x => x is not null).ToList();
            if (gids.Count > 0)
            {
                foreach (var gr in LynDb.Table(TableGroupRoles).WhereIn("group_id", gids).Get())
                    ids.Add(Convert.ToInt32(gr["role_id"]));
            }
        }
        string? roleSlug = ExtractField(user, "role")?.ToString();
        if (!string.IsNullOrEmpty(roleSlug))
        {
            var r = LynDb.Table(TableRoles).Where("slug", roleSlug.Trim().ToLowerInvariant()).First();
            if (r is not null) ids.Add(Convert.ToInt32(r["id"]));
        }
        return ids.ToList();
    }

    private static List<int> MemUserRoleIdsLocked(object user) { lock (MemLock) return MemUserRoleIds(user).ToList(); }

    private static HashSet<int> MemUserRoleIds(object user)
    {
        var ids = new HashSet<int>();
        string? uid = ExtractField(user, LynAuth.IdColumn)?.ToString() ?? ExtractField(user, "id")?.ToString();
        if (!string.IsNullOrEmpty(uid))
        {
            if (MemUserRoles.TryGetValue(uid, out var direct)) foreach (int r in direct) ids.Add(r);
            foreach (var g in MemGroups.Values)
                if (g.MemberIds.Contains(uid)) foreach (int r in g.RoleIds) ids.Add(r);
        }
        string? roleSlug = ExtractField(user, "role")?.ToString()?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(roleSlug))
        {
            foreach (var r in MemRoles.Values)
                if (r.Slug.Equals(roleSlug, StringComparison.OrdinalIgnoreCase)) ids.Add(r.Id);
        }
        return ids;
    }

    public static bool Matches(string grant, string needle)
    {
        string g = NormalizeKey(grant);
        string n = NormalizeKey(needle);
        if (g.Length == 0 || n.Length == 0) return false;
        if (g == "*" || g == n) return true;
        if (g.EndsWith(".*", StringComparison.Ordinal) && n.StartsWith(g[..^1], StringComparison.Ordinal)) return true;
        if (g.EndsWith(":*", StringComparison.Ordinal) && n.StartsWith(g[..^1], StringComparison.Ordinal)) return true;
        return false;
    }

    public static string NormalizeKey(string? key) => (key ?? "").Trim().ToLowerInvariant();

    public static List<string> SplitKeys(string? raw) =>
        (raw ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeKey).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    private static List<string> NormalizeList(IEnumerable<string> list) =>
        list.Select(NormalizeKey).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

    internal static object? ExtractField(object target, string field)
    {
        if (target is IDictionary d)
        {
            if (d.Contains(field)) return d[field];
            foreach (DictionaryEntry e in d)
                if (string.Equals(e.Key?.ToString(), field, StringComparison.OrdinalIgnoreCase)) return e.Value;
            return null;
        }
        var prop = target.GetType().GetProperty(field, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
        return prop?.GetValue(target);
    }

    private static string? UserCacheKey(object user)
    {
        string? id = ExtractField(user, LynAuth.IdColumn)?.ToString() ?? ExtractField(user, "id")?.ToString();
        string? role = ExtractField(user, "role")?.ToString();
        return id is not null ? $"u:{id}:{role}" : null;
    }

    private static string CategoryOf(string key)
    {
        int sep = key.IndexOfAny(new[] { '.', ':' });
        return sep > 0 ? HumanizeKey(key[..sep]) : "General";
    }

    private static string HumanizeKey(string key)
    {
        var parts = key.Split(new[] { '.', ':', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    private static string Slugify(string s) => SlugBadRe.Replace(s.Trim().ToLowerInvariant(), "-").Trim('-');
    private static string NowTs() => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
}
