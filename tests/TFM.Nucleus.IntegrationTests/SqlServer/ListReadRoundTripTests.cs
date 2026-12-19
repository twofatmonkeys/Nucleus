namespace TFM.Nucleus.IntegrationTests.SqlServer
{
    /// <summary>
    /// A list read sends its rows' query, its child queries and its included queries as one
    /// command, read as result sets, which is the round trip the guide promises. ToListAsync once
    /// streamed, sending each child and included query as a command of its own before the rows.
    /// A stream still does, because it cannot hold the rows back to read the child result sets
    /// after them.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class ListReadRoundTripTests(SqlServerFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task ToListAsync_WithAnIncludeAndItsChildren_SendsOneCommand()
        {
            await WithNoteAsync(async (manager, name) =>
            {
                using var recorder = new SqlCommandRecorder();
                var loaded = await manager.Get<IntRosterNote>().Include(n => n.Roster).Where(n => n.Text == name).ToListAsync(Ct);

                Assert.Single(Reads(recorder));
                Assert.Equal(2, Assert.Single(loaded).Roster!.Lines.Count);
            });
        }

        [Fact]
        public async Task ToArrayAsync_WithAnIncludeAndItsChildren_SendsOneCommand()
        {
            await WithNoteAsync(async (manager, name) =>
            {
                using var recorder = new SqlCommandRecorder();
                var loaded = await manager.Get<IntRosterNote>().Include(n => n.Roster).Where(n => n.Text == name).ToArrayAsync(Ct);

                Assert.Single(Reads(recorder));
                Assert.Equal(2, Assert.Single(loaded).Roster!.Lines.Count);
            });
        }

        [Fact]
        public async Task ToListAsync_OfATypeWithChildren_SendsOneCommand()
        {
            await WithNoteAsync(async (manager, name) =>
            {
                using var recorder = new SqlCommandRecorder();
                var loaded = await manager.Get<IntRoster>().Where(r => r.Name == name).ToListAsync(Ct);

                Assert.Single(Reads(recorder));
                Assert.Equal(2, Assert.Single(loaded).Lines.Count);
            });
        }

        [Fact]
        public async Task ToListAsync_WithNestedIncludes_SendsOneCommand()
        {
            var manager = fixture.RequireManager();
            var name = $"rt-{Guid.NewGuid():N}";
            using var recorder = new SqlCommandRecorder();

            // Seven linked queries below the batches: payments, their methods and the methods'
            // banks, their attempts and the attempts' banks.
            await manager.Get<IntNestBatch>()
                .Include(b => b.Payments).ThenInclude(p => p.Method).ThenInclude(m => m.Bank)
                .Include(b => b.Payments).ThenInclude(p => p.Attempts).ThenInclude(a => a.Bank)
                .Where(b => b.Name == name).ToListAsync(Ct);

            var read = Assert.Single(Reads(recorder));
            Assert.Contains("IntNestBank", read);
        }

        [Fact]
        public async Task AStream_SendsEachLinkedQueryAsACommandOfItsOwn()
        {
            await WithNoteAsync(async (manager, name) =>
            {
                using var recorder = new SqlCommandRecorder();
                var streamed = new List<IntRosterNote>();
                await foreach (var note in manager.Get<IntRosterNote>().Include(n => n.Roster).Where(n => n.Text == name).AsAsyncEnumerable().WithCancellation(Ct))
                    streamed.Add(note);

                // The lines' breaks, the rosters' lines, the rosters, then the notes. A list read of
                // the same query is one command.
                Assert.Equal(4, Reads(recorder).Count);
                Assert.Equal(2, Assert.Single(streamed).Roster!.Lines.Count);
            });
        }

        private static List<string> Reads(SqlCommandRecorder recorder) =>
            [.. recorder.Commands.Where(c => c.Contains("SELECT", StringComparison.OrdinalIgnoreCase))];

        private async Task WithNoteAsync(Func<IObjectDataManager, string, Task> test)
        {
            var manager = fixture.RequireManager();
            var name = $"rt-{Guid.NewGuid():N}";
            var roster = new IntRoster { Name = name };
            roster.Lines.Add(new IntRosterLine { Code = $"{name}-a", Hours = 4 });
            roster.Lines.Add(new IntRosterLine { Code = $"{name}-b", Hours = 6 });
            await manager.SaveAsync(roster, Ct);
            await manager.SaveAsync(new IntRosterNote { Text = name, Roster = roster }, Ct);
            try
            {
                await test(manager, name);
            }
            finally
            {
                await manager.DeleteWhereAsync<IntRosterNote>(n => n.Text == name, Ct);
                await manager.DeleteWhereAsync<IntRoster>(r => r.Name == name, Ct);
            }
        }
    }
}
