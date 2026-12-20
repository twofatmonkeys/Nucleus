using TFM.Nucleus.Data.Providers;
using TFM.Nucleus.Testing;

namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// The xunit v3 shim over one <see cref="NucleusTestDatabase"/> from TFM.Nucleus.Testing: boots
    /// the full stack once for the collection and turns "not configured" into a dynamic skip, so
    /// `dotnet test` passes on machines without a test database (CI included). Every neutral suite
    /// is an abstract class run once per provider by a sealed subclass in that provider's collection.
    /// </summary>
    public abstract class DatabaseFixture(NucleusTestDatabase database) : IAsyncLifetime
    {
        private NucleusTestStack? _stack;

        /// <summary>The provider's test database: settings, stacks, locks and raw statements.</summary>
        public NucleusTestDatabase Database { get; } = database;

        public NucleusTestDatabaseSettings? Settings => Database.Settings;
        public IDataProvider? Provider => _stack?.Provider;

        /// <summary>
        /// The stack's manager as the concrete class: this suite tests ObjectDataManager itself,
        /// including members a consumer does not reach through IObjectDataManager.
        /// </summary>
        public ObjectDataManager? Manager => (ObjectDataManager?)_stack?.Manager;

        /// <summary>The warnings and errors the shared stack has logged.</summary>
        public CapturingLoggerProvider? Log => _stack?.Log;

        /// <summary>The provider, in skip messages and lock names.</summary>
        public string ProviderName => Database.ProviderName;

        public async ValueTask InitializeAsync()
        {
            if (!Database.IsConfigured)
                return;
            // Booting a stack allocates heavily (the schema compare, the catalog read). When the
            // benchmarks run it waits for the benchmark lock, so it never lands inside another
            // provider's measurement, which counts every allocation in the process.
            using var quiet = TFM.Nucleus.TestSupport.Benchmarking.BenchmarkSettings.Enabled
                ? await TFM.Nucleus.TestSupport.Benchmarking.BenchmarkLock.AcquireAsync()
                : null;
            _stack = await Database.StartSharedStackAsync();
        }

        /// <summary>A second stack on the same database with its options changed by <paramref name="configure"/>.</summary>
        public Task<NucleusTestStack> StartStackAsync(Action<RelationalProviderOptions> configure)
        {
            RequireSettings();
            return Database.StartStackAsync(configure);
        }

        /// <summary>
        /// A second stack on the same database with its provider's options changed by
        /// <paramref name="configure"/> and Nucleus's by <paramref name="nucleus"/>.
        /// </summary>
        public Task<NucleusTestStack> StartStackAsync(Action<RelationalProviderOptions>? configure, Action<NucleusOptions> nucleus)
        {
            RequireSettings();
            return Database.StartStackAsync(configure, nucleus);
        }

        /// <summary>
        /// A second stack on the same database whose only provider is rooted at
        /// <paramref name="rootType"/>, so its options (a naming policy, say) touch no table but
        /// those of the entities under that root.
        /// </summary>
        public Task<NucleusTestStack> StartRootedStackAsync(Type rootType, Action<RelationalProviderOptions> configure)
        {
            RequireSettings();
            return Database.StartRootedStackAsync(rootType, configure);
        }

        public ValueTask DisposeAsync()
        {
            _stack?.Dispose();
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        /// <summary>Returns the settings, or dynamically skips the calling test when unconfigured.</summary>
        public NucleusTestDatabaseSettings RequireSettings()
        {
            Assert.SkipWhen(!Database.IsConfigured, Database.SkipReason ?? "");
            return Database.RequireSettings();
        }

        /// <summary>Returns the initialized manager, or dynamically skips when unconfigured.</summary>
        public ObjectDataManager RequireManager()
        {
            RequireSettings();
            return Manager!;
        }

        /// <summary>
        /// Deletes the <see cref="IntWidget"/> rows whose name starts with <paramref name="prefix"/>.
        /// IntWidget is not [Deletable], because a test checks that its delete is refused, so a test
        /// that writes widgets cleans up with a statement of its own. Widgets left behind pile up
        /// in the shared database, and a load whose condition scans the table slows with them.
        /// </summary>
        internal Task DeleteWidgetsAsync(string prefix, CancellationToken token) =>
            Database.ExecuteAsync(
                $"{Database.DeleteAllSql(NucleusEntityTable.For(typeof(IntWidget)).TableName)} WHERE \"Name\" LIKE '{prefix}%'", token);

        /// <summary>The cross-process lock of a suite that resets its tables, per provider.</summary>
        internal Task<NucleusTestLock> LockAsync(string suite) => Database.LockAsync(suite);

        /// <summary>The cross-process lock over the database's schema, per provider. Not reentrant.</summary>
        internal Task<NucleusTestLock> SchemaLockAsync() => Database.SchemaLockAsync();

        /// <summary>
        /// Reclaims the space that bulk inserts and deletes leave behind, so a scan reads the same
        /// pages whatever ran before it. The benchmarks call it before measuring; an engine that
        /// reclaims on its own does nothing.
        /// </summary>
        internal virtual Task SettleAsync(CancellationToken token) => Task.CompletedTask;
    }

    /// <summary>SQL Server, configured by the Nucleus:* user secrets or NUCLEUS_TEST_* environment variables.</summary>
    public sealed class SqlServerFixture() : DatabaseFixture(NucleusTestDatabase.SqlServer)
    {
        /// <summary>The SQL Server test database, typed for its SQL Server-only members.</summary>
        public SqlServerTestDatabase SqlServer => NucleusTestDatabase.SqlServer;

        /// <summary>
        /// Drops this database's cached plans, so a suite starts from the same place whatever ran
        /// before it. A plan is cached by its statement's text, and plans left by an earlier run
        /// (found or pushed out by a run on another database) once made the same save measure
        /// 150 ms or 570 ms. The warm-up round then compiles each statement once.
        /// First it rebuilds the benchmark tables' indexes, which is this engine's vacuum: SQL
        /// Server only marks a deleted row and clears it from its page in the background, so a
        /// read suite run straight after the save suite scanned 3,000 to 4,000 pages of the
        /// 270,000 rows that suite had deleted, and a read of 1,000 rows measured 71 ms, not 12.
        /// </summary>
        internal override async Task SettleAsync(CancellationToken token)
        {
            await Database.ExecuteAsync(
                "DECLARE @rebuild nvarchar(max) = N''; " +
                "SELECT @rebuild = @rebuild + N'ALTER INDEX ALL ON ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N' REBUILD; ' " +
                "FROM sys.tables WHERE name LIKE N'%[_]IntBench%'; " +
                "EXEC sp_executesql @rebuild;", token);
            await Database.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE", token);
        }

        /// <summary>A second stack on the same database with its SQL Server settings changed by <paramref name="configure"/>.</summary>
        public Task<NucleusTestStack> StartStackAsync(Action<SQLConfiguration> configure)
        {
            RequireSettings();
            return SqlServer.StartStackAsync(configure);
        }
    }

    [CollectionDefinition(Name)]
    public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
    {
        public const string Name = "SqlServer";
    }

    /// <summary>PostgreSQL, configured by the Nucleus:Postgres:* user secrets or NUCLEUS_PG_TEST_* environment variables.</summary>
    public sealed class PostgresFixture() : DatabaseFixture(NucleusTestDatabase.Postgres)
    {
        /// <summary>Dead rows stay in the heap until vacuumed, and a scan reads them.</summary>
        internal override Task SettleAsync(CancellationToken token) => Database.ExecuteAsync("VACUUM ANALYZE", token);
    }

    [CollectionDefinition(Name)]
    public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
    {
        public const string Name = "Postgres";
    }

    /// <summary>SQLite, configured by the Nucleus:Sqlite:Database user secret or NUCLEUS_SQLITE_TEST_DATABASE, a file path.</summary>
    public sealed class SqliteFixture() : DatabaseFixture(NucleusTestDatabase.Sqlite)
    {
        /// <summary>Deleted pages stay in the file, scattered, until it is vacuumed.</summary>
        internal override Task SettleAsync(CancellationToken token) => Database.ExecuteAsync("VACUUM", token);
    }

    [CollectionDefinition(Name)]
    public sealed class SqliteCollection : ICollectionFixture<SqliteFixture>
    {
        public const string Name = "Sqlite";
    }
}
