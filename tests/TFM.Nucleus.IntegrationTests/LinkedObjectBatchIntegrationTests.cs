namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// A reference a load did not include, read on the rows of the load: every row gets its entity
    /// from one read, rows that hold the same ID share one instance, a row since deleted reads as
    /// null, and the same holds on the asynchronous path (<c>LoadLinkAsync</c>), on a caller's
    /// context and for a [Cacheable] type. <c>GetLinkedID</c> reads the ID without the entity.
    /// SQL Server's round trips are counted in <c>SqlServer\LinkedObjectBatchRoundTripTests</c>.
    /// </summary>
    public abstract class LinkedObjectBatchIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        protected DatabaseFixture Fixture { get; } = fixture;

        /// <summary>Two keepers and five visits to them (three to the first), all marked with one marker.</summary>
        protected sealed record Seeded(string Marker, IntBatchKeeper First, IntBatchKeeper Second, IntBatchBadge Badge);

        protected static async Task<Seeded> SeedAsync(IObjectDataManager manager)
        {
            var marker = $"lb-{Guid.NewGuid():N}";
            var first = new IntBatchKeeper { Name = $"{marker}-first" };
            var second = new IntBatchKeeper { Name = $"{marker}-second" };
            var badge = new IntBatchBadge { Name = $"{marker}-badge" };
            await manager.SaveAsync(first, Ct);
            await manager.SaveAsync(second, Ct);
            await manager.SaveAsync(badge, Ct);
            IntBatchKeeper[] keepers = [first, second, first, second, first];
            foreach (var keeper in keepers)
                await manager.SaveAsync(new IntBatchVisit { Marker = marker, Keeper = keeper, Former = keeper, Badge = badge }, Ct);
            return new Seeded(marker, first, second, badge);
        }

        protected static Task CleanUpAsync(IObjectDataManager manager, Seeded seeded) => CleanUpForRoundTripsAsync(manager, seeded.Marker);

        /// <summary>The seed of <see cref="SeedAsync"/>, by its marker, for a suite of one engine.</summary>
        internal static async Task<string> SeedForRoundTripsAsync(IObjectDataManager manager) => (await SeedAsync(manager)).Marker;

        /// <summary>Deletes the visits, keepers and badges a seed made.</summary>
        internal static async Task CleanUpForRoundTripsAsync(IObjectDataManager manager, string marker)
        {
            await manager.DeleteWhereAsync<IntBatchVisit>(v => v.Marker == marker, Ct);
            await manager.DeleteWhereAsync<IntBatchKeeper>(k => k.Name!.StartsWith(marker), Ct);
            await manager.DeleteWhereAsync<IntBatchBadge>(b => b.Name!.StartsWith(marker), Ct);
        }

        private async Task WithVisitsAsync(Func<ObjectDataManager, Seeded, Task> test)
        {
            var manager = Fixture.RequireManager();
            var seeded = await SeedAsync(manager);
            try
            {
                await test(manager, seeded);
            }
            finally
            {
                await CleanUpAsync(manager, seeded);
            }
        }

        private static void AssertKeepers(IReadOnlyList<IntBatchVisit> visits, Seeded seeded, Func<IntBatchVisit, IntBatchKeeper?> read)
        {
            Assert.Equal(5, visits.Count);
            var firsts = visits.Where(v => v.GetLinkedID(x => x.Keeper) == seeded.First.ID).Select(read).ToList();
            var seconds = visits.Where(v => v.GetLinkedID(x => x.Keeper) == seeded.Second.ID).Select(read).ToList();
            Assert.Equal(3, firsts.Count);
            Assert.Equal(2, seconds.Count);
            Assert.All(firsts, k => Assert.Equal(seeded.First.Name, k!.Name));
            Assert.All(seconds, k => Assert.Equal(seeded.Second.Name, k!.Name));
            Assert.All(firsts, k => Assert.Same(firsts[0], k));
            Assert.All(seconds, k => Assert.Same(seconds[0], k));
        }

        [Fact]
        public async Task ALazyRead_OnALoadOfSeveralRows_GivesEveryRowItsEntity_OneInstancePerID()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                AssertKeepers(visits, seeded, v => v.Keeper);
                Assert.All(visits, v => Assert.Empty(((ICoreObject)v).ChangedProperties));
            });
        }

        [Fact]
        public async Task GetLinkedID_ReadsTheID_AndLeavesTheEntityUnloaded()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                Assert.Equal(3, visits.Count(v => v.GetLinkedID(x => x.Keeper) == seeded.First.ID));
                Assert.All(visits, v => Assert.IsType<Guid>(((ICoreObject)v).GetPropertyValue(nameof(IntBatchVisit.Keeper))));
            });
        }

        [Fact]
        public async Task ARowSinceDeleted_ReadsAsNull_AndTheOthersStillRead()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                var gone = new IntBatchKeeper { Name = $"{seeded.Marker}-gone" };
                await manager.SaveAsync(gone, Ct);
                var visit = (await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct))[0];
                visit.Former = gone;
                await manager.SaveAsync(visit, Ct);
                await manager.DeleteAsync(gone, Ct);

                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                Assert.Null(visits.Single(v => v.ID == visit.ID).Former);
                Assert.All(visits.Where(v => v.ID != visit.ID), v => Assert.NotNull(v.Former));
            });
        }

        [Fact]
        public async Task LoadLinkAsync_OnOneRow_ReadsEveryRowsEntity()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                var keeper = await visits[0].LoadLinkAsync(v => v.Keeper, Ct);

                Assert.Same(keeper, visits[0].Keeper);
                AssertKeepers(visits, seeded, v => v.Keeper);
            });
        }

        [Fact]
        public async Task LoadLinkAsync_OverTheRows_FillsEveryRow()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                await visits.LoadLinkAsync(v => v.Keeper, Ct);

                Assert.All(visits, v => Assert.IsType<IntBatchKeeper>(((ICoreObject)v).GetPropertyValue(nameof(IntBatchVisit.Keeper))));
                AssertKeepers(visits, seeded, v => v.Keeper);
            });
        }

        [Fact]
        public async Task OnACallersContext_TheRowsItLoads_ReadTogether()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                await using var context = await manager.CreateContextAsync<IntBatchVisit>(token: Ct);
                var visits = (await context.LoadAsync<IntBatchVisit>(v => v.Marker == seeded.Marker)).ToList();

                AssertKeepers(visits, seeded, v => v.Keeper);
                await context.CommitAsync(Ct);
            });
        }

        [Fact]
        public async Task ACachedType_IsReadFromItsCache_AsOneInstance()
        {
            await WithVisitsAsync(async (manager, seeded) =>
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                var badges = visits.Select(v => v.Badge).ToList();

                Assert.All(badges, b => Assert.Equal(seeded.Badge.Name, b!.Name));
                Assert.All(badges, b => Assert.Same(badges[0], b));
            });
        }

        [Fact]
        public async Task ATestStacksManager_LogsTheWarningToTheStack()
        {
            Fixture.RequireSettings();
            using var schema = await Fixture.SchemaLockAsync();
            using var stack = await Fixture.StartStackAsync(_ => { });
            var seeded = await SeedAsync(stack.Manager);
            try
            {
                var visits = await stack.Manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                Assert.NotNull(visits[0].Keeper);

                Assert.Contains(stack.Log.Entries, e => e.Contains("IntBatchVisit.Keeper") && e.Contains("Include"));
            }
            finally
            {
                await CleanUpAsync(stack.Manager, seeded);
            }
        }

        [Fact]
        public async Task UnderThrow_ALazyReadOnSeveralRows_IsRefused_AndAnIncludeIsNot()
        {
            await WithVisitsAsync(async (shared, seeded) =>
            {
                var manager = new ObjectDataManager(new DataProviderRegistry([Fixture.Provider!]), new ObjectSchemaProvider(),
                    options: new NucleusOptions { LazyLinkReads = LazyLinkReadPolicy.Throw });

                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);
                var ex = Assert.Throws<LinkNotIncludedException>(() => visits[0].Keeper);
                Assert.Equal(nameof(IntBatchVisit.Keeper), ex.PropertyName);
                Assert.Equal(5, ex.Rows);

                var included = await manager.Get<IntBatchVisit>().Include(v => v.Keeper).Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);
                AssertKeepers(included, seeded, v => v.Keeper);

                // A [Cacheable] type costs no query, so it is never refused.
                Assert.All(visits, v => Assert.NotNull(v.Badge));
            });
        }

        [Fact]
        public async Task ATestStackStartedUnderThrow_RefusesALazyReadOnSeveralRows()
        {
            Fixture.RequireSettings();
            using var schema = await Fixture.SchemaLockAsync();
            using var stack = await Fixture.StartStackAsync(null, o => o.LazyLinkReads = LazyLinkReadPolicy.Throw);
            var seeded = await SeedAsync(stack.Manager);
            try
            {
                var visits = await stack.Manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded.Marker).ToListAsync(Ct);

                var ex = Assert.Throws<LinkNotIncludedException>(() => visits[0].Keeper);
                Assert.Equal(5, ex.Rows);
            }
            finally
            {
                await CleanUpAsync(stack.Manager, seeded);
            }
        }
    }
}
