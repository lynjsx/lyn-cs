using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Lyn.Cs.Tests;

/// <summary>
/// An ADO.NET connection to a real PostgreSQL server through one psql process, so that the suite can check Lyn's catalogue
/// queries and transactions without a database driver. Values come as text, whole numbers as long.
/// </summary>
public sealed class PsqlConnection(string socketDir, string user) : DbConnection
{
    /// <summary>A server of this test run's own in a temporary folder: no TCP port, stopped by Dispose.</summary>
    public sealed class Server : IDisposable
    {
        private readonly Process _postgres;
        public string Dir { get; }

        private Server(Process p, string dir) => (_postgres, Dir) = (p, dir);

        /// <summary>Null when PostgreSQL's programs aren't here (or this is root, whom they refuse).</summary>
        public static Server? Start()
        {
            if (OperatingSystem.IsWindows() || Environment.UserName == "root") return null;
            var places = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Concat(Directory.Exists("/usr/lib/postgresql") ? Directory.GetDirectories("/usr/lib/postgresql").Select(d => d + "/bin") : Array.Empty<string>());
            if (places.FirstOrDefault(d => File.Exists(d + "/initdb") && File.Exists(d + "/postgres")) is not { } bin) return null;
            string dir = Directory.CreateDirectory($"/tmp/lyncs-pg-{Guid.NewGuid():N}"[..22]).FullName; // short: a socket's path is at most 103 bytes
            var init = Lyn.Util.ChildProcess.Run(new ProcessStartInfo(bin + "/initdb", $"-D {dir}/data -U lyn -A trust -E UTF8 --no-sync --locale=C"), null, TimeSpan.FromSeconds(60));
            if (init.ExitCode != 0) throw new InvalidOperationException("initdb: " + init.Stderr);
            var psi = new ProcessStartInfo(bin + "/postgres", $"-D {dir}/data -k {dir} -c listen_addresses= -c fsync=off") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            var p = Process.Start(psi)!;
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
            var server = new Server(p, dir);
            for (int i = 0; ; i++)
            {
                try { using var c = new PsqlConnection(dir, "lyn"); c.Open(); break; }
                catch (Exception e) when (e is InvalidOperationException or DbException && i < 100 && !p.HasExited) { Thread.Sleep(100); }
            }
            return server;
        }

        public void Dispose()
        {
            Lyn.Util.ChildProcess.Kill(_postgres);
            _postgres.WaitForExit(10000);
            _postgres.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    private Process? _psql;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = "";
    public override string Database => "postgres";
    public override string DataSource => socketDir;
    public override string ServerVersion => "psql";
    public override ConnectionState State => _psql is null ? ConnectionState.Closed : ConnectionState.Open;

    public override void Open()
    {
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false) };
        foreach (string a in new[] { "-c", "exec psql -X --csv -P null='<NULL>' -h \"$0\" -U \"$1\" postgres 2>&1", socketDir, user }) psi.ArgumentList.Add(a);
        psi.Environment["PGCLIENTENCODING"] = "UTF8";
        _psql = Process.Start(psi)!;
        try { Run("SELECT 1;"); }
        catch { Close(); throw; }
    }

    public override void Close()
    {
        if (_psql is null) return;
        _psql.StandardInput.Close();
        if (!_psql.WaitForExit(3000)) _psql.Kill();
        _psql.Dispose();
        _psql = null;
    }

    protected override void Dispose(bool disposing) { Close(); base.Dispose(disposing); }
    public override void ChangeDatabase(string databaseName) { }
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) { Run("BEGIN;"); return new Tx(this); }
    protected override DbCommand CreateDbCommand() => new Cmd(this);

    /// <summary>What psql writes for one command; its ERROR as an exception.</summary>
    private string Run(string sql)
    {
        string end = "--" + Guid.NewGuid().ToString("N");
        _psql!.StandardInput.Write(sql + "\n;\n\\echo " + end + "\n");
        _psql.StandardInput.Flush();
        var all = new StringBuilder();
        while (_psql.StandardOutput.ReadLine() is { } line)
        {
            if (line == end)
            {
                string text = all.ToString();
                return Regex.Match(text, @"^(?:psql: )?(?:ERROR|FATAL):  (.*)$", RegexOptions.Multiline) is { Success: true } m ? throw new Refused(m.Groups[1].Value) : text;
            }
            all.Append(line).Append('\n');
        }
        throw new InvalidOperationException("psql ended: " + all);
    }

    private static DataTable Table(string csv)
    {
        var t = new DataTable();
        List<string>? names = null;
        foreach (Match row in Regex.Matches(csv, "(?:(?:\"(?:[^\"]|\"\")*\"|[^\",\n]*)(?:,|(?=\n)))+\n"))
        {
            var cells = Regex.Matches(row.Value.TrimEnd('\n') + ",", "(\"(?:[^\"]|\"\")*\"|[^\",]*),").Select(c => c.Groups[1].Value).Select(c => c.StartsWith('"') ? c[1..^1].Replace("\"\"", "\"") : c).ToList();
            if (names is null) { names = cells; foreach (string n in names) t.Columns.Add(n, typeof(object)); }
            else t.Rows.Add(cells.Select(c => c == "<NULL>" ? DBNull.Value : c is "t" or "f" ? c == "t" : Regex.IsMatch(c, @"\A-?[0-9]{1,18}\z") ? long.Parse(c, CultureInfo.InvariantCulture) : (object)c).ToArray());
        }
        return t;
    }

    /// <summary>An error of the server, as a driver throws it.</summary>
    private sealed class Refused(string message) : DbException(message);

    private sealed class Tx(PsqlConnection conn) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => conn;
        public override void Commit() => conn.Run("COMMIT;");
        public override void Rollback() => conn.Run("ROLLBACK;");
    }

    private sealed class Cmd(PsqlConnection conn) : FakeAdoConnection.CommandBase
    {
        private string Sql() => Regex.Replace(CommandText, @"@p\d+", m => Params.Items.First(p => p.ParameterName == m.Value).Value switch
        {
            null or DBNull => "NULL",
            bool b => b ? "TRUE" : "FALSE",
            string or Guid or DateTime => "'" + Convert.ToString(Params.Items.First(p => p.ParameterName == m.Value).Value, CultureInfo.InvariantCulture)!.Replace("'", "''") + "'",
            var v => Convert.ToString(v, CultureInfo.InvariantCulture)!
        });

        public override int ExecuteNonQuery() =>
            Regex.Match(conn.Run(Sql()), @"^(?:INSERT \d+|UPDATE|DELETE|MERGE) (\d+)$", RegexOptions.Multiline) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        public override object? ExecuteScalar() => Table(conn.Run(Sql())) is { Rows.Count: > 0 } t ? t.Rows[0][0] : null;
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => Table(conn.Run(Sql())).CreateDataReader();
    }
}
