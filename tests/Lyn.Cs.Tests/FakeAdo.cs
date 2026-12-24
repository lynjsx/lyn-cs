using System.Collections;
using System.Data;
using System.Data.Common;

namespace Lyn.Cs.Tests;

/// <summary>
/// An ADO.NET connection that runs nothing: it records each command (SQL and parameter values) and answers queries
/// with the table <see cref="Answer"/> gives. The dialect tests use it in place of a PostgreSQL, MySQL or SQL Server
/// server, which the zero-dependency test suite can't have.
/// </summary>
public sealed class FakeAdoConnection : DbConnection
{
    public readonly List<(string Sql, List<object?> Params)> Log = new();
    public Func<string, DataTable?> Answer { get; set; } = _ => null;
    private ConnectionState _state = ConnectionState.Closed;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = "";
    public override string Database => "fake";
    public override string DataSource => "fake";
    public override string ServerVersion => "1.0";
    public override ConnectionState State => _state;
    public override void Open() => _state = ConnectionState.Open;
    public override void Close() => _state = ConnectionState.Closed;
    public override void ChangeDatabase(string databaseName) { }
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) { Log.Add(("BEGIN", new())); return new FakeTx(this); }
    protected override DbCommand CreateDbCommand() => new FakeCmd(this);

    public static DataTable Rows(string col, params object?[] values)
    {
        var t = new DataTable();
        t.Columns.Add(col, typeof(object));
        foreach (var v in values) t.Rows.Add(v ?? DBNull.Value);
        return t;
    }

    private sealed class FakeTx(FakeAdoConnection conn) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => conn;
        public override void Commit() => conn.Log.Add(("COMMIT", new()));
        public override void Rollback() => conn.Log.Add(("ROLLBACK", new()));
    }

    /// <summary>A command with parameters and nothing else: what the test connections share.</summary>
    public abstract class CommandBase : DbCommand
    {
        protected FakeParams Params { get; } = new();
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => Params;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParam();
    }

    private sealed class FakeCmd(FakeAdoConnection conn) : CommandBase
    {
        private void Record() => conn.Log.Add((CommandText, Params.Items.Select(p => p.Value is DBNull ? null : p.Value).ToList()));
        public override int ExecuteNonQuery() { Record(); return 1; }
        public override object? ExecuteScalar() { Record(); return null; }
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            Record();
            return (conn.Answer(CommandText) ?? new DataTable()).CreateDataReader();
        }
    }

    private sealed class FakeParam : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ParameterName { get; set; } = "";
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string SourceColumn { get; set; } = "";
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    public sealed class FakeParams : DbParameterCollection
    {
        public readonly List<DbParameter> Items = new();
        public override int Count => Items.Count;
        public override object SyncRoot => Items;
        public override int Add(object value) { Items.Add((DbParameter)value); return Items.Count - 1; }
        public override void AddRange(Array values) { foreach (var v in values) Add(v!); }
        public override void Clear() => Items.Clear();
        public override bool Contains(object value) => Items.Contains((DbParameter)value);
        public override bool Contains(string value) => Items.Any(p => p.ParameterName == value);
        public override void CopyTo(Array array, int index) => ((ICollection)Items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => Items.GetEnumerator();
        public override int IndexOf(object value) => Items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => Items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => Items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => Items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => Items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => Items.RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => Items[index];
        protected override DbParameter GetParameter(string parameterName) => Items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => Items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => Items[IndexOf(parameterName)] = value;
    }
}
