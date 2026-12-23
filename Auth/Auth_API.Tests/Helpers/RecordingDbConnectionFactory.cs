using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Auth.Infrastructure.Persistence;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// Minimal ADO.NET test double that lets Dapper build a real command and
/// parameters while controlling only what comes back.
/// </summary>
/// <param name="affectedRows">What every non-query and scalar answers.</param>
/// <param name="rowFor">
/// Optional: the one row a query returns, chosen per recorded command (null
/// for none). Its public properties become the reader's columns, so an
/// anonymous object shaped like the repository's DTO is enough.
/// </param>
/// <param name="throwOn">
/// Optional: an exception to raise instead of executing a recorded command,
/// for the paths a repository takes when the database refuses a write.
/// </param>
/// <param name="affectedFor">
/// Optional: the affected-row count per recorded command, overriding
/// <paramref name="affectedRows"/> — for a method whose statements must answer
/// differently, such as a transaction whose second write loses.
/// </param>
/// <param name="scalarFor">
/// Optional: what a scalar query answers per recorded command, overriding the
/// affected-row count — for a scalar that is not a number (a nullable id), where
/// null answers "no row".
/// </param>
internal sealed class RecordingDbConnectionFactory(
    int affectedRows,
    Func<RecordedCommand, object?>? rowFor = null,
    Func<RecordedCommand, Exception?>? throwOn = null,
    Func<RecordedCommand, int>? affectedFor = null,
    Func<RecordedCommand, object?>? scalarFor = null) : IDbConnectionFactory
{
    private readonly List<RecordedCommand> _commands = [];
    private readonly List<RecordingDbTransaction> _transactions = [];

    public RecordedCommand? LastCommand { get; private set; }

    /// <summary>Every command issued, in order — for methods that issue several.</summary>
    public IReadOnlyList<RecordedCommand> Commands => _commands;

    /// <summary>The same without the named locks, for a test about the statements a lock protects.</summary>
    public IReadOnlyList<RecordedCommand> Statements =>
        [.. _commands.Where(command => command.CommandText != NamedLock.Sql)];

    /// <summary>The most recent transaction a connection handed out, if any.</summary>
    public RecordingDbTransaction? LastTransaction { get; private set; }

    /// <summary>Every transaction handed out, in order — one per connection that began one.</summary>
    public IReadOnlyList<RecordingDbTransaction> Transactions => _transactions;

    public Task<IDbConnection> CreateConnectionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IDbConnection>(new RecordingDbConnection(
            affectedRows,
            command => { _commands.Add(command); LastCommand = command; },
            transaction => { _transactions.Add(transaction); LastTransaction = transaction; },
            rowFor,
            throwOn,
            affectedFor,
            scalarFor));
    }
}

/// <summary>
/// What <c>rowFor</c> hands back for a batch that answers several result sets, read in
/// order by Dapper's QueryMultiple: one row per set, in the order the batch emits them.
/// </summary>
internal sealed record ResultSets(params object[] Rows);

/// <summary>
/// What <c>rowFor</c> hands back for a query that answers several rows of one shape, in order: one result
/// set. At least one row; a query that answers none gets null instead.
/// </summary>
internal sealed record RowSet(params object[] Rows);

/// <param name="InTransaction">
/// Whether the command carried a transaction. Dapper only enlists a command in
/// a transaction when the caller passes it explicitly, and SqlClient throws for
/// a command issued on a connection with an open transaction it was not given
/// — so a transactional method is only correct if every one of its commands
/// records true here.
/// </param>
internal sealed record RecordedCommand(
    string CommandText,
    IReadOnlyDictionary<string, object?> Parameters,
    bool InTransaction = false)
{
    /// <summary>
    /// The <see cref="DbType"/> each parameter was sent with, as Dapper set it: what decides,
    /// for one, whether a <see cref="DateTime"/> reaches SQL Server as DATETIME or DATETIME2.
    /// </summary>
    public IReadOnlyDictionary<string, DbType> ParameterTypes { get; init; } =
        new Dictionary<string, DbType>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A transaction that does nothing but remember how it ended. The double never
/// simulates a database; it lets a method that opens a transaction run to its
/// end so the commands it issued inside can be asserted on.
/// </summary>
internal sealed class RecordingDbTransaction(DbConnection connection, IsolationLevel isolationLevel) : DbTransaction
{
    public bool Committed { get; private set; }
    public bool RolledBack { get; private set; }

    public override IsolationLevel IsolationLevel => isolationLevel;
    protected override DbConnection? DbConnection => connection;

    public override void Commit() => Committed = true;
    public override void Rollback() => RolledBack = true;
}

internal sealed class RecordingDbConnection(
    int affectedRows,
    Action<RecordedCommand> record,
    Action<RecordingDbTransaction>? onTransaction = null,
    Func<RecordedCommand, object?>? rowFor = null,
    Func<RecordedCommand, Exception?>? throwOn = null,
    Func<RecordedCommand, int>? affectedFor = null,
    Func<RecordedCommand, object?>? scalarFor = null) : DbConnection
{
    private ConnectionState _state = ConnectionState.Open;

    [AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;
    public override string Database => "Recording";
    public override string DataSource => "Recording";
    public override string ServerVersion => "1";
    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) { }
    public override void Close() => _state = ConnectionState.Closed;
    public override void Open() => _state = ConnectionState.Open;
    public override Task OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Open();
        return Task.CompletedTask;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        var transaction = new RecordingDbTransaction(this, isolationLevel);
        onTransaction?.Invoke(transaction);
        return transaction;
    }

    protected override DbCommand CreateDbCommand() =>
        new RecordingDbCommand(this, affectedRows, record, rowFor, throwOn, affectedFor, scalarFor);
}

internal sealed class RecordingDbCommand(
    DbConnection connection,
    int affectedRows,
    Action<RecordedCommand> record,
    Func<RecordedCommand, object?>? rowFor,
    Func<RecordedCommand, Exception?>? throwOn,
    Func<RecordedCommand, int>? affectedFor = null,
    Func<RecordedCommand, object?>? scalarFor = null) : DbCommand
{
    private readonly RecordingDbParameterCollection _parameters = new();

    [AllowNull]
    public override string CommandText { get; set; } = string.Empty;
    public override int CommandTimeout { get; set; }
    public override CommandType CommandType { get; set; }
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    protected override DbConnection? DbConnection { get; set; } = connection;
    protected override DbParameterCollection DbParameterCollection => _parameters;
    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel() { }
    public override int ExecuteNonQuery() => Execute();
    public override void Prepare() { }
    protected override DbParameter CreateDbParameter() => new RecordingDbParameter();

    // Scalar and reader are supported so that a read path can be recorded too,
    // not only a write. A paged query runs its COUNT first and then the page, so
    // both have to answer something for the method to reach its end — and
    // LastCommand is the page, which is the one carrying the WHERE clause worth
    // asserting on. By default both return emptiness: this double exists to
    // capture the SQL Dapper builds, never to simulate a database. A test that
    // needs a repository to find a row hands one in through rowFor.
    public override object? ExecuteScalar() => scalarFor is null ? Execute() : scalarFor(Record()) ?? DBNull.Value;

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        var command = Record();
        var row = rowFor?.Invoke(command);
        if (row is ResultSets sets)
        {
            return new DataTableReader(sets.Rows.Select(TableOf).ToArray());
        }

        if (row is RowSet set)
        {
            return new DataTableReader(TableOf(set.Rows));
        }

        return new DataTableReader(row is null ? new DataTable() : TableOf(row));
    }

    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Execute());
    }

    private int Execute()
    {
        var command = Record();
        return affectedFor?.Invoke(command) ?? affectedRows;
    }

    private RecordedCommand Record()
    {
        var command = new RecordedCommand(
            CommandText,
            _parameters.Cast<DbParameter>().ToDictionary(
                parameter => parameter.ParameterName.TrimStart('@'),
                parameter => parameter.Value is DBNull ? null : parameter.Value,
                StringComparer.OrdinalIgnoreCase),
            InTransaction: DbTransaction is not null)
        {
            ParameterTypes = _parameters.Cast<DbParameter>().ToDictionary(
                parameter => parameter.ParameterName.TrimStart('@'),
                parameter => parameter.DbType,
                StringComparer.OrdinalIgnoreCase),
        };
        record(command);

        if (throwOn?.Invoke(command) is { } refusal)
        {
            throw refusal;
        }

        return command;
    }

    private static DataTable TableOf(object row) => TableOf([row]);

    private static DataTable TableOf(IReadOnlyList<object> rows)
    {
        var properties = rows[0].GetType().GetProperties();
        var table = new DataTable();
        foreach (var property in properties)
        {
            table.Columns.Add(property.Name, Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType);
        }

        foreach (var row in rows)
        {
            table.Rows.Add(properties.Select(property => property.GetValue(row) ?? DBNull.Value).ToArray());
        }

        return table;
    }
}

internal sealed class RecordingDbParameter : DbParameter
{
    public override DbType DbType { get; set; }
    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
    public override bool IsNullable { get; set; }
    [AllowNull]
    public override string ParameterName { get; set; } = string.Empty;
    public override int Size { get; set; }
    [AllowNull]
    public override string SourceColumn { get; set; } = string.Empty;
    public override bool SourceColumnNullMapping { get; set; }
    public override object? Value { get; set; }
    public override void ResetDbType() { }
}

internal sealed class RecordingDbParameterCollection : DbParameterCollection
{
    private readonly List<DbParameter> _items = [];

    public override int Count => _items.Count;
    public override object SyncRoot => ((ICollection)_items).SyncRoot;
    public override int Add(object value)
    {
        _items.Add((DbParameter)value);
        return _items.Count - 1;
    }

    public override void AddRange(Array values)
    {
        foreach (var value in values) Add(value!);
    }

    public override void Clear() => _items.Clear();
    public override bool Contains(object value) => _items.Contains((DbParameter)value);
    public override bool Contains(string value) => IndexOf(value) >= 0;
    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
    public override IEnumerator GetEnumerator() => _items.GetEnumerator();
    public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
    public override int IndexOf(string parameterName) =>
        _items.FindIndex(item => string.Equals(
            item.ParameterName.TrimStart('@'),
            parameterName.TrimStart('@'),
            StringComparison.OrdinalIgnoreCase));

    public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
    public override void Remove(object value) => _items.Remove((DbParameter)value);
    public override void RemoveAt(int index) => _items.RemoveAt(index);
    public override void RemoveAt(string parameterName)
    {
        var index = IndexOf(parameterName);
        if (index >= 0) RemoveAt(index);
    }

    protected override DbParameter GetParameter(int index) => _items[index];
    protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
    protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
    protected override void SetParameter(string parameterName, DbParameter value)
    {
        var index = IndexOf(parameterName);
        if (index >= 0) _items[index] = value;
        else _items.Add(value);
    }
}
