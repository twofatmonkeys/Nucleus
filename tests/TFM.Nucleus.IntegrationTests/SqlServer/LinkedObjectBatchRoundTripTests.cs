namespace TFM.Nucleus.IntegrationTests.SqlServer
{
    /// <summary>
    /// A reference read lazily on the rows of a load is read for all of them in one command, not
    /// one command a row, and read again on no row afterwards. Counted from what SqlClient sent.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class LinkedObjectBatchRoundTripTests(SqlServerFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static List<string> KeeperReads(SqlCommandRecorder recorder) =>
            [.. recorder.Commands.Where(c => c.Contains("SELECT", StringComparison.OrdinalIgnoreCase) && c.Contains(nameof(IntBatchKeeper)))];

        [Fact]
        public async Task ALazyRead_OnEveryRow_SendsOneCommandForTheReference()
        {
            var manager = fixture.RequireManager();
            var seeded = await LinkedObjectBatchIntegrationTests.SeedForRoundTripsAsync(manager);
            try
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded).ToListAsync(Ct);
                using var recorder = new SqlCommandRecorder();

                foreach (var visit in visits)
                    Assert.NotNull(visit.Keeper);
                foreach (var visit in visits)
                    Assert.NotNull(visit.Keeper);

                Assert.Single(KeeperReads(recorder));
            }
            finally
            {
                await LinkedObjectBatchIntegrationTests.CleanUpForRoundTripsAsync(manager, seeded);
            }
        }

        [Fact]
        public async Task LoadLinkAsync_OverTheRows_SendsOneCommand()
        {
            var manager = fixture.RequireManager();
            var seeded = await LinkedObjectBatchIntegrationTests.SeedForRoundTripsAsync(manager);
            try
            {
                var visits = await manager.Get<IntBatchVisit>().Where(v => v.Marker == seeded).ToListAsync(Ct);
                using var recorder = new SqlCommandRecorder();

                await visits.LoadLinkAsync(v => v.Keeper, Ct);
                Assert.All(visits, v => Assert.NotNull(v.Keeper));

                Assert.Single(KeeperReads(recorder));
            }
            finally
            {
                await LinkedObjectBatchIntegrationTests.CleanUpForRoundTripsAsync(manager, seeded);
            }
        }
    }
}
