using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// The object log against the live database: what a manager save, a context, a delete and a
    /// note write, and the history read back. The suite builds a manager of its own over the
    /// shared stack's providers with the log attached, because the test stack keeps none.
    /// Every row a test creates carries a unique tag.
    /// </summary>
    public abstract class ObjectLogIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static string Tag(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

        /// <summary>A manager over the shared stack's providers that keeps the object log.</summary>
        private sealed class Logged(ServiceProvider services, ObjectDataManager manager) : IAsyncDisposable
        {
            public ObjectDataManager Manager => manager;

            public IObjectLog Log { get; } = services.GetRequiredService<IObjectLog>();

            public Task<IReadOnlyList<NucleusObjectLogging>> HistoryAsync(ICoreObject obj) =>
                Log.LoadHistoryAsync(obj, cancellationToken: Ct);

            public ValueTask DisposeAsync() => services.DisposeAsync();
        }

        private Logged StartLogged()
        {
            var shared = fixture.RequireManager();
            var services = new ServiceCollection().AddNucleus(o => o.AppName = "object-log-test").BuildServiceProvider();
            var manager = new ObjectDataManager(shared.Providers, shared.ObjectSchema, null) { ObjectLog = services.GetRequiredService<IObjectLogSink>() };
            return new Logged(services, manager);
        }

        [Fact]
        public async Task A_GraphSave_IsLogged_AndTheRootsHistoryHoldsItsChildrensChanges_NewestFirst()
        {
            await using var logged = StartLogged();
            var enclosure = new IntLogEnclosure { Name = Tag("canopy") };
            var brenda = new IntLogResident { Name = "Brenda" };
            enclosure.Residents.Add(brenda);
            enclosure.Residents.Add(new IntLogResident { Name = "Bruce" });
            await logged.Manager.SaveAsync(enclosure, Ct);
            brenda.Name = "Brenda the Bold";
            await logged.Manager.SaveAsync(enclosure, Ct);
            await logged.Log.FlushAsync(Ct);

            var history = await logged.HistoryAsync(enclosure);

            Assert.Equal(4, history.Count);
            var latest = history[0];
            Assert.Equal(ObjectLogKind.Updated, latest.Kind);
            Assert.Equal(brenda.ID, latest.ObjectID);
            Assert.Equal($"Updated {brenda}, updated Name from Brenda.", latest.Entry);
            Assert.Contains(latest.LinkedObjects, l => l.LinkedObjectID == enclosure.ID);
            Assert.Equal("object-log-test", latest.AppName);
            Assert.Equal(3, history.Count(e => e.Kind == ObjectLogKind.Created));
            Assert.Single(await logged.HistoryAsync(brenda), e => e.Kind == ObjectLogKind.Updated);
        }

        [Fact]
        public async Task A_LinkWhenLoggingReference_PutsTheChangeInTheReferencedObjectsHistory()
        {
            await using var logged = StartLogged();
            var keeper = new IntLogKeeper { Name = Tag("keeper") };
            await logged.Manager.SaveAsync(keeper, Ct);
            var enclosure = new IntLogEnclosure { Name = Tag("canopy"), Keeper = keeper };
            await logged.Manager.SaveAsync(enclosure, Ct);
            await logged.Log.FlushAsync(Ct);

            var history = await logged.HistoryAsync(keeper);

            Assert.Contains(history, e => e.ObjectID == enclosure.ID && e.Kind == ObjectLogKind.Created);
        }

        [Fact]
        public async Task A_ContextThatRollsBack_LogsNothing_AndOneThatCommits_LogsItsWork()
        {
            await using var logged = StartLogged();
            var discarded = new IntLogEnclosure { Name = Tag("discarded") };
            var kept = new IntLogEnclosure { Name = Tag("kept") };

            await using (var context = await logged.Manager.CreateContextAsync<IntLogEnclosure>(token: Ct))
            {
                await context.SaveAsync(discarded, Ct);
                await context.RollbackAsync(Ct);
            }
            await using (var context = await logged.Manager.CreateContextAsync<IntLogEnclosure>(token: Ct))
            {
                await context.SaveAsync(kept, Ct);
                await context.CommitAsync(Ct);
            }
            await logged.Log.FlushAsync(Ct);

            Assert.Empty(await logged.HistoryAsync(discarded));
            Assert.Equal(ObjectLogKind.Created, Assert.Single(await logged.HistoryAsync(kept)).Kind);
        }

        [Fact]
        public async Task A_RemovedChild_IsLoggedAsRemoved_InItsOwnersHistory()
        {
            await using var logged = StartLogged();
            var enclosure = new IntLogEnclosure { Name = Tag("canopy") };
            var bruce = new IntLogResident { Name = "Bruce" };
            enclosure.Residents.Add(bruce);
            await logged.Manager.SaveAsync(enclosure, Ct);

            enclosure.Residents.Remove(bruce);
            await logged.Manager.SaveAsync(enclosure, Ct);
            await logged.Log.FlushAsync(Ct);

            var removed = Assert.Single(await logged.HistoryAsync(enclosure), e => e.Kind == ObjectLogKind.Removed);
            Assert.Equal(bruce.ID, removed.ObjectID);
        }

        [Fact]
        public async Task A_DeleteByObject_IsLogged()
        {
            await using var logged = StartLogged();
            var enclosure = new IntLogEnclosure { Name = Tag("canopy") };
            await logged.Manager.SaveAsync(enclosure, Ct);

            await logged.Manager.DeleteAsync(enclosure, Ct);
            await logged.Log.FlushAsync(Ct);

            var history = await logged.HistoryAsync(enclosure);
            Assert.Equal([ObjectLogKind.Deleted, ObjectLogKind.Created], history.Select(e => e.Kind));
        }

        [Fact]
        public async Task A_DeleteByPredicate_LogsEachRowItRemoved()
        {
            await using var logged = StartLogged();
            var name = Tag("doomed");
            var first = new IntLogEnclosure { Name = name };
            var second = new IntLogEnclosure { Name = name };
            var spared = new IntLogEnclosure { Name = Tag("spared") };
            List<IntLogEnclosure> all = [first, second, spared];
            await logged.Manager.SaveAsync(all, Ct);

            var affected = await logged.Manager.DeleteWhereAsync<IntLogEnclosure>(e => e.Name == name, Ct);
            await logged.Log.FlushAsync(Ct);

            Assert.Equal(2, affected);
            foreach (var gone in new[] { first, second })
            {
                var deleted = (await logged.HistoryAsync(gone))[0];
                Assert.Equal(ObjectLogKind.Deleted, deleted.Kind);
                Assert.Equal(gone.ID, deleted.ObjectID);
            }
            Assert.DoesNotContain(await logged.HistoryAsync(spared), e => e.Kind == ObjectLogKind.Deleted);
        }

        [Fact]
        public async Task A_SoftDeleteByPredicate_LogsEachLiveRowItFlags()
        {
            await using var logged = StartLogged();
            var name = Tag("soft");
            var item = new IntSoftItem { Name = name };
            await logged.Manager.SaveAsync(item, Ct);

            Assert.Equal(1, await logged.Manager.DeleteWhereAsync<IntSoftItem>(x => x.Name == name, Ct));
            Assert.Equal(0, await logged.Manager.DeleteWhereAsync<IntSoftItem>(x => x.Name == name, Ct));
            await logged.Log.FlushAsync(Ct);

            // Created, then one Deleted: the second delete found no live row, so it logged nothing.
            Assert.Equal([ObjectLogKind.Deleted, ObjectLogKind.Created], (await logged.HistoryAsync(item)).Select(e => e.Kind));
        }

        [Fact]
        public async Task A_Note_ShowsInTheHistoryOfEachObjectItIsAbout()
        {
            await using var logged = StartLogged();
            var enclosure = new IntLogEnclosure { Name = Tag("canopy") };
            var keeper = new IntLogKeeper { Name = Tag("keeper") };
            await logged.Manager.SaveAsync(keeper, Ct);
            await logged.Manager.SaveAsync(enclosure, Ct);

            logged.Log.Write("Gate left open overnight.", enclosure, keeper);
            await logged.Log.FlushAsync(Ct);

            Assert.Contains(await logged.HistoryAsync(enclosure), e => e.Kind == ObjectLogKind.Note && e.Entry == "Gate left open overnight.");
            Assert.Contains(await logged.HistoryAsync(keeper), e => e.Kind == ObjectLogKind.Note);
        }

        [Fact]
        public async Task A_HistoryIsPaged()
        {
            await using var logged = StartLogged();
            var enclosure = new IntLogEnclosure { Name = Tag("canopy") };
            await logged.Manager.SaveAsync(enclosure, Ct);
            for (var i = 1; i <= 4; i++)
            {
                enclosure.Capacity = i;
                await logged.Manager.SaveAsync(enclosure, Ct);
            }
            await logged.Log.FlushAsync(Ct);

            var first = await logged.Log.LoadHistoryAsync(enclosure, pageIndex: 0, pageSize: 2, Ct);
            var third = await logged.Log.LoadHistoryAsync(enclosure, pageIndex: 2, pageSize: 2, Ct);

            Assert.Equal(2, first.Count);
            Assert.Contains("from 3", first[0].Entry);
            Assert.Equal(ObjectLogKind.Created, Assert.Single(third).Kind);
        }

        [Fact]
        public async Task A_ReadOnlySchemaWithoutTheLogTables_StartsWithTheLogOff()
        {
            fixture.RequireSettings();
            using var schema = await fixture.SchemaLockAsync();
            var entries = NucleusEntityTable.For(typeof(NucleusObjectLogging)).TableName;
            var links = NucleusEntityTable.For(typeof(NucleusObjectLogLink)).TableName;
            try
            {
                await fixture.Database.ExecuteAsync(fixture.Database.DropTableIfExistsSql(links), Ct);
                await fixture.Database.ExecuteAsync(fixture.Database.DropTableIfExistsSql(entries), Ct);

                var capture = new CapturingLoggerProvider();
                var services = new ServiceCollection();
                services.AddLogging(builder => builder.AddProvider(capture));
                services.AddNucleus(o =>
                {
                    o.ReadOnlySchema = true;
                    o.AppName = "object-log-read-only";
                });
                fixture.Database.AddProvider(services, _ => { });
                await using var built = services.BuildServiceProvider();
                var manager = new ObjectDataManager(new DataProviderRegistry(built.GetServices<IDataProvider>()), built.GetRequiredService<IObjectSchemaProvider>(), null)
                {
                    ObjectLog = built.GetRequiredService<IObjectLogSink>(),
                };

                Assert.Equal(DataProviderStatus.Ok, await manager.InitializeDataProviderAsync());
                Assert.False(built.GetRequiredService<IObjectLog>().IsEnabled);
                Assert.Contains(capture.Entries, e => e.Contains(entries));
                // The application's own data is untouched by the log being off.
                await manager.SaveAsync(new IntLogEnclosure { Name = Tag("read-only") }, Ct);
            }
            finally
            {
                // A stack that may change the schema puts the tables back.
                using var restore = await fixture.StartStackAsync(_ => { });
            }
        }
    }

    [Deletable]
    public class IntLogKeeper : CoreObject<IntLogKeeper>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }

    [Deletable]
    public class IntLogEnclosure : CoreObject<IntLogEnclosure>
    {
        [DatabaseColumn(Indexed = true)]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn]
        public int Capacity { get => GetValue<int>(); set => SetValue(value); }

        [LinkWhenLogging]
        [LinkedObject]
        [DatabaseColumn]
        public IntLogKeeper? Keeper { get => GetValue<IntLogKeeper>(); set => SetValue(value); }

        public NucleusChildCollection<IntLogResident, IntLogEnclosure> Residents => GetChildCollection<IntLogResident, IntLogEnclosure>();
    }

    public class IntLogResident : CoreChildObject<IntLogResident, IntLogEnclosure>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }
}
