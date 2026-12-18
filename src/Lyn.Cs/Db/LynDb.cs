using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Json;
using Lyn.Runtime;
using Lyn.Util;

namespace Lyn.Db;

/// <summary>
/// Zero-dependency database layer supporting hardened SQLite3 + pluggable ADO.NET DbConnection
/// (SQL Server, PostgreSQL, MySQL, SQLite), lazy registration, transactions with savepoints,
/// fluent Query Builder, Schema Builder, Migrator, and ActiveRecord LynModel ORM with LiveHub auto-notify.
/// </summary>
public static class LynDb
{
    private static readonly ConcurrentDictionary<string, Func<Conn>> Factories = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Conn> Connections = new(StringComparer.Ordinal);
    private static readonly Regex IdentRe = new(@"^[A-Za-z_][A-Za-z0-9_]{0,127}\z", RegexOptions.Compiled);
    private static readonly HashSet<string> AllowedOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "=", "!=", "<>", "<", "<=", ">", ">=", "LIKE", "NOT LIKE", "IN", "NOT IN", "IS", "IS NOT"
    };

    public static void Register(Func<Conn> factory, string name = "default")
    {
        Factories[name] = factory;
        Connections.TryRemove(name, out _);
        DatabaseChanged();
    }

    public static Conn Connect(string sqlitePath, string name = "default", bool wal = false)
    {
        var c = new Conn(sqlitePath, wal, null);
        Connections[name] = c;
        DatabaseChanged();
        return c;
    }

    public static Conn ConnectAdo(DbConnection dbConn, string name = "default")
    {
        var c = new Conn(":ado:", false, dbConn);
        Connections[name] = c;
        DatabaseChanged();
        return c;
    }

    // Values read from one database must not answer for another (another tenant, another test suite)
    private static void DatabaseChanged() => Permissions.ResetDatabaseCaches();

    /// <summary>True while a transaction is open on the connection in the current flow (see Conn.InTransaction).</summary>
    public static bool InTransaction(string connName = "default") =>
        Connections.TryGetValue(connName, out var c) && c.InTransaction;

    public static bool HasConnection(string name = "default") =>
        Connections.ContainsKey(name) || Factories.ContainsKey(name);

    public static Conn Connection(string name = "default")
    {
        if (Connections.TryGetValue(name, out var c)) return c;
        if (Factories.TryGetValue(name, out var f))
        {
            c = f();
            Connections[name] = c;
            return c;
        }
        throw new InvalidOperationException($"No LynDb connection registered for '{name}'");
    }

    public static bool HasTable(string tableName, string connName = "default") =>
        HasConnection(connName) && Connection(connName).HasTable(tableName);

    public static List<string> Columns(string tableName, string connName = "default") =>
        HasConnection(connName) ? Connection(connName).Columns(tableName) : new List<string>();

    public static Query Table(string tableName, string connName = "default") =>
        Connection(connName).Table(tableName);

    public static T Transaction<T>(Func<Conn, T> work, bool immediate = false, string connName = "default") =>
        Connection(connName).Transaction(work, immediate);

    public static void Transaction(Action<Conn> work, bool immediate = false, string connName = "default") =>
        Connection(connName).Transaction(c => { work(c); return true; }, immediate);

    public static void Reset()
    {
        Factories.Clear();
        Connections.Clear();
        DatabaseChanged();
    }

    public static string QuoteIdent(string? name)
    {
        if (string.IsNullOrEmpty(name) || !IdentRe.IsMatch(name))
            throw new ArgumentException($"Invalid SQL identifier: {(name is null ? "null" : name[..Math.Min(name.Length, 40)])}");
        return $"\"{name}\"";
    }

    public sealed class Conn
    {
        private static bool? _sqliteSafeSupported;
        private static readonly Regex TxControlRe = new(@"^\s*(BEGIN|COMMIT|END|ROLLBACK)\b(?!\s+TO\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private readonly string _path;
        private readonly bool _wal;
        private readonly DbConnection? _ado;
        // One ADO connection serves every request, and no driver allows using it from two threads at once: each
        // statement takes the gate, and a transaction keeps it, so another request's write can't land inside it.
        private readonly SemaphoreSlim _adoGate = new(1, 1);
        private static readonly TimeSpan AdoGateTimeout = TimeSpan.FromSeconds(30);
        private readonly object _walLock = new();
        private bool _walApplied;

        // The transaction open in this flow of execution (thread or async flow), if any: its depth, the ADO
        // transaction or the sqlite3 process that holds it, and the live notifications waiting for COMMIT.
        private readonly AsyncLocal<TxState?> _tx = new();

        private sealed class TxState
        {
            public int Depth;
            public bool Manual;
            public bool HoldsGate;
            public DbTransaction? AdoTx;
            public SqliteSession? Cli;
            public readonly List<(string Channel, object? Payload)> Pending = new();
        }

        public bool IsAdo => _ado is not null;
        public string PathSpec => _path;

        /// <summary>True while a transaction is open on this connection in the current flow: one begun by
        /// Transaction() (nested ones and savepoints included) or by a raw BEGIN passed to Execute().</summary>
        public bool InTransaction => _tx.Value is { Depth: > 0 };

        public Conn(string path, bool wal, DbConnection? ado)
        {
            _path = path;
            _wal = wal;
            _ado = ado;
            if (ado is null && path != ":memory:")
            {
                string? parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            }
        }

        private static bool SqliteSafeSupported()
        {
            if (_sqliteSafeSupported.HasValue) return _sqliteSafeSupported.Value;
            try
            {
                var psi = new ProcessStartInfo("sqlite3");
                psi.ArgumentList.Add("-safe");
                psi.ArgumentList.Add(":memory:");
                psi.ArgumentList.Add("SELECT 1;");
                var r = ChildProcess.Run(psi, null, TimeSpan.FromSeconds(10));
                _sqliteSafeSupported = r.ExitCode == 0 && r.Stdout.Trim() == "1";
            }
            catch
            {
                _sqliteSafeSupported = false;
            }
            return _sqliteSafeSupported.Value;
        }

        public static string QuoteVal(object? val)
        {
            if (val is null || val is DBNull) return "NULL";
            if (val is bool b) return b ? "1" : "0";
            if (val is byte or sbyte or short or ushort or int or uint or long or ulong)
                return Convert.ToString(val, CultureInfo.InvariantCulture)!;
            if (val is double d) return double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "NULL";
            if (val is float f) return float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : "NULL";
            if (val is decimal m) return m.ToString(CultureInfo.InvariantCulture);
            if (val is byte[] bytes) return $"X'{Convert.ToHexString(bytes)}'";
            string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
            // SQLite text stops at a NUL: the value would be stored cut short without an error
            if (s.Contains('\0')) throw new ArgumentException("NUL byte in an SQL text value");
            foreach (char c in s)
            {
                if (c < 0x20 || c == 0x7f || c is '\u2028' or '\u2029')
                    return $"CAST(X'{Convert.ToHexString(Encoding.UTF8.GetBytes(s))}' AS TEXT)";
            }
            return $"'{s.Replace("'", "''")}'";
        }

        /// <summary>
        /// The SQL with each `?` placeholder written by <paramref name="name"/> (0-based). A `?` inside a string
        /// literal, a quoted identifier or a comment is text, not a placeholder.
        /// </summary>
        internal static string NamePlaceholders(string sql, int count, Func<int, string> name)
        {
            var outSb = new StringBuilder(sql.Length + count * 4);
            int idx = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                char close = c switch { '\'' => '\'', '"' => '"', '`' => '`', _ => '\0' };
                if (close != '\0')
                {
                    int end = sql.IndexOf(close, i + 1);
                    end = end < 0 ? sql.Length - 1 : end;
                    outSb.Append(sql, i, end - i + 1);
                    i = end; // '' inside a literal is two literals in a row: the same text
                    continue;
                }
                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    int end = sql.IndexOf('\n', i);
                    end = end < 0 ? sql.Length - 1 : end;
                    outSb.Append(sql, i, end - i + 1);
                    i = end;
                    continue;
                }
                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? sql.Length - 1 : end + 1;
                    outSb.Append(sql, i, end - i + 1);
                    i = end;
                    continue;
                }
                if (c == '?')
                {
                    if (idx >= count) throw new ArgumentException("Not enough bind params for SQL: " + sql);
                    outSb.Append(name(idx++));
                    continue;
                }
                outSb.Append(c);
            }
            return outSb.ToString();
        }

        /// <summary>
        /// The sqlite3 CLI driver binds values too: each one goes into the shell's parameter table as a literal that
        /// holds no character of the value (text as hex), and the statement reads it as ?1, ?2, ... So no value is
        /// ever part of the SQL text.
        /// </summary>
        private static string BindForCli(string sql, IReadOnlyList<object?>? parameters)
        {
            if (parameters is null || parameters.Count == 0) return sql;
            var sb = new StringBuilder();
            sb.Append(".parameter clear\n");
            for (int i = 0; i < parameters.Count; i++)
                sb.Append(".parameter set ?").Append(i + 1).Append(' ').Append(CliLiteral(parameters[i])).Append('\n');
            sb.Append(NamePlaceholders(sql, parameters.Count, i => "?" + (i + 1).ToString(CultureInfo.InvariantCulture)));
            return sb.ToString();
        }

        /// <summary>A value as the sqlite3 shell's .parameter set reads it: a number, NULL, or hex.</summary>
        private static string CliLiteral(object? val)
        {
            if (val is null || val is DBNull) return "NULL";
            if (val is bool b) return b ? "1" : "0";
            if (val is byte or sbyte or short or ushort or int or uint or long or ulong)
                return Convert.ToString(val, CultureInfo.InvariantCulture)!;
            if (val is double d) return double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "NULL";
            if (val is float f) return float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : "NULL";
            if (val is decimal m) return m.ToString(CultureInfo.InvariantCulture);
            if (val is byte[] bytes) return $"X'{Convert.ToHexString(bytes)}'";
            string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
            // Stored whole, but the sqlite3 shell prints text only up to a NUL: it would read back cut short
            if (s.Contains('\0')) throw new ArgumentException("NUL byte in an SQL text value (the sqlite3 CLI driver can't read it back; store it as byte[] or use LynDb.ConnectAdo)");
            return $"\"CAST(X'{Convert.ToHexString(Encoding.UTF8.GetBytes(s))}' AS TEXT)\"";
        }

        private void EnsureWal()
        {
            if (!_wal || _walApplied || _path == ":memory:" || _ado is not null) return;
            lock (_walLock)
            {
                if (_walApplied) return;
                _walApplied = true;
                RunSqliteCli("PRAGMA journal_mode = WAL;", "PRAGMA journal_mode = WAL;", false);
            }
        }

        internal static string RedactStderr(string stderr)
        {
            string first = stderr.Split('\n', 2)[0].Trim();
            first = Regex.Replace(first, @"'(?:[^']|'')*'", "'…'");
            return first.Length > 300 ? first[..300] + "…" : first;
        }

        private ProcessStartInfo SqlitePsi(bool asJson)
        {
            var psi = new ProcessStartInfo("sqlite3");
            psi.ArgumentList.Add("-bail");
            if (SqliteSafeSupported()) psi.ArgumentList.Add("-safe");
            if (asJson) psi.ArgumentList.Add("-json");
            psi.ArgumentList.Add(_path.StartsWith('-') ? "./" + _path : _path);
            return psi;
        }

        private string RunSqliteCli(string sql, string template, bool asJson)
        {
            var tx = _tx.Value;
            if (tx is not null && tx.Depth > 0)
            {
                if (tx.Cli is null) throw new InvalidOperationException("The transaction was aborted by an earlier error; roll it back");
                return tx.Cli.Run(sql, template);
            }
            // .timeout: wait for a lock another process (or an open transaction) holds instead of failing at once
            var r = ChildProcess.Run(SqlitePsi(asJson), ".timeout 5000\n" + sql + "\n");
            if (r.ExitCode != 0)
                throw new InvalidOperationException($"SQLite error: {RedactStderr(r.Stderr)} (SQL: {template})");
            return r.Stdout;
        }

        private void EnterAdoGate()
        {
            if (!_adoGate.Wait(AdoGateTimeout))
                throw new TimeoutException("The database connection was busy for 30s: a transaction on it is still open");
        }

        private T WithAdo<T>(Func<T> work)
        {
            if (InTransaction) return work(); // this flow has the gate
            EnterAdoGate();
            try { return work(); }
            finally { _adoGate.Release(); }
        }

        private DbCommand CreateAdoCommand(string sql, IReadOnlyList<object?>? parameters)
        {
            if (_ado!.State != ConnectionState.Open) _ado.Open();
            var cmd = _ado.CreateCommand();
            var tx = _tx.Value;
            if (tx?.AdoTx is not null) cmd.Transaction = tx.AdoTx;
            if (parameters is { Count: > 0 })
            {
                cmd.CommandText = NamePlaceholders(sql, parameters.Count, i =>
                {
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@p" + i.ToString(CultureInfo.InvariantCulture);
                    p.Value = parameters[i] ?? DBNull.Value;
                    cmd.Parameters.Add(p);
                    return p.ParameterName;
                });
            }
            else
            {
                cmd.CommandText = sql;
            }
            return cmd;
        }

        public int Execute(string sql, IReadOnlyList<object?>? parameters = null)
        {
            var ctl = TxControlRe.Match(sql);
            if (ctl.Success) return ExecuteTxControl(ctl.Groups[1].Value.ToUpperInvariant(), sql);
            if (_ado is not null)
            {
                return WithAdo(() =>
                {
                    using var cmd = CreateAdoCommand(sql, parameters);
                    return cmd.ExecuteNonQuery();
                });
            }
            EnsureWal();
            RunSqliteCli(BindForCli(sql, parameters), sql, false);
            return 1;
        }

        public List<Dictionary<string, object?>> QueryRows(string sql, IReadOnlyList<object?>? parameters = null)
        {
            if (_ado is not null) return WithAdo(() => AdoRows(sql, parameters));

            EnsureWal();
            string raw = RunSqliteCli(BindForCli(sql, parameters), sql, true).Trim();
            if (raw.Length == 0) return new List<Dictionary<string, object?>>();
            var arr = LynJson.ParseArray(raw);
            var outList = new List<Dictionary<string, object?>>();
            foreach (var item in arr)
                if (item is Dictionary<string, object?> d) outList.Add(d);
            return outList;
        }

        private List<Dictionary<string, object?>> AdoRows(string sql, IReadOnlyList<object?>? parameters)
        {
            using var cmd = CreateAdoCommand(sql, parameters);
            using var reader = cmd.ExecuteReader();
            var rows = new List<Dictionary<string, object?>>();
            while (reader.Read())
            {
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (int i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }

        public Dictionary<string, object?>? QueryOne(string sql, IReadOnlyList<object?>? parameters = null)
        {
            var rows = QueryRows(sql, parameters);
            return rows.Count > 0 ? rows[0] : null;
        }

        public long InsertReturningId(string sql, IReadOnlyList<object?>? parameters = null)
        {
            if (_ado is not null)
            {
                // Both statements under one gate: another insert in between would give this caller its id
                return WithAdo(() =>
                {
                    using (var cmd = CreateAdoCommand(sql, parameters)) cmd.ExecuteNonQuery();
                    var row = AdoRows("SELECT last_insert_rowid() AS id;", null).FirstOrDefault();
                    return row is not null && row.TryGetValue("id", out var v) && v is not null ? Convert.ToInt64(v) : 0;
                });
            }
            EnsureWal();
            string combined = BindForCli(sql.TrimEnd(';'), parameters) + "; SELECT last_insert_rowid() AS id;";
            string raw = RunSqliteCli(combined, sql, true).Trim();
            if (raw.Length == 0) return 0;
            var arr = LynJson.ParseArray(raw);
            if (arr.Count > 0 && arr[0] is Dictionary<string, object?> d && d.TryGetValue("id", out var idv) && idv is not null)
                return Convert.ToInt64(idv);
            return 0;
        }

        /// <summary>
        /// Runs work in a transaction: committed when it returns, rolled back when it throws. Nested calls use
        /// savepoints. On the sqlite3 CLI driver one sqlite3 process holds the transaction for its whole length, so
        /// it really is one transaction (before, each statement ran in a process of its own and nothing rolled back).
        /// Live notifications for writes inside it are sent after the outermost COMMIT, and dropped on ROLLBACK.
        /// </summary>
        public T Transaction<T>(Func<Conn, T> work, bool immediate = false)
        {
            var st = _tx.Value;
            if (st is null || st.Depth == 0)
            {
                st = new TxState();
                BeginOuter(st, immediate ? "BEGIN IMMEDIATE;" : "BEGIN;");
                try
                {
                    T r = work(this);
                    CommitOuter(st);
                    return r;
                }
                catch
                {
                    RollbackOuter(st);
                    throw;
                }
            }

            string sp = "lyn_sp_" + (++st.Depth);
            int mark = st.Pending.Count;
            try
            {
                RunInTx($"SAVEPOINT {sp};");
                T r = work(this);
                RunInTx($"RELEASE SAVEPOINT {sp};");
                return r;
            }
            catch
            {
                try { RunInTx($"ROLLBACK TO SAVEPOINT {sp};"); RunInTx($"RELEASE SAVEPOINT {sp};"); } catch { /* the outer rollback undoes it */ }
                if (st.Pending.Count > mark) st.Pending.RemoveRange(mark, st.Pending.Count - mark);
                throw;
            }
            finally
            {
                st.Depth--;
            }
        }

        private void RunInTx(string sql)
        {
            if (_ado is not null)
            {
                using var cmd = CreateAdoCommand(sql, null);
                cmd.ExecuteNonQuery();
            }
            else
            {
                RunSqliteCli(sql, sql, false);
            }
        }

        private void BeginOuter(TxState st, string beginSql)
        {
            if (_ado is not null)
            {
                EnterAdoGate();
                try
                {
                    if (_ado.State != ConnectionState.Open) _ado.Open();
                    if (st.Manual)
                    {
                        using var cmd = _ado.CreateCommand();
                        cmd.CommandText = beginSql;
                        cmd.ExecuteNonQuery();
                    }
                    else
                    {
                        st.AdoTx = _ado.BeginTransaction();
                    }
                }
                catch { _adoGate.Release(); throw; }
                st.HoldsGate = true;
            }
            else
            {
                EnsureWal();
                st.Cli = new SqliteSession(SqlitePsi(true));
                try { st.Cli.Run(beginSql, beginSql); }
                catch { st.Cli.Dispose(); throw; }
            }
            st.Depth = 1;
            _tx.Value = st;
        }

        private void CommitOuter(TxState st)
        {
            try
            {
                if (st.AdoTx is not null) st.AdoTx.Commit();
                else if (_ado is not null) RunInTxRaw("COMMIT;");
                else if (st.Cli is not null) st.Cli.Run("COMMIT;", "COMMIT;");
                else throw new InvalidOperationException("The transaction was aborted by an earlier error and was rolled back");
            }
            catch
            {
                EndOuter(st);
                throw;
            }
            var pending = st.Pending.ToList();
            EndOuter(st);
            foreach (var (ch, payload) in pending) LiveHub.Global.Notify(ch, payload);
        }

        private void RollbackOuter(TxState st)
        {
            try
            {
                if (st.AdoTx is not null) st.AdoTx.Rollback();
                else if (_ado is not null) RunInTxRaw("ROLLBACK;");
                else st.Cli?.Run("ROLLBACK;", "ROLLBACK;");
            }
            catch { /* a sqlite3 process that died already rolled back */ }
            EndOuter(st);
        }

        private void RunInTxRaw(string sql)
        {
            using var cmd = _ado!.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private void EndOuter(TxState st)
        {
            st.Pending.Clear();
            st.Depth = 0;
            try { st.AdoTx?.Dispose(); } catch { /* ignore */ }
            st.AdoTx = null;
            st.Cli?.Dispose();
            st.Cli = null;
            _tx.Value = null;
            if (st.HoldsGate) { st.HoldsGate = false; _adoGate.Release(); }
        }

        // A raw BEGIN / COMMIT / ROLLBACK passed to Execute(): opens or ends a transaction the framework tracks
        // like its own, so writes and live notifications inside it wait for COMMIT on every driver.
        private int ExecuteTxControl(string verb, string sql)
        {
            var st = _tx.Value;
            if (verb == "BEGIN")
            {
                if (st is { Depth: > 0 })
                    throw new InvalidOperationException("A transaction is already open on this connection (use Transaction() to nest)");
                BeginOuter(new TxState { Manual = true }, sql.TrimEnd().TrimEnd(';') + ";");
                return 0;
            }
            if (st is null || st.Depth == 0)
            {
                if (verb == "ROLLBACK") return 0;
                throw new InvalidOperationException($"{verb} without an open transaction");
            }
            if (!st.Manual)
                throw new InvalidOperationException($"Raw {verb} inside Transaction(): return or throw from the callback instead");
            if (verb == "ROLLBACK") RollbackOuter(st);
            else CommitOuter(st);
            return 0;
        }

        /// <summary>
        /// Sends a live notification, or holds it until the outermost COMMIT when a transaction is open in this
        /// flow (dropped on ROLLBACK), so no client hears about a write that never happened.
        /// </summary>
        public void Notify(string channel, object? payload)
        {
            var st = _tx.Value;
            if (st is { Depth: > 0 }) st.Pending.Add((channel, payload));
            else LiveHub.Global.Notify(channel, payload);
        }

        /// <summary>One sqlite3 -json process that holds a transaction open between statements.</summary>
        private sealed class SqliteSession : IDisposable
        {
            private readonly Process _proc;
            private readonly Task<string> _stderr;
            private readonly string _nonce = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            private bool _dead;

            public SqliteSession(ProcessStartInfo psi)
            {
                psi.UseShellExecute = false;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                _proc = ChildProcess.Start(psi);
                _stderr = _proc.StandardError.ReadToEndAsync();
                _proc.StandardInput.WriteLine(".timeout 5000");
            }

            public string Run(string sql, string template)
            {
                if (_dead) throw new InvalidOperationException("The transaction was aborted by an earlier error and was rolled back");
                string marker = $"[{{\"__lyn_sync\":\"{_nonce}\"}}]";
                try
                {
                    _proc.StandardInput.WriteLine(sql);
                    // A statement without its ; (or ending in a -- comment) ends here, not inside the marker
                    _proc.StandardInput.WriteLine(";");
                    _proc.StandardInput.WriteLine($"SELECT '{_nonce}' AS __lyn_sync;");
                    _proc.StandardInput.Flush();
                }
                catch (IOException) { /* the process exited: reported below */ }

                var sb = new StringBuilder();
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (true)
                {
                    var lineTask = _proc.StandardOutput.ReadLineAsync();
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !lineTask.Wait(left))
                    {
                        Fail();
                        throw new TimeoutException($"SQLite did not answer within 60s (SQL: {template})");
                    }
                    string? line = lineTask.Result;
                    if (line is null)
                    {
                        Fail();
                        string err = _stderr.Wait(5000) ? _stderr.Result : "";
                        throw new InvalidOperationException($"SQLite error: {RedactStderr(err)} (SQL: {template})");
                    }
                    if (line == marker) return sb.ToString();
                    sb.Append(line).Append('\n');
                }
            }

            private void Fail()
            {
                _dead = true;
                ChildProcess.Kill(_proc);
            }

            public void Dispose()
            {
                if (!_dead)
                {
                    try { _proc.StandardInput.Close(); } catch { /* ignore */ }
                    if (!_proc.WaitForExit(10_000)) ChildProcess.Kill(_proc);
                }
                _dead = true;
                _proc.Dispose();
            }
        }

        public Query Table(string name) => new(this, name);

        public bool HasTable(string tableName)
        {
            if (string.IsNullOrEmpty(tableName) || !IdentRe.IsMatch(tableName)) return false;
            try
            {
                var row = QueryOne("SELECT name FROM sqlite_master WHERE type='table' AND name = ?;", new object?[] { tableName });
                if (row is not null) return true;
            }
            catch { /* non-SQLite ADO fallback */ }
            try
            {
                QueryRows($"SELECT 1 FROM {QuoteIdent(tableName)} WHERE 1=0;");
                return true;
            }
            catch { return false; }
        }

        public List<string> Columns(string tableName)
        {
            if (!HasTable(tableName)) return new List<string>();
            try
            {
                var rows = QueryRows($"PRAGMA table_info({QuoteIdent(tableName)});");
                return rows.Select(r => r.TryGetValue("name", out var n) ? n?.ToString() ?? "" : "").Where(n => n.Length > 0).ToList();
            }
            catch { return new List<string>(); }
        }

        public List<string> Tables()
        {
            try
            {
                var rows = QueryRows("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;");
                return rows.Select(r => r.TryGetValue("name", out var n) ? n?.ToString() ?? "" : "").Where(n => n.Length > 0).ToList();
            }
            catch { return new List<string>(); }
        }
    }

    public sealed class Query
    {
        private readonly Conn _conn;
        private readonly string _table;
        private readonly List<string> _selects = new();
        private readonly List<string> _joins = new();
        private readonly List<(string Conj, string Sql)> _wheres = new();
        private readonly List<object?> _binds = new();
        private readonly List<string> _orders = new();
        private int? _limit;
        private int? _offset;
        private bool _forUpdate;
        private object? _trackedId;

        public Query(Conn conn, string table)
        {
            _conn = conn;
            _table = table;
            QuoteIdent(table);
        }

        public Query Select(params string[] cols)
        {
            foreach (string c in cols)
                _selects.Add(c == "*" ? "*" : QuoteIdent(c));
            return this;
        }

        public Query Join(string otherTable, string leftCol, string rightCol, string kind = "INNER")
        {
            string k = kind.ToUpperInvariant() is "INNER" or "LEFT" or "RIGHT" ? kind.ToUpperInvariant() : "INNER";
            _joins.Add($"{k} JOIN {QuoteIdent(otherTable)} ON {QuoteIdent(_table)}.{QuoteIdent(leftCol)} = {QuoteIdent(otherTable)}.{QuoteIdent(rightCol)}");
            return this;
        }

        public Query Where(string col, object? val) => Where(col, "=", val);

        public Query Where(string col, string op, object? val) => AddWhere("AND", col, op, val);

        public Query OrWhere(string col, object? val) => AddWhere("OR", col, "=", val);

        public Query OrWhere(string col, string op, object? val) => AddWhere("OR", col, op, val);

        public Query WhereIn(string col, IEnumerable<object?> values) => Where(col, "IN", values.ToList());

        public Query WhereNull(string col)
        {
            _wheres.Add(("AND", $"{QuoteIdent(col)} IS NULL"));
            return this;
        }

        public Query WhereNotNull(string col)
        {
            _wheres.Add(("AND", $"{QuoteIdent(col)} IS NOT NULL"));
            return this;
        }

        private Query AddWhere(string conj, string col, string op, object? val)
        {
            string cleanOp = op.Trim().ToUpperInvariant();
            if (!AllowedOps.Contains(cleanOp))
                throw new ArgumentException($"Unsupported SQL operator: {op}");
            string qCol = QuoteIdent(col);

            if (cleanOp is "IN" or "NOT IN")
            {
                var items = (val as System.Collections.IEnumerable)?.Cast<object?>().ToList() ?? new List<object?>();
                if (items.Count == 0)
                {
                    _wheres.Add((conj, cleanOp == "IN" ? "1=0" : "1=1"));
                    return this;
                }
                string placeholders = string.Join(", ", Enumerable.Repeat("?", items.Count));
                _wheres.Add((conj, $"{qCol} {cleanOp} ({placeholders})"));
                _binds.AddRange(items);
                return this;
            }

            if (col.Equals("id", StringComparison.OrdinalIgnoreCase) && cleanOp == "=" && val is not null)
                _trackedId = val;

            _wheres.Add((conj, $"{qCol} {cleanOp} ?"));
            _binds.Add(val);
            return this;
        }

        public Query OrderBy(string col, string dir = "ASC")
        {
            string d = dir.Trim().Equals("DESC", StringComparison.OrdinalIgnoreCase) ? "DESC" : "ASC";
            _orders.Add($"{QuoteIdent(col)} {d}");
            return this;
        }

        public Query Limit(int n) { _limit = Math.Max(0, n); return this; }
        public Query Offset(int n) { _offset = Math.Max(0, n); return this; }
        public Query LockForUpdate() { _forUpdate = true; return this; }

        private string BuildWhereSql()
        {
            if (_wheres.Count == 0) return "";
            var sb = new StringBuilder(" WHERE ");
            for (int i = 0; i < _wheres.Count; i++)
            {
                if (i > 0) sb.Append(' ').Append(_wheres[i].Conj).Append(' ');
                sb.Append(_wheres[i].Sql);
            }
            return sb.ToString();
        }

        public List<Dictionary<string, object?>> Get()
        {
            LiveHub.TrackTable(_table);
            if (_trackedId is not null) LiveHub.TrackRow(_table, _trackedId);

            string cols = _selects.Count == 0 ? "*" : string.Join(", ", _selects);
            var sb = new StringBuilder($"SELECT {cols} FROM {QuoteIdent(_table)}");
            foreach (var j in _joins) sb.Append(' ').Append(j);
            sb.Append(BuildWhereSql());
            if (_orders.Count > 0) sb.Append(" ORDER BY ").Append(string.Join(", ", _orders));
            if (_limit.HasValue) sb.Append(" LIMIT ").Append(_limit.Value);
            if (_offset.HasValue) sb.Append(" OFFSET ").Append(_offset.Value);
            if (_forUpdate && _conn.IsAdo) sb.Append(" FOR UPDATE");
            sb.Append(';');
            return _conn.QueryRows(sb.ToString(), _binds);
        }

        public Dictionary<string, object?>? First()
        {
            Limit(1);
            var rows = Get();
            return rows.Count > 0 ? rows[0] : null;
        }

        public Dictionary<string, object?>? Find(object id) => Where("id", id).First();

        public long Count()
        {
            LiveHub.TrackTable(_table);
            string sql = $"SELECT COUNT(*) AS cnt FROM {QuoteIdent(_table)}{BuildWhereSql()};";
            var row = _conn.QueryOne(sql, _binds);
            return row is not null && row.TryGetValue("cnt", out var c) && c is not null ? Convert.ToInt64(c) : 0;
        }

        public bool Exists() => Count() > 0;

        public Dictionary<string, object?> Paginate(int page = 1, int perPage = 15)
        {
            int p = Math.Max(1, page);
            int pp = Math.Max(1, perPage);
            long total = Count();
            var items = Limit(pp).Offset((p - 1) * pp).Get();
            int lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pp));
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["items"] = items,
                ["total"] = total,
                ["page"] = p,
                ["perPage"] = pp,
                ["lastPage"] = lastPage
            };
        }

        public long Insert(Dictionary<string, object?> values)
        {
            if (values.Count == 0) throw new ArgumentException("Insert values cannot be empty");
            var cols = values.Keys.Select(QuoteIdent).ToList();
            var vals = values.Values.ToList();
            string placeholders = string.Join(", ", Enumerable.Repeat("?", vals.Count));
            string sql = $"INSERT INTO {QuoteIdent(_table)} ({string.Join(", ", cols)}) VALUES ({placeholders});";
            long id = _conn.InsertReturningId(sql, vals);
            _conn.Notify("table:" + _table, new Dictionary<string, object?> { ["action"] = "insert", ["id"] = id });
            return id;
        }

        public int Update(Dictionary<string, object?> values)
        {
            if (values.Count == 0) return 0;
            var sets = new List<string>();
            var allBinds = new List<object?>();
            foreach (var kv in values)
            {
                sets.Add($"{QuoteIdent(kv.Key)} = ?");
                allBinds.Add(kv.Value);
            }
            allBinds.AddRange(_binds);
            string sql = $"UPDATE {QuoteIdent(_table)} SET {string.Join(", ", sets)}{BuildWhereSql()};";
            int n = _conn.Execute(sql, allBinds);
            _conn.Notify("table:" + _table, new Dictionary<string, object?> { ["action"] = "update" });
            if (_trackedId is not null)
                _conn.Notify($"table:{_table}:{_trackedId}", new Dictionary<string, object?> { ["action"] = "update", ["id"] = _trackedId });
            return n;
        }

        public int Delete()
        {
            string sql = $"DELETE FROM {QuoteIdent(_table)}{BuildWhereSql()};";
            int n = _conn.Execute(sql, _binds);
            _conn.Notify("table:" + _table, new Dictionary<string, object?> { ["action"] = "delete" });
            if (_trackedId is not null)
                _conn.Notify($"table:{_table}:{_trackedId}", new Dictionary<string, object?> { ["action"] = "delete", ["id"] = _trackedId });
            return n;
        }
    }

    // --- Schema Builder ---

    public static class Schema
    {
        public sealed class TableBuilder
        {
            internal List<string> Definitions { get; } = new();

            public TableBuilder Id(string name = "id") { Definitions.Add($"{QuoteIdent(name)} INTEGER PRIMARY KEY AUTOINCREMENT"); return this; }
            public TableBuilder String(string name, int length = 255, bool nullable = false, string? defaultVal = null) =>
                AddCol(name, $"VARCHAR({length})", nullable, defaultVal is null ? null : Conn.QuoteVal(defaultVal));
            public TableBuilder Text(string name, bool nullable = true) => AddCol(name, "TEXT", nullable, null);
            public TableBuilder Integer(string name, bool nullable = false, int? defaultVal = null) =>
                AddCol(name, "INTEGER", nullable, defaultVal?.ToString(CultureInfo.InvariantCulture));
            public TableBuilder BigInt(string name, bool nullable = false) => AddCol(name, "BIGINT", nullable, null);
            public TableBuilder Float(string name, bool nullable = false, double? defaultVal = null) =>
                AddCol(name, "REAL", nullable, defaultVal?.ToString(CultureInfo.InvariantCulture));
            public TableBuilder Boolean(string name, bool defaultVal = false) =>
                AddCol(name, "INTEGER", false, defaultVal ? "1" : "0");
            public TableBuilder Timestamps()
            {
                Definitions.Add("\"created_at\" TEXT");
                Definitions.Add("\"updated_at\" TEXT");
                return this;
            }
            public TableBuilder SoftDeletes() { Definitions.Add("\"deleted_at\" TEXT"); return this; }
            public TableBuilder Unique(params string[] cols)
            {
                Definitions.Add($"UNIQUE({string.Join(", ", cols.Select(QuoteIdent))})");
                return this;
            }

            private TableBuilder AddCol(string name, string sqlType, bool nullable, string? defSql)
            {
                string s = $"{QuoteIdent(name)} {sqlType}";
                if (!nullable) s += " NOT NULL";
                if (defSql is not null) s += " DEFAULT " + defSql;
                Definitions.Add(s);
                return this;
            }
        }

        public static void Create(string tableName, Action<TableBuilder> define, string connName = "default")
        {
            var tb = new TableBuilder();
            define(tb);
            Connection(connName).Execute($"CREATE TABLE IF NOT EXISTS {QuoteIdent(tableName)} ({string.Join(", ", tb.Definitions)});");
        }

        public static void DropIfExists(string tableName, string connName = "default") =>
            Connection(connName).Execute($"DROP TABLE IF EXISTS {QuoteIdent(tableName)};");
    }

    // --- Migrator ---

    public sealed class Migrator
    {
        public sealed record Migration(string Name, Action<Conn> Up, Action<Conn>? Down = null);

        private readonly Conn _conn;
        private readonly List<Migration> _migrations = new();

        public Migrator(Conn? conn = null) => _conn = conn ?? Connection();

        public Migrator Add(string name, Action<Conn> up, Action<Conn>? down = null)
        {
            _migrations.Add(new Migration(name, up, down));
            return this;
        }

        private void EnsureTable()
        {
            _conn.Execute("CREATE TABLE IF NOT EXISTS \"lyn_migrations\" (\"id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"name\" VARCHAR(190) NOT NULL UNIQUE, \"ran_at\" TEXT NOT NULL);");
        }

        public List<string> Applied()
        {
            EnsureTable();
            return _conn.QueryRows("SELECT \"name\" FROM \"lyn_migrations\" ORDER BY \"id\";")
                .Select(r => r.TryGetValue("name", out var v) ? v?.ToString() ?? "" : "")
                .Where(n => n.Length > 0).ToList();
        }

        public List<string> Up()
        {
            EnsureTable();
            var done = new HashSet<string>(Applied(), StringComparer.Ordinal);
            var ran = new List<string>();
            foreach (var m in _migrations)
            {
                if (done.Contains(m.Name)) continue;
                m.Up(_conn);
                _conn.Execute("INSERT INTO \"lyn_migrations\" (\"name\", \"ran_at\") VALUES (?, ?);",
                    new object?[] { m.Name, DateTime.UtcNow.ToString("O") });
                ran.Add(m.Name);
            }
            return ran;
        }

        public List<string> Down(int steps = 1)
        {
            EnsureTable();
            var applied = Applied();
            var rolled = new List<string>();
            for (int i = applied.Count - 1; i >= 0 && rolled.Count < steps; i--)
            {
                string name = applied[i];
                var mig = _migrations.FirstOrDefault(m => m.Name == name);
                mig?.Down?.Invoke(_conn);
                _conn.Execute("DELETE FROM \"lyn_migrations\" WHERE \"name\" = ?;", new object?[] { name });
                rolled.Add(name);
            }
            return rolled;
        }

        public List<Dictionary<string, object?>> Status()
        {
            var done = new HashSet<string>(Applied(), StringComparer.Ordinal);
            return _migrations.Select(m => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = m.Name,
                ["status"] = done.Contains(m.Name) ? "applied" : "pending"
            }).ToList();
        }
    }

    // --- ActiveRecord Model ORM (fail-closed mass assignment, hidden, casts, soft deletes, relations & eager loading) ---

    public sealed class Model
    {
        public sealed record RelationSpec(string Kind, Model Target, string ForeignKey, string LocalKey, string? PivotTable = null, string? RelatedKey = null);

        public string TableName { get; }
        public string PrimaryKey { get; set; } = "id";
        public string? LiveChannelName { get; private set; }
        public bool SoftDeletesEnabled { get; private set; }

        private HashSet<string>? _fillable;
        private HashSet<string>? _guarded;
        private readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _casts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RelationSpec> _relations = new(StringComparer.Ordinal);
        private readonly string _connName;

        public Model(string tableName, string connName = "default")
        {
            TableName = tableName;
            _connName = connName;
        }

        // Column names compare trimmed and case-folded: SQLite treats IS_ADMIN and is_admin as one column
        public Model Fillable(params string[] cols) { _fillable = new HashSet<string>(cols.Select(NormalizeColumn), StringComparer.Ordinal); _guarded = null; return this; }
        public Model Guarded(params string[] cols) { _guarded = new HashSet<string>(cols.Select(NormalizeColumn), StringComparer.Ordinal); _fillable = null; return this; }
        private static string NormalizeColumn(string c) => (c ?? "").Trim().Trim('"', '`', '[', ']').ToLowerInvariant();
        public Model Hidden(params string[] cols) { foreach (var c in cols) _hidden.Add(c); return this; }
        public Model Cast(string col, string type) { _casts[col] = type.ToLowerInvariant(); return this; }
        public Model SoftDeletes(bool enabled = true) { SoftDeletesEnabled = enabled; return this; }
        public Model LiveChannel(string channel) { LiveChannelName = channel; return this; }

        public Model HasMany(string name, Model target, string foreignKey, string localKey = "id")
        {
            _relations[name] = new RelationSpec("hasMany", target, foreignKey, localKey);
            return this;
        }

        public Model HasOne(string name, Model target, string foreignKey, string localKey = "id")
        {
            _relations[name] = new RelationSpec("hasOne", target, foreignKey, localKey);
            return this;
        }

        public Model BelongsTo(string name, Model target, string foreignKey, string ownerKey = "id")
        {
            _relations[name] = new RelationSpec("belongsTo", target, foreignKey, ownerKey);
            return this;
        }

        private Query BaseQuery()
        {
            var q = Table(TableName, _connName);
            if (SoftDeletesEnabled) q.WhereNull("deleted_at");
            return q;
        }

        private Dictionary<string, object?> FilterMassAssignment(Dictionary<string, object?> input)
        {
            if (_fillable is null && _guarded is null)
                throw new InvalidOperationException($"Model '{TableName}' is closed for mass assignment; call .Fillable(...) or .Guarded(...) first.");
            var outMap = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var kv in input)
            {
                string norm = NormalizeColumn(kv.Key);
                if (_fillable is not null && !_fillable.Contains(norm)) continue;
                if (_guarded is not null && _guarded.Contains(norm)) continue;
                outMap[kv.Key] = kv.Value;
            }
            return outMap;
        }

        private Dictionary<string, object?> HydrateRow(Dictionary<string, object?> row)
        {
            var outMap = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var kv in row)
            {
                if (_hidden.Contains(kv.Key)) continue;
                object? val = kv.Value;
                if (val is not null && _casts.TryGetValue(kv.Key, out var cast))
                {
                    val = cast switch
                    {
                        "int" => Convert.ToInt32(val, CultureInfo.InvariantCulture),
                        "bool" => val is bool b ? b : Convert.ToInt64(val, CultureInfo.InvariantCulture) != 0,
                        "double" or "float" => Convert.ToDouble(val, CultureInfo.InvariantCulture),
                        "json" => val is string js ? LynJson.Parse(js) : val,
                        _ => val
                    };
                }
                outMap[kv.Key] = val;
            }
            return outMap;
        }

        public List<Dictionary<string, object?>> All(params string[] withRelations)
        {
            var rows = BaseQuery().Get().Select(HydrateRow).ToList();
            if (withRelations.Length > 0) EagerLoad(rows, withRelations);
            return rows;
        }

        public Dictionary<string, object?>? Find(object id, params string[] withRelations)
        {
            var row = BaseQuery().Where(PrimaryKey, id).First();
            if (row is null) return null;
            var hydrated = HydrateRow(row);
            if (withRelations.Length > 0) EagerLoad(new List<Dictionary<string, object?>> { hydrated }, withRelations);
            return hydrated;
        }

        public Dictionary<string, object?> FindOrFail(object id, params string[] withRelations) =>
            Find(id, withRelations) ?? throw new LynErrors.HttpError($"{TableName} #{id} not found", 404);

        public Dictionary<string, object?> Create(Dictionary<string, object?> data)
        {
            var filtered = FilterMassAssignment(data);
            long id = Table(TableName, _connName).Insert(filtered);
            if (!string.IsNullOrEmpty(LiveChannelName))
                Connection(_connName).Notify(LiveChannelName, new Dictionary<string, object?> { ["action"] = "create", ["id"] = id });
            return Find(id) ?? new Dictionary<string, object?>(filtered) { [PrimaryKey] = id };
        }

        public int Update(object id, Dictionary<string, object?> data)
        {
            var filtered = FilterMassAssignment(data);
            int n = BaseQuery().Where(PrimaryKey, id).Update(filtered);
            if (!string.IsNullOrEmpty(LiveChannelName))
                Connection(_connName).Notify(LiveChannelName, new Dictionary<string, object?> { ["action"] = "update", ["id"] = id });
            return n;
        }

        public int Delete(object id)
        {
            int n = SoftDeletesEnabled
                ? Table(TableName, _connName).Where(PrimaryKey, id).Update(new Dictionary<string, object?> { ["deleted_at"] = DateTime.UtcNow.ToString("O") })
                : Table(TableName, _connName).Where(PrimaryKey, id).Delete();
            if (!string.IsNullOrEmpty(LiveChannelName))
                Connection(_connName).Notify(LiveChannelName, new Dictionary<string, object?> { ["action"] = "delete", ["id"] = id });
            return n;
        }

        private void EagerLoad(List<Dictionary<string, object?>> parents, string[] relationNames)
        {
            if (parents.Count == 0) return;
            foreach (string relName in relationNames)
            {
                if (!_relations.TryGetValue(relName, out var spec)) continue;
                if (spec.Kind is "hasMany" or "hasOne")
                {
                    var ids = parents.Select(p => p.GetValueOrDefault(spec.LocalKey)).Where(v => v is not null).Distinct().ToList();
                    var children = ids.Count == 0
                        ? new List<Dictionary<string, object?>>()
                        : spec.Target.BaseQuery().WhereIn(spec.ForeignKey, ids).Get().Select(spec.Target.HydrateRow).ToList();
                    var grouped = children.GroupBy(c => Convert.ToString(c.GetValueOrDefault(spec.ForeignKey), CultureInfo.InvariantCulture) ?? "")
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                    foreach (var parent in parents)
                    {
                        string key = Convert.ToString(parent.GetValueOrDefault(spec.LocalKey), CultureInfo.InvariantCulture) ?? "";
                        grouped.TryGetValue(key, out var list);
                        parent[relName] = spec.Kind == "hasOne" ? list?.FirstOrDefault() : (object)(list ?? new List<Dictionary<string, object?>>());
                    }
                }
                else if (spec.Kind == "belongsTo")
                {
                    var fks = parents.Select(p => p.GetValueOrDefault(spec.ForeignKey)).Where(v => v is not null).Distinct().ToList();
                    var targets = fks.Count == 0
                        ? new List<Dictionary<string, object?>>()
                        : spec.Target.BaseQuery().WhereIn(spec.LocalKey, fks).Get().Select(spec.Target.HydrateRow).ToList();
                    var byId = targets.ToDictionary(
                        t => Convert.ToString(t.GetValueOrDefault(spec.LocalKey), CultureInfo.InvariantCulture) ?? "",
                        t => t,
                        StringComparer.Ordinal);
                    foreach (var parent in parents)
                    {
                        string fk = Convert.ToString(parent.GetValueOrDefault(spec.ForeignKey), CultureInfo.InvariantCulture) ?? "";
                        parent[relName] = byId.TryGetValue(fk, out var t) ? t : null;
                    }
                }
            }
        }
    }
}
