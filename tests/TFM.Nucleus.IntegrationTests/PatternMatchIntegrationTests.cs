namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// String predicates mean the same on every provider: Contains on a column without
    /// full-text search is a substring match that ignores case, and a wildcard in a value
    /// matches only itself.
    /// </summary>
    public abstract class PatternMatchIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task WildcardsInAValue_MatchLiterally()
        {
            var manager = fixture.RequireManager();
            var prefix = $"wc-{Guid.NewGuid():N}";
            try
            {
                await manager.SaveAsync(new List<IntBenchWidget>
                {
                    new() { Name = $"{prefix}-50%_off" },
                    new() { Name = $"{prefix}-500 boxes" },
                    new() { Name = $"{prefix}-50Xoff" },
                    new() { Name = $"{prefix}-[a]" },
                    new() { Name = $"{prefix}-a" },
                    new() { Name = $@"{prefix}-c:\temp" },
                });

                async Task<string?> Single(System.Linq.Expressions.Expression<Func<IntBenchWidget, bool>> predicate) =>
                    Assert.Single(await manager.Get<IntBenchWidget>().Where(predicate).ToListAsync(Ct)).Name;

                Assert.Equal($"{prefix}-50%_off", await Single(w => w.Name!.StartsWith($"{prefix}-50%_")));
                Assert.Equal($"{prefix}-50%_off", await Single(w => w.Name!.StartsWith(prefix) && w.Name.EndsWith("%_off")));
                Assert.Equal($"{prefix}-50%_off", await Single(w => w.Name!.StartsWith(prefix) && w.Name.Contains("0%_")));
                Assert.Equal($"{prefix}-[a]", await Single(w => w.Name!.StartsWith($"{prefix}-[a")));
                Assert.Equal($@"{prefix}-c:\temp", await Single(w => w.Name!.StartsWith(prefix) && w.Name.EndsWith(@":\temp")));
            }
            finally
            {
                await manager.DeleteWhereAsync<IntBenchWidget>(w => w.Name!.StartsWith(prefix), Ct);
            }
        }

        [Fact]
        public async Task ANegatedPattern_MatchesTheOtherRows_AndNotARowWithNoText()
        {
            var manager = fixture.RequireManager();
            var prefix = $"np-{Guid.NewGuid():N}";
            var rows = new List<IntBenchWidget>
            {
                new() { Name = $"{prefix}-alphaMIDDLEomega" },
                new() { Name = $"{prefix}-50%_off" },
                new() { Name = $"{prefix}-50Xoff" },
                new() { Name = $"{prefix}-plain" },
                new() { Name = null },
            };
            await manager.SaveAsync(rows, Ct);
            var ids = rows.Select(r => r.ID).ToList();
            var exact = $"{prefix}-PLAIN";
            try
            {
                async Task<List<string?>> Names(System.Linq.Expressions.Expression<Func<IntBenchWidget, bool>> predicate) =>
                    [.. (await manager.Get<IntBenchWidget>().Where(w => ids.Contains(w.ID)).Where(predicate).ToListAsync(Ct)).Select(w => w.Name).Order(StringComparer.Ordinal)];

                // Every negated form leaves the row with no name out, as Name != "a" does.
                Assert.Equal([$"{prefix}-50%_off", $"{prefix}-50Xoff", $"{prefix}-plain"], await Names(w => !w.Name!.Contains("middle")));
                Assert.Equal([$"{prefix}-50Xoff", $"{prefix}-alphaMIDDLEomega", $"{prefix}-plain"], await Names(w => !w.Name!.StartsWith($"{prefix}-50%")));
                Assert.Equal([$"{prefix}-alphaMIDDLEomega", $"{prefix}-plain"], await Names(w => !w.Name!.EndsWith("off")));
                Assert.Equal([$"{prefix}-50%_off", $"{prefix}-50Xoff", $"{prefix}-alphaMIDDLEomega"], await Names(w => !string.Equals(w.Name, exact, StringComparison.OrdinalIgnoreCase)));
                Assert.Equal([$"{prefix}-alphaMIDDLEomega"], await Names(w => !(w.Name!.EndsWith("off") || w.Name.Contains("plain"))));
                Assert.Equal([$"{prefix}-plain"], await Names(w => !!w.Name!.Contains("plain")));

                Assert.Equal(2, await manager.DeleteWhereAsync<IntBenchWidget>(w => ids.Contains(w.ID) && !w.Name!.EndsWith("off"), Ct));
                Assert.Equal(3, await manager.Get<IntBenchWidget>().Where(w => ids.Contains(w.ID)).CountAsync(Ct));
            }
            finally
            {
                await manager.DeleteWhereAsync<IntBenchWidget>(w => ids.Contains(w.ID), Ct);
            }
        }

        [Fact]
        public async Task ANegatedFullTextSearch_MatchesTheOtherRows_AndNotARowWithNoText()
        {
            var manager = fixture.RequireManager();
            var rows = new List<IntSearchNote>
            {
                new() { Body = "the zebrafish swims upstream" },
                new() { Body = "a quokka jumps" },
                new() { Body = "zebrafish beside a quokka" },
                new() { Body = "nothing of note" },
                new() { Body = null },
            };
            await manager.SaveAsync(rows, Ct);
            var ids = rows.Select(r => r.ID).ToList();
            try
            {
                async Task<List<string?>> Bodies(System.Linq.Expressions.Expression<Func<IntSearchNote, bool>> predicate) =>
                    [.. (await manager.Get<IntSearchNote>().Where(n => ids.Contains(n.ID)).Where(predicate).ToListAsync(Ct)).Select(n => n.Body).Order(StringComparer.Ordinal)];

                // An engine may index a row after its save commits, so wait until the search sees these.
                var found = await Bodies(n => n.Body!.Contains("zebrafish"));
                for (var waited = 0; found.Count < 2 && waited < 300; waited++)
                {
                    await Task.Delay(100, Ct);
                    found = await Bodies(n => n.Body!.Contains("zebrafish"));
                }
                Assert.Equal(["the zebrafish swims upstream", "zebrafish beside a quokka"], found);

                // The row with no text is not among the rows a negated search matches.
                Assert.Equal(["a quokka jumps", "nothing of note"], await Bodies(n => !n.Body!.Contains("zebrafish")));
                Assert.Equal(["nothing of note"], await Bodies(n => !(n.Body!.Contains("zebrafish") || n.Body.Contains("quokka"))));
                Assert.Equal(["a quokka jumps", "nothing of note", "the zebrafish swims upstream"], await Bodies(n => !(n.Body!.Contains("zebrafish") && n.Body.Contains("quokka"))));
                Assert.Equal(["the zebrafish swims upstream", "zebrafish beside a quokka"], await Bodies(n => !!n.Body!.Contains("zebrafish")));

                Assert.Equal(2, await manager.DeleteWhereAsync<IntSearchNote>(n => ids.Contains(n.ID) && !n.Body!.Contains("zebrafish"), Ct));
                Assert.Equal(3, await manager.Get<IntSearchNote>().Where(n => ids.Contains(n.ID)).CountAsync(Ct));
            }
            finally
            {
                await manager.DeleteWhereAsync<IntSearchNote>(n => ids.Contains(n.ID), Ct);
            }
        }

        [Fact]
        public async Task Contains_OnAPlainColumn_MatchesASubstring_IgnoringCase()
        {
            var manager = fixture.RequireManager();
            var prefix = $"pm-{Guid.NewGuid():N}";
            try
            {
                await manager.SaveAsync(new List<IntBenchWidget>
                {
                    new() { Name = $"{prefix}-alphaMIDDLEomega" },
                    new() { Name = $"{prefix}-nothing" },
                });

                var matched = await manager.Get<IntBenchWidget>()
                    .Where(w => w.Name!.StartsWith(prefix) && w.Name.Contains("middle"))
                    .ToListAsync(Ct);

                Assert.Equal($"{prefix}-alphaMIDDLEomega", Assert.Single(matched).Name);
            }
            finally
            {
                await manager.DeleteWhereAsync<IntBenchWidget>(w => w.Name!.StartsWith(prefix), Ct);
            }
        }
    }
}
