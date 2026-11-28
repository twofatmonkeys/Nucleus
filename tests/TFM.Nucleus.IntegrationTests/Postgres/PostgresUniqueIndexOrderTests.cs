namespace TFM.Nucleus.IntegrationTests.Postgres
{
    /// <summary>
    /// PostgreSQL's unique indexes are whole, not filtered to non-null keys: nulls already differ
    /// from each other there, and a filtered index serves an order only for a query that leaves
    /// the nulls out too. One made the old way, filtered, is not current: the next start replaces
    /// it.
    /// </summary>
    [Collection(PostgresCollection.Name)]
    public class PostgresUniqueIndexOrderTests(PostgresFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private const string Table = "tbl_TFM_Nucleus_IntegrationTests_IntUniqueItem";

        private const string UniqueIndexes =
            "FROM pg_index ix JOIN pg_class i ON i.oid = ix.indexrelid JOIN pg_class t ON t.oid = ix.indrelid " +
            "JOIN pg_namespace n ON n.oid = t.relnamespace " +
            $"WHERE t.relname = '{Table}' AND n.nspname = current_schema() AND ix.indisunique AND NOT ix.indisprimary AND left(i.relname, 4) <> 'CIX_'";

        private async Task<string> IndexNameAsync() =>
            (string)(await fixture.Database.ScalarAsync($"SELECT i.relname {UniqueIndexes}", Ct))!;

        private async Task<bool> IsFilteredAsync() =>
            (bool)(await fixture.Database.ScalarAsync($"SELECT bool_or(ix.indpred IS NOT NULL) {UniqueIndexes}", Ct))!;

        [Fact]
        public async Task AUniqueColumnsIndex_IsWhole_AndStillLetsSeveralRowsHoldNull()
        {
            var data = fixture.RequireManager();
            using var schema = await fixture.SchemaLockAsync();

            Assert.False(await IsFilteredAsync());
            Assert.Equal(DataProviderStatus.Ok, await fixture.Provider!.CheckSchemaIsCurrentAsync());

            var first = new IntUniqueItem { Code = null };
            var second = new IntUniqueItem { Code = null };
            await data.SaveAsync(first, Ct);
            await data.SaveAsync(second, Ct);
            Assert.Equal(2, await data.Get<IntUniqueItem>().Where(i => i.ID == first.ID || i.ID == second.ID).CountAsync(Ct));
        }

        [Fact]
        public async Task AFilteredUniqueIndex_IsNotCurrent_AndAStartReplacesIt()
        {
            fixture.RequireSettings();
            using var schema = await fixture.SchemaLockAsync();
            var index = await IndexNameAsync();
            await fixture.Database.ExecuteAsync(
                $"DROP INDEX \"{index}\"; CREATE UNIQUE INDEX \"{index}\" ON \"{Table}\" (\"Code\" ASC NULLS FIRST) WHERE \"Code\" IS NOT NULL", Ct);
            try
            {
                Assert.True(await IsFilteredAsync());
                Assert.NotEqual(DataProviderStatus.Ok, await fixture.Provider!.CheckSchemaIsCurrentAsync());

                using var stack = await fixture.StartStackAsync(_ => { });

                Assert.Equal(DataProviderStatus.Ok, stack.Provider.Status);
                Assert.False(await IsFilteredAsync());
            }
            finally
            {
                // Leave the index as every other suite expects it, whatever happened above.
                if (await IsFilteredAsync())
                    using (await fixture.StartStackAsync(_ => { })) { }
            }
        }
    }
}
