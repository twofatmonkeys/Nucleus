using Microsoft.Extensions.Configuration;
using TFM.Nucleus.Data.SQL;

namespace PortlyPrimate
{
    /// <summary>
    /// One sanctuary for the whole test process, in a SQLite file of its own that is deleted
    /// afterwards. It is built by the quick start exactly as the guide shows it.
    /// </summary>
    public sealed class SanctuaryFixture : IAsyncLifetime
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), $"portly-primate-{Guid.NewGuid():N}");
        private ServiceProvider? _provider;

        public IObjectDataManager Data => _provider!.GetRequiredService<IObjectDataManager>();

        public IObjectLog ObjectLog => _provider!.GetRequiredService<IObjectLog>();

        public async ValueTask InitializeAsync() =>
            _provider = await Registration.QuickStartAsync(Path.Combine(_folder, "sanctuary.db"));

        public async ValueTask DisposeAsync()
        {
            if (_provider is not null)
                await _provider.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
                // A file still held by the engine is left for the operating system's temp cleanup.
            }
        }
    }

    [CollectionDefinition(Name)]
    public sealed class SanctuaryCollection : ICollectionFixture<SanctuaryFixture>
    {
        public const string Name = "sanctuary";
    }

    /// <summary>Runs the guide's examples, so an example that compiles but does not work fails here.</summary>
    [Collection(SanctuaryCollection.Name)]
    public class SampleTests(SanctuaryFixture sanctuary)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private Samples Samples => new(sanctuary.Data);

        [Fact]
        public async Task TheGuideRunsFromStartToFinish()
        {
            // In the order a reader meets them: later examples read what earlier ones saved.
            var gerald = await Samples.StaticApiAsync();
            Assert.Equal("Gerald", gerald.Name);

            Assert.True(await Samples.QueriesAsync(Ct) >= 1);

            var order = await Samples.ChildCollectionsAsync(Ct);
            Assert.Equal(2, order.Lines.Count());
            Assert.Equal(360, order.Lines.First(l => l.Variety == "Cavendish").Quantity);
            Assert.Single(order.Lines.First(l => l.Variety == "Cavendish").Substitutions);

            var brenda = await Samples.LazyAndLinkedAsync(Ct);
            Assert.True(await Samples.LoadOptionsAsync(brenda.ID, Ct) >= 3);
            Assert.Equal(1, await Samples.LinkedObjectReadsAsync(brenda, Ct));
            Assert.Equal(2, await Samples.ChildQueryAsync(brenda, Ct));
            Assert.Equal(1, await Samples.NestedIncludeAsync(Ct));
            Assert.Equal(0, await Samples.RemoveChildAsync(brenda, Ct));
            var reloaded = await sanctuary.Data.LoadByIDAsync<Resident>(brenda.ID, new LoadOptions { Include = [nameof(Resident.Naps)] }, Ct);
            Assert.Empty(reloaded!.Naps);

            Assert.True(await Samples.UniqueViolationAsync(Ct));
            await Samples.WeighWithRetryAsync(gerald, new WeighIn { MonkeyName = "Gerald", WeightKg = 14.8m, Notes = "before the move" }, Ct);
            await Samples.StatementTimeoutAsync(Ct);
            Assert.Equal(1, await Samples.DeletesAsync(Ct));
            Assert.Equal(1, await Samples.SearchAsync(Ct));

            Assert.Equal(1, await Samples.MixedSaveAndStreamAsync(Ct));
            Assert.Equal("Cavendish", (await Samples.CachedAsync(Ct))!.Name);
            var weighIn = (await sanctuary.Data.LoadAsync<WeighIn>(w => w.MonkeyName == "Sir Reginald", Ct)).Single();
            Assert.Equal("no change", weighIn.Notes);

            await sanctuary.Data.SaveAsync(new GiftShopVisit { SessionId = Guid.NewGuid(), OccurredUtc = DateTimeOffset.UtcNow, Path = "/bananas", Kind = VisitKind.Purchase }, Ct);
            Assert.Equal(3, await Samples.RowReadsAsync(DateTimeOffset.UtcNow.AddDays(-1), Ct));

            var desk = new KeeperDesk(sanctuary.Data);
            await desk.WeighAsync(gerald, new WeighIn { MonkeyName = "Gerald", WeightKg = 14.6m, Notes = "Gerald: no change" }, Ct);
            Assert.Equal("Gerald", (await desk.FindAsync(gerald.ID, Ct))!.Name);

            var superseded = new WeighIn { MonkeyName = "Gerald", WeightKg = 51.1m, Notes = "typo" };
            await sanctuary.Data.SaveAsync(new ICoreObject?[] { superseded, new WeighIn { MonkeyName = "Nobody", WeightKg = 1m } }, Ct);
            Assert.Equal(1, await Samples.ReplaceWeighInAsync(superseded, Ct));
            Assert.Null(await sanctuary.Data.LoadByIDAsync<WeighIn>(superseded.ID, Ct));
            Assert.Single(await sanctuary.Data.LoadAsync<WeighIn>(w => w.Notes == "corrected", Ct));

            var (refused, reportedBy) = await Samples.ForeignKeyViolationAsync(Ct);
            Assert.True(refused);
            Assert.Null(reportedBy);
        }

        [Fact]
        public async Task TheUserProvider_SaysWhoIsSignedInAndFindsAnyoneByID()
        {
            var brenda = new SanctuaryUser(Guid.NewGuid(), "brenda@example.org", "Brenda", "Keeper", "Brenda Keeper");
            var colin = new SanctuaryUser(Guid.NewGuid(), "colin@example.org", "Colin", null, "Colin");
            var users = new SanctuaryUsers();
            users.Hire(brenda);
            users.Hire(colin);

            Assert.Null(users.Get());
            await Assert.ThrowsAsync<UserRequiredException>(() => UserSamples.WhoAsync(users, colin.ID, Ct));
            Assert.IsAssignableFrom<NucleusException>(new UserRequiredException());

            users.SignedIn = brenda;
            Assert.Equal("Hello, Brenda Keeper. Brenda Keeper read a weigh-in by Colin", await UserSamples.WhoAsync(users, colin.ID, Ct));
            Assert.EndsWith("someone who has left", await UserSamples.WhoAsync(users, Guid.NewGuid(), Ct));
        }

        [Fact]
        public async Task TheObjectLog_KeepsTheHistoryOfEachObject()
        {
            var data = sanctuary.Data;
            var mavis = new Keeper { Name = "Mavis", Email = $"mavis-{Guid.NewGuid():N}@portlyprimate.example" };
            var nightShift = new Troop { Name = "The Night Shift", Motto = "Later" };
            await data.SaveAsync(mavis, Ct);
            await data.SaveAsync(nightShift, Ct);
            var brenda = new Resident { Name = "Brenda", Keeper = mavis };
            await data.SaveAsync(brenda, Ct);
            var samples = new ObjectLogSamples(data, sanctuary.ObjectLog);

            await samples.WriteAsync(brenda, nightShift, Ct);
            await sanctuary.ObjectLog.FlushAsync(Ct);
            var history = await samples.HistoryAsync(brenda, Ct);

            Assert.True(sanctuary.ObjectLog.IsEnabled);
            Assert.Equal([ObjectLogKind.Note, ObjectLogKind.Updated, ObjectLogKind.Created], history.Select(e => e.Kind));
            Assert.Equal($"Updated {brenda}, updated Name from Brenda.", history[1].Entry);
            // [LinkWhenLogging] on Resident.Keeper puts Brenda's entries, the note included, in Mavis's history.
            var mavisHistory = await sanctuary.ObjectLog.LoadHistoryAsync(mavis, cancellationToken: Ct);
            Assert.Equal([ObjectLogKind.Note, ObjectLogKind.Updated, ObjectLogKind.Created, ObjectLogKind.Created], mavisHistory.Select(e => e.Kind));
            Assert.Equal([null, brenda.ID, brenda.ID, mavis.ID], mavisHistory.Select(e => e.ObjectID));
            Assert.Single(await sanctuary.ObjectLog.LoadHistoryAsync(nightShift, cancellationToken: Ct), e => e.Kind == ObjectLogKind.Note);
        }

        [Fact]
        public void WithoutAUserProvider_TheManagerRefusesToStart_UnlessBypassed()
        {
            ServiceCollection Register(Action<IServiceCollection> nucleus)
            {
                var services = new ServiceCollection();
                nucleus(services);
                services.AddNucleusData();
                services.AddNucleusSqliteDataProvider(o => o.Database = Path.Combine(Path.GetTempPath(), $"never-{Guid.NewGuid():N}.db"));
                return services;
            }

            // Refused before the manager is built, so the ambient runtime this process's guide uses is untouched.
            using var refusing = Register(s => s.AddNucleus()).BuildServiceProvider();
            Assert.Throws<UserProviderNotRegisteredException>(() => refusing.GetRequiredService<IObjectDataManager>());

            // Resolving a bypassing manager would publish it as the ambient runtime; the unit tests resolve one.
            using var bypassing = Register(Registration.WithoutUsers).BuildServiceProvider();
            Assert.True(bypassing.GetRequiredService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>().Value.BypassUserRegistration);
        }

        [Fact]
        public void LazyLinkReads_CanBeMadeToFail()
        {
            var services = new ServiceCollection();
            Registration.FailOnLazyLinkReads(services);
            using var provider = services.BuildServiceProvider();

            Assert.Equal(LazyLinkReadPolicy.Throw, provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>().Value.LazyLinkReads);
        }

        [Fact]
        public void TheObjectLog_CanBeTurnedOff()
        {
            var services = new ServiceCollection();
            Registration.WithoutTheObjectLog(services);
            using var provider = services.BuildServiceProvider();

            Assert.False(provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>().Value.EnableObjectLog);
            Assert.False(provider.GetRequiredService<IObjectLog>().IsEnabled);
        }

        [Fact]
        public async Task AnEnumStoredAsText_IsWrittenAndQueriedByName()
        {
            await sanctuary.Data.SaveAsync(new GiftShopSale { Method = PaymentMethod.Card, Amount = 12.5m }, Ct);

            var cards = await sanctuary.Data.Get<GiftShopSale>().Where(s => s.Method == PaymentMethod.Card).ToListAsync(Ct);
            var stored = await sanctuary.Data.Rows<GiftShopSale>(s => s.Method == PaymentMethod.Card).Select(s => s.Method).ToListAsync(Ct);

            Assert.Equal(PaymentMethod.Card, Assert.Single(cards).Method);
            Assert.Equal("Card", Assert.Single(stored).Get<string>(nameof(GiftShopSale.Method)));
        }

        [Fact]
        public async Task ABrokenRule_StopsTheSave()
        {
            var order = new BananaOrder { PlacedUtc = DateTimeOffset.UtcNow };
            order.Lines.Add(new BananaOrderLine { Variety = "Red Dacca", Quantity = 0 });

            await Assert.ThrowsAsync<InvalidOperationException>(() => sanctuary.Data.SaveAsync(order, Ct));
            Assert.Null(await sanctuary.Data.LoadByIDAsync<BananaOrder>(order.ID, Ct));
        }

        [Fact]
        public async Task ChangeNotifications_AreNotOfferedBySqlite() =>
            await Assert.ThrowsAsync<NotSupportedException>(() => Samples.ChangesAsync(sanctuary.Data, Ct));

        [Fact]
        public void OptionsLayeredAfterRegistration_ReachTheProvider()
        {
            string[] names = ["SQL_SERVER", "SQL_DATABASE", "SQL_USERNAME", "SQL_PASSWORD"];
            var before = names.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                foreach (var name in names)
                    Environment.SetEnvironmentVariable(name, name == "SQL_SERVER" ? "db01" : "sanctuary");
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddNucleus();
                Registration.Layered(services);
                using var provider = services.BuildServiceProvider();

                var database = provider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<SQLConfiguration>>().CurrentValue;

                Assert.Equal("db01", database.Server);
                Assert.Equal(3, database.RetryAttempts);
                Assert.True(database.RequireCommit);
            }
            finally
            {
                for (var i = 0; i < names.Length; i++)
                    Environment.SetEnvironmentVariable(names[i], before[i]);
            }
        }

        [Fact]
        public void TheRegistrationExamples_Register()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Nucleus:ReadOnlySchema"] = "false",
                ["Nucleus:AppName"] = "PortlyPrimate.Web",
                ["Database:Server"] = "db01",
                ["Database:Database"] = "PortlyPrimate",
                ["Database:Username"] = "sanctuary",
                ["Database:Password"] = "from-a-secret-store",
            }).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            Registration.FromConfiguration(services, configuration);
            using var provider = services.BuildServiceProvider();

            var nucleus = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>().Value;
            var database = provider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<SQLConfiguration>>().CurrentValue;

            Assert.Equal("PortlyPrimate.Web", nucleus.AppName);
            Assert.False(nucleus.ReadOnlySchema);
            Assert.Equal("db01", database.Server);
            Assert.Equal("PortlyPrimate", database.Database);

            foreach (Action<IServiceCollection> register in new Action<IServiceCollection>[]
            {
                s => Registration.SqlServer(s, "secret"), s => Registration.Postgres(s, "secret"),
                s => Registration.Sqlite(s), s => Registration.TwoDatabases(s, "secret"), Registration.RetryPolicy,
            })
            {
                var each = new ServiceCollection();
                register(each);
                Assert.Contains(each, d => d.ServiceType == typeof(IDataProvider));
            }
        }
    }
}
