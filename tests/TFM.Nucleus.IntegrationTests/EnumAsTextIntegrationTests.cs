namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// An enum stored as its name (<c>EnumAsText</c>) end to end: the column holds the name, a load
    /// reads it back (a name another application wrote in any case too), a query compares names,
    /// a batch large enough for the bulk engine writes names, and a column that holds numbers is
    /// refused by the update rather than rebuilt. The table is <see cref="IntNamedPayment"/>'s.
    /// </summary>
    public abstract class EnumAsTextIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        protected DatabaseFixture Fixture { get; } = fixture;

        private static string Table => NucleusEntityTable.For(typeof(IntNamedPayment)).TableName;

        /// <summary>Replaces <paramref name="column"/> with an integer column of the same name.</summary>
        protected abstract string ReplaceWithNumberColumnSql(string table, string column);

        protected abstract string DropColumnSql(string table, string column);

        private async Task WithPaymentsAsync(Func<ObjectDataManager, string, Task> test)
        {
            var manager = Fixture.RequireManager();
            var marker = $"et-{Guid.NewGuid():N}";
            try
            {
                await manager.SaveAsync(new IntNamedPayment { Marker = marker, Kind = IntPaymentKind.Bank }, Ct);
                await manager.SaveAsync(new IntNamedPayment { Marker = marker, Kind = IntPaymentKind.Card, Refund = IntPaymentKind.Bank }, Ct);
                await manager.SaveAsync(new IntNamedPayment { Marker = marker, Kind = IntPaymentKind.Cash }, Ct);
                await test(manager, marker);
            }
            finally
            {
                await manager.DeleteWhereAsync<IntNamedPayment>(p => p.Marker == marker, Ct);
            }
        }

        [Fact]
        public async Task TheColumn_HoldsTheName_AndALoadReadsTheMember()
        {
            await WithPaymentsAsync(async (manager, marker) =>
            {
                var stored = await manager.Rows<IntNamedPayment>(p => p.Marker == marker).Select(p => p.Kind, p => p.Refund).ToListAsync(Ct);
                var loaded = await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker).ToListAsync(Ct);

                Assert.Equal(["Bank", "Card", "Cash"], stored.Select(r => r.Get<string>("Kind")).Order());
                Assert.Equal(["Bank"], stored.Select(r => r.Get<string>("Refund")).OfType<string>());
                Assert.Equal([IntPaymentKind.Bank, IntPaymentKind.Card, IntPaymentKind.Cash], loaded.Select(p => p.Kind).Order());
                Assert.Equal(IntPaymentKind.Bank, loaded.Single(p => p.Kind == IntPaymentKind.Card).Refund);
                Assert.Equal(IntPaymentKind.Card, stored.Select(r => r.Get<IntPaymentKind>("Kind")).Single(k => k == IntPaymentKind.Card));
            });
        }

        [Fact]
        public async Task AQuery_ComparesNames()
        {
            await WithPaymentsAsync(async (manager, marker) =>
            {
                IntPaymentKind[] wanted = [IntPaymentKind.Bank, IntPaymentKind.Cash];
                var refund = (IntPaymentKind?)IntPaymentKind.Bank;

                var card = await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker && p.Kind == IntPaymentKind.Card).ToListAsync(Ct);
                var notCard = await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker && p.Kind != IntPaymentKind.Card).ToListAsync(Ct);
                var either = await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker && wanted.Contains(p.Kind)).ToListAsync(Ct);
                var refunded = await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker && p.Refund == refund).ToListAsync(Ct);
                var unrefunded = await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker && p.Refund == null).ToListAsync(Ct);

                Assert.Equal(IntPaymentKind.Card, Assert.Single(card).Kind);
                Assert.Equal(2, notCard.Count);
                Assert.Equal([IntPaymentKind.Bank, IntPaymentKind.Cash], either.Select(p => p.Kind).Order());
                Assert.Equal(IntPaymentKind.Card, Assert.Single(refunded).Kind);
                Assert.Equal(2, unrefunded.Count);
            });
        }

        [Fact]
        public async Task ANameAnotherApplicationWrote_InAnyCase_IsReadAndMatched()
        {
            await WithPaymentsAsync(async (manager, marker) =>
            {
                var id = Guid.NewGuid();
                await Fixture.Database.ExecuteAsync(
                    $"INSERT INTO \"{Table}\" (\"ID\", \"Marker\", \"Kind\") VALUES ('{id}', '{marker}', 'card')", Ct);

                var loaded = await manager.LoadByIDAsync<IntNamedPayment>(id, Ct);

                Assert.Equal(IntPaymentKind.Card, loaded!.Kind);
            });
        }

        [Fact]
        public async Task ABatchForTheBulkEngine_WritesNames()
        {
            var manager = Fixture.RequireManager();
            var marker = $"eb-{Guid.NewGuid():N}";
            try
            {
                var payments = Enumerable.Range(0, 900)
                    .Select(i => new IntNamedPayment { Marker = marker, Kind = (IntPaymentKind)(i % 3 + 1), Refund = i % 2 == 0 ? IntPaymentKind.Cash : null })
                    .ToList();

                await manager.SaveAsync(payments, Ct);

                var counts = (await manager.Get<IntNamedPayment>().Where(p => p.Marker == marker).ToListAsync(Ct))
                    .GroupBy(p => p.Kind).ToDictionary(g => g.Key, g => g.Count());
                Assert.Equal(300, counts[IntPaymentKind.Bank]);
                Assert.Equal(300, counts[IntPaymentKind.Card]);
                Assert.Equal(300, counts[IntPaymentKind.Cash]);
                Assert.Equal(450, await manager.Rows<IntNamedPayment>(p => p.Marker == marker && p.Refund == IntPaymentKind.Cash).CountAsync(Ct));
            }
            finally
            {
                await manager.DeleteWhereAsync<IntNamedPayment>(p => p.Marker == marker, Ct);
            }
        }

        [Fact]
        public async Task AColumnThatHoldsNumbers_IsRefusedByTheUpdate_NotRebuilt()
        {
            Fixture.RequireSettings();
            using var schema = await Fixture.SchemaLockAsync();
            await Fixture.Database.ExecuteAsync(ReplaceWithNumberColumnSql(Table, nameof(IntNamedPayment.Refund)), Ct);
            try
            {
                var ex = await Assert.ThrowsAnyAsync<Exception>(() => Fixture.StartStackAsync(_ => { }));

                Assert.Contains("IntNamedPayment.Refund is an enum stored as its name", ex.ToString());
                Assert.Contains("holds numbers", ex.ToString());
            }
            finally
            {
                // Put the column back as text: the next start adds it in place.
                await Fixture.Database.ExecuteAsync(DropColumnSql(Table, nameof(IntNamedPayment.Refund)), Ct);
                using (await Fixture.StartStackAsync(_ => { })) { }
            }
        }
    }
}
