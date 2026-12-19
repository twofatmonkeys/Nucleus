using System.Linq.Expressions;

namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// Nested includes end to end: <c>ThenInclude</c> and dotted <c>LoadOptions.Include</c> paths
    /// load what an included collection or reference holds, at any depth, with the rows. Each test
    /// changes the stored rows once the read returns (renames every bank and method, adds a
    /// payment to every batch and an attempt to every payment), so anything read lazily after it
    /// would show the change; everything the read included shows the rows as they were.
    /// </summary>
    public abstract class NestedIncludeIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private const string Changed = "-changed";

        [Fact]
        public async Task ALinkedCollection_ThenAReference_LoadsTheMembersAndWhatTheyReferTo()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var batches = await manager.Get<IntNestBatch>()
                    .Include(b => b.Payments).ThenInclude(p => p.Method)
                    .Where(b => b.Name!.StartsWith(name)).ToListAsync(Ct);

                await ChangeStoredRowsAsync(manager, name);
                Assert.Equal(2, batches.Count);
                AssertPaymentsAsSeeded(batches);
                AssertMethodsAsSeeded(Payments(batches));
                AssertNothingChanged(batches);
            });
        }

        [Fact]
        public async Task ALinkedCollection_ThenALazyCollection_LoadsTheMembersAndTheirChildren()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var batches = await manager.Get<IntNestBatch>()
                    .Include(b => b.Payments).ThenInclude(p => p.Attempts)
                    .Where(b => b.Name!.StartsWith(name)).ToListAsync(Ct);

                await ChangeStoredRowsAsync(manager, name);
                AssertPaymentsAsSeeded(batches);
                AssertAttemptsAsSeeded(Payments(batches), readBanks: false);
                AssertNothingChanged(batches);
            });
        }

        [Fact]
        public async Task ALazyCollection_ThenAReference_LoadsTheChildrenAndWhatTheyReferTo()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var payments = await manager.Get<IntNestPayment>()
                    .Include(p => p.Attempts).ThenInclude(a => a.Bank)
                    .Where(p => p.Code!.StartsWith(name)).ToListAsync(Ct);

                await ChangeStoredRowsAsync(manager, name);
                Assert.Equal(4, payments.Count);
                AssertAttemptsAsSeeded(payments, readBanks: true);
                AssertNothingChanged(payments);
            });
        }

        [Fact]
        public async Task AReference_ThenAReference_LoadsBoth()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var payments = await manager.Get<IntNestPayment>()
                    .Include(p => p.Method).ThenInclude(m => m.Bank)
                    .Where(p => p.Code!.StartsWith(name)).ToListAsync(Ct);

                await ChangeStoredRowsAsync(manager, name);
                AssertMethodsAsSeeded(payments, readBanks: true);
                AssertNothingChanged(payments);
            });
        }

        [Fact]
        public async Task ThreeLevels_AndTwoPathsThroughOneStep_LoadEverythingOnce()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var batches = (await manager.Get<IntNestBatch>()
                    .Include(b => b.Payments).ThenInclude(p => p.Method).ThenInclude(m => m.Bank)
                    .Include(b => b.Payments).ThenInclude(p => p.Attempts).ThenInclude(a => a.Bank)
                    .Where(b => b.Name!.StartsWith(name)).ToListAsync(Ct))
                    .OrderBy(b => b.Name).ToList();

                await ChangeStoredRowsAsync(manager, name);
                AssertPaymentsAsSeeded(batches);
                // Both paths reach the same payments: one query for them, so each holds its method
                // and its attempts, and a method two payments refer to is one instance.
                AssertMethodsAsSeeded(Payments(batches), readBanks: true);
                AssertAttemptsAsSeeded(Payments(batches), readBanks: true);
                Assert.Same(First(batches[0]).Method, First(batches[1]).Method);
                AssertNothingChanged(batches);
            });
        }

        [Fact]
        public async Task ADottedPath_InLoadOptions_IncludesEveryStep()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                Expression<Func<IntNestBatch, bool>> mine = b => b.Name!.StartsWith(name);
                var batches = await manager.LoadAsync(mine, new LoadOptions { Include = ["Payments.Method.Bank"] }, Ct);

                await ChangeStoredRowsAsync(manager, name);
                AssertPaymentsAsSeeded(batches);
                AssertMethodsAsSeeded(Payments(batches), readBanks: true);
                AssertNothingChanged(batches);
            });
        }

        [Fact]
        public async Task APage_LoadsTheNestedRowsOfThatPage()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                Expression<Func<IntNestBatch, bool>> mine = b => b.Name!.StartsWith(name);
                var page = await manager.LoadPagedAsync(1, 1, mine, new LoadOptions { Include = ["Payments.Method"] }, Ct);

                await ChangeStoredRowsAsync(manager, name);
                var batch = Assert.Single(page);
                Assert.Equal(2, page.TotalCount);
                AssertPaymentsAsSeeded(page);
                Assert.All(batch.Payments, p => Assert.Equal(batch.ID, p.BatchId));
                AssertMethodsAsSeeded(batch.Payments);
            });
        }

        [Fact]
        public async Task TheFirstRow_LoadsItsNestedRows()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var batch = await manager.Get<IntNestBatch>()
                    .Include(b => b.Payments).ThenInclude(p => p.Method)
                    .Where(b => b.Name!.StartsWith(name)).OrderBy(b => b.Name).FirstAsync(Ct);

                await ChangeStoredRowsAsync(manager, name);
                Assert.Equal($"{name}-0", batch.Name);
                AssertPaymentsAsSeeded([batch]);
                AssertMethodsAsSeeded(batch.Payments);
            });
        }

        [Fact]
        public async Task AStream_LoadsTheNestedRowsOfEveryRow()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                Expression<Func<IntNestBatch, bool>> mine = b => b.Name!.StartsWith(name);
                var batches = new List<IntNestBatch>();
                await foreach (var batch in manager.LoadStreamAsync(mine, new LoadOptions { Include = ["Payments.Method", "Payments.Attempts"] }, Ct))
                    batches.Add(batch);

                await ChangeStoredRowsAsync(manager, name);
                Assert.Equal(2, batches.Count);
                AssertPaymentsAsSeeded(batches);
                AssertMethodsAsSeeded(Payments(batches));
                AssertAttemptsAsSeeded(Payments(batches), readBanks: false);
            });
        }

        [Fact]
        public async Task AReadByID_LoadsItsNestedRows()
        {
            await WithBatchesAsync(async (manager, name) =>
            {
                var firstName = $"{name}-0";
                var id = (await manager.Get<IntNestBatch>().Where(b => b.Name == firstName).FirstAsync(Ct)).ID;

                var found = await manager.Get<IntNestBatch>().Include(b => b.Payments).ThenInclude(p => p.Method).FindAsync(id, Ct);
                var loaded = await manager.LoadByIDAsync<IntNestBatch>(id, new LoadOptions { Include = ["Payments.Attempts"] }, Ct);

                await ChangeStoredRowsAsync(manager, name);
                AssertPaymentsAsSeeded([found!, loaded!]);
                AssertMethodsAsSeeded(found!.Payments);
                AssertAttemptsAsSeeded(loaded!.Payments, readBanks: false);
            });
        }

        [Fact]
        public async Task AStepThatIsNotACollectionOrAReference_Throws_NamingThePath()
        {
            var manager = fixture.RequireManager();
            Expression<Func<IntNestBatch, bool>> none = b => b.Name == "none";

            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                manager.LoadAsync(none, new LoadOptions { Include = ["Payments.Code"] }, Ct));
            Assert.Contains("IntNestPayment.Code", ex.Message);
            Assert.Contains("IntNestBatch.Payments.Code", ex.Message);
        }

        [Fact]
        public async Task APathThroughAnExcludedCollection_Throws()
        {
            var manager = fixture.RequireManager();
            Expression<Func<IntNestPayment, bool>> none = p => p.Code == "none";

            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                manager.LoadAsync(none, new LoadOptions { Exclude = ["Attempts"], Include = ["Attempts.Bank"] }, Ct));
            Assert.Contains("both excluded and included", ex.Message);
        }

        // ---- Seeding and checking ----------------------------------------------------------------

        /// <summary>
        /// Two batches, named <c>{name}-0</c> and <c>{name}-1</c>, of two payments each: the first
        /// paying by card and the second by transfer, each method at a bank of its own, with one
        /// and two attempts at the transfer's bank. Runs <paramref name="check"/>, then removes
        /// what the test wrote.
        /// </summary>
        private async Task WithBatchesAsync(Func<ObjectDataManager, string, Task> check)
        {
            var manager = fixture.RequireManager();
            var name = $"ni-{Guid.NewGuid():N}";
            var cardBank = new IntNestBank { Name = $"{name}-card-bank" };
            var transferBank = new IntNestBank { Name = $"{name}-transfer-bank" };
            await manager.SaveAsync<IntNestBank>([cardBank, transferBank], Ct);
            try
            {
                var card = new IntNestMethod { Name = $"{name}-card", Bank = cardBank };
                var transfer = new IntNestMethod { Name = $"{name}-transfer", Bank = transferBank };
                await manager.SaveAsync<IntNestMethod>([card, transfer], Ct);
                var batches = new[] { new IntNestBatch { Name = $"{name}-0" }, new IntNestBatch { Name = $"{name}-1" } };
                await manager.SaveAsync<IntNestBatch>(batches, Ct);
                var payments = new List<IntNestPayment>();
                foreach (var batch in batches)
                    for (var i = 0; i < 2; i++)
                    {
                        var payment = new IntNestPayment { Code = $"{batch.Name}-p{i}", BatchId = batch.ID, Method = i == 0 ? card : transfer };
                        for (var a = 0; a <= i; a++)
                            payment.Attempts.Add(new IntNestAttempt { Sequence = a, Bank = transferBank });
                        payments.Add(payment);
                    }
                await manager.SaveAsync<IntNestPayment>(payments, Ct);
                await check(manager, name);
            }
            finally
            {
                await manager.DeleteWhereAsync<IntNestPayment>(p => p.Code!.StartsWith(name), Ct);
                await manager.DeleteWhereAsync<IntNestBatch>(b => b.Name!.StartsWith(name), Ct);
                await manager.DeleteWhereAsync<IntNestMethod>(m => m.Name!.StartsWith(name), Ct);
                await manager.DeleteWhereAsync<IntNestBank>(b => b.Name!.StartsWith(name), Ct);
            }
        }

        /// <summary>
        /// Renames every bank and method, adds a payment to every batch and an attempt to every
        /// payment, so a read made now differs from the read made before in every place.
        /// </summary>
        private static async Task ChangeStoredRowsAsync(ObjectDataManager manager, string name)
        {
            var banks = await manager.Get<IntNestBank>().Where(b => b.Name!.StartsWith(name)).ToListAsync(Ct);
            banks.ForEach(b => b.Name += Changed);
            await manager.SaveAsync<IntNestBank>(banks, Ct);
            var methods = await manager.Get<IntNestMethod>().Where(m => m.Name!.StartsWith(name)).ToListAsync(Ct);
            methods.ForEach(m => m.Name += Changed);
            await manager.SaveAsync<IntNestMethod>(methods, Ct);
            var payments = await manager.Get<IntNestPayment>().Include(p => p.Attempts).Where(p => p.Code!.StartsWith(name)).ToListAsync(Ct);
            foreach (var payment in payments)
                payment.Attempts.Add(new IntNestAttempt { Sequence = 99 });
            await manager.SaveAsync<IntNestPayment>(payments, Ct);
            var batches = await manager.Get<IntNestBatch>().Where(b => b.Name!.StartsWith(name)).ToListAsync(Ct);
            await manager.SaveAsync<IntNestPayment>([.. batches.Select(b => new IntNestPayment { Code = $"{b.Name}-late", BatchId = b.ID })], Ct);
        }

        private static IEnumerable<IntNestPayment> Payments(IEnumerable<IntNestBatch> batches) => batches.SelectMany(b => b.Payments);

        private static IntNestPayment First(IntNestBatch batch) => batch.Payments.Single(p => p.Code!.EndsWith("-p0"));

        /// <summary>Each batch holds its two payments, and not the one added after the read.</summary>
        private static void AssertPaymentsAsSeeded(IEnumerable<IntNestBatch> batches) =>
            Assert.All(batches, batch =>
            {
                Assert.Equal([$"{batch.Name}-p0", $"{batch.Name}-p1"], batch.Payments.Select(p => p.Code).Order());
                Assert.All(batch.Payments, p => Assert.Equal(batch.ID, p.BatchId));
            });

        /// <summary>Each payment holds its method as it was named, and with <paramref name="readBanks"/> the method's bank.</summary>
        private static void AssertMethodsAsSeeded(IEnumerable<IntNestPayment> payments, bool readBanks = false) =>
            Assert.All(payments, payment =>
            {
                var kind = payment.Code!.EndsWith("-p0") ? "card" : "transfer";
                Assert.EndsWith($"-{kind}", payment.Method!.Name);
                if (readBanks)
                    Assert.EndsWith($"-{kind}-bank", payment.Method.Bank!.Name);
            });

        /// <summary>Each payment holds its attempts, and not the one added after the read; with <paramref name="readBanks"/>, their bank.</summary>
        private static void AssertAttemptsAsSeeded(IEnumerable<IntNestPayment> payments, bool readBanks) =>
            Assert.All(payments, payment =>
            {
                Assert.True(payment.Attempts.IsLoaded);
                Assert.Equal(payment.Code!.EndsWith("-p0") ? [0] : [0, 1], payment.Attempts.Select(a => a.Sequence).Order());
                if (readBanks)
                    Assert.All(payment.Attempts, a => Assert.EndsWith("-transfer-bank", a.Bank!.Name));
            });

        /// <summary>Nothing a read loaded is changed by loading it.</summary>
        private static void AssertNothingChanged(IEnumerable<IntNestBatch> batches)
        {
            Assert.All(batches, b => Assert.Empty(((ICoreObject)b).ChangedProperties));
            AssertNothingChanged(Payments(batches));
        }

        private static void AssertNothingChanged(IEnumerable<IntNestPayment> payments) =>
            Assert.All(payments, p =>
            {
                Assert.Empty(((ICoreObject)p).ChangedProperties);
                if (p.Attempts.IsLoaded)
                    Assert.All(p.Attempts, a => Assert.Empty(((ICoreObject)a).ChangedProperties));
            });
    }
}
