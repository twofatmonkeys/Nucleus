namespace TFM.Nucleus.IntegrationTests.Postgres
{
    /// <summary>
    /// A key that takes no action on a delete is written RESTRICT on PostgreSQL: it refuses the
    /// same deletes, and PostgreSQL checks it with one statement for each deleted row where
    /// NO ACTION takes two. A key made the old way is not current: the next start replaces it.
    /// </summary>
    [Collection(PostgresCollection.Name)]
    public class PostgresRestrictKeyTests(PostgresFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private const string Table = "tbl_TFM_Nucleus_IntegrationTests_IntRosterLine";
        private const string Key = $"FK_{Table}_Parent";

        private const string KeyFilter =
            $"FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE c.conname = '{Key}' AND n.nspname = current_schema()";

        private Task<object?> DeleteActionAsync() => fixture.Database.ScalarAsync($"SELECT c.confdeltype::text {KeyFilter}", Ct);

        [Fact]
        public async Task AKeyThatTakesNoAction_Restricts()
        {
            fixture.RequireSettings();
            using var schema = await fixture.SchemaLockAsync();

            Assert.Equal("r", await DeleteActionAsync());
            Assert.Equal(DataProviderStatus.Ok, await fixture.Provider!.CheckSchemaIsCurrentAsync());
        }

        [Fact]
        public async Task AKeyMadeAsNoAction_IsNotCurrent_AndAStartReplacesIt()
        {
            fixture.RequireSettings();
            using var schema = await fixture.SchemaLockAsync();
            var definition = (string)(await fixture.Database.ScalarAsync($"SELECT pg_get_constraintdef(c.oid) {KeyFilter}", Ct))!;
            Assert.Contains(" ON DELETE RESTRICT", definition);
            await fixture.Database.ExecuteAsync(
                $"ALTER TABLE \"{Table}\" DROP CONSTRAINT \"{Key}\"; " +
                $"ALTER TABLE \"{Table}\" ADD CONSTRAINT \"{Key}\" {definition.Replace(" ON DELETE RESTRICT", "")}", Ct);
            try
            {
                Assert.Equal("a", await DeleteActionAsync());
                Assert.NotEqual(DataProviderStatus.Ok, await fixture.Provider!.CheckSchemaIsCurrentAsync());

                using var stack = await fixture.StartStackAsync(_ => { });

                Assert.Equal(DataProviderStatus.Ok, stack.Provider.Status);
                Assert.Equal("r", await DeleteActionAsync());
            }
            finally
            {
                // Leave the key as every other suite expects it, whatever happened above.
                if (await DeleteActionAsync() is not "r")
                    using (await fixture.StartStackAsync(_ => { })) { }
            }
        }
    }
}
