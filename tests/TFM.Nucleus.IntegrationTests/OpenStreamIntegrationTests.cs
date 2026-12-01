using System.Linq.Expressions;
using TFM.Nucleus.Abstractions.Interfaces;
using TFM.Nucleus.Data.Providers;

namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// A stream holds its context's connection until it is read to its end or disposed, and
    /// nothing else runs on that connection meanwhile: not on the context, and not on another
    /// context of its transaction. The refusal is the same on every engine and leaves the
    /// transaction as it was. Before, each driver answered for itself: one engine ran a read
    /// beside the stream, one reported the misuse as a failure of the database, and a save
    /// failed on all of them with an exception of the driver.
    /// </summary>
    public abstract class OpenStreamIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        public enum Operation
        {
            Save,
            Load,
            Stream,
            Delete,
        }

        public static TheoryData<bool, Operation> Cases
        {
            get
            {
                var cases = new TheoryData<bool, Operation>();
                foreach (var operation in Enum.GetValues<Operation>())
                {
                    cases.Add(true, operation);
                    cases.Add(false, operation);
                }
                return cases;
            }
        }

        private static Expression<Func<IntHardItem, bool>> Named(string name) => i => i.Name!.StartsWith(name);

        private static async Task<string> SeedAsync(ObjectDataManager manager, int count)
        {
            var name = $"open-stream-{Guid.NewGuid():N}";
            await manager.SaveAsync(Enumerable.Range(0, count).Select(i => new IntHardItem { Name = $"{name}-{i}" }).ToList(), Ct);
            return name;
        }

        private static Task CleanUpAsync(ObjectDataManager manager, string name) =>
            manager.DeleteWhereAsync(Named(name), Ct);

        private IAsyncEnumerable<StreamingRow> StreamOf(IDataContext context, string name) =>
            context.StreamAsync(fixture.Provider!.ParseSelectExpression<IntHardItem>(Named(name)), Ct);

        private async Task RunAsync(IDataContext context, string name, Operation operation)
        {
            switch (operation)
            {
                case Operation.Save:
                    await context.SaveAsync(new IntHardItem { Name = $"{name}-refused" }, Ct);
                    break;
                case Operation.Load:
                    _ = await context.LoadAsync(Named(name));
                    break;
                case Operation.Stream:
                    await foreach (var _ in StreamOf(context, name)) { }
                    break;
                case Operation.Delete:
                    await context.DeleteWhereAsync(Named(name), Ct);
                    break;
            }
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task WhileAStreamIsOpen_TheContextRefusesAnythingElse_AndTheStreamGoesOn(bool transactional, Operation operation)
        {
            var manager = fixture.RequireManager();
            var name = await SeedAsync(manager, 3);
            try
            {
                await using var context = await fixture.Provider!.CreateContextAsync(
                    transactional ? ContextOptions.Transactional : ContextOptions.Default, Ct);
                var rows = 0;

                await foreach (var _ in StreamOf(context, name))
                {
                    rows++;
                    var refused = await Assert.ThrowsAsync<DataContextException>(() => RunAsync(context, name, operation));
                    Assert.Equal(DataContextErrorKind.StreamOpen, refused.Kind);
                }

                Assert.Equal(3, rows);
                await context.CommitAsync(Ct);
                Assert.Equal(3, (await manager.LoadAsync(Named(name), Ct)).Count());
            }
            finally
            {
                await CleanUpAsync(manager, name);
            }
        }

        [Fact]
        public async Task ARefusal_LeavesTheTransaction_AndTheContextWorksOnceTheStreamEnds()
        {
            var manager = fixture.RequireManager();
            var name = await SeedAsync(manager, 3);
            try
            {
                await using (var context = await fixture.Provider!.CreateContextAsync(ContextOptions.Transactional, Ct))
                {
                    // Stopped at its first row: leaving the loop disposes the stream.
                    await foreach (var _ in StreamOf(context, name))
                    {
                        await Assert.ThrowsAsync<DataContextException>(() => RunAsync(context, name, Operation.Save));
                        break;
                    }

                    await context.SaveAsync(new IntHardItem { Name = $"{name}-after" }, Ct);
                    Assert.Equal(4, (await context.LoadAsync(Named(name))).Count());
                    await context.CommitAsync(Ct);
                }

                Assert.Equal(4, (await manager.LoadAsync(Named(name), Ct)).Count());
            }
            finally
            {
                await CleanUpAsync(manager, name);
            }
        }

        [Fact]
        public async Task AStreamOnOneContextOfATree_HoldsTheOthers()
        {
            var manager = fixture.RequireManager();
            var name = await SeedAsync(manager, 2);
            try
            {
                await using var root = await fixture.Provider!.CreateContextAsync(ContextOptions.Transactional, Ct);
                var childOptions = new ContextOptions { UseTransaction = true, Parent = root };
                await using (var child = await fixture.Provider.CreateContextAsync(childOptions, Ct))
                {
                    await foreach (var _ in StreamOf(child, name))
                    {
                        var onRoot = await Assert.ThrowsAsync<DataContextException>(() => RunAsync(root, name, Operation.Load));
                        Assert.Equal(DataContextErrorKind.StreamOpen, onRoot.Kind);
                        var opened = await Assert.ThrowsAsync<DataContextException>(
                            async () => await fixture.Provider.CreateContextAsync(childOptions, Ct));
                        Assert.Equal(DataContextErrorKind.StreamOpen, opened.Kind);
                    }
                    await foreach (var _ in StreamOf(root, name))
                    {
                        var onChild = await Assert.ThrowsAsync<DataContextException>(() => RunAsync(child, name, Operation.Save));
                        Assert.Equal(DataContextErrorKind.StreamOpen, onChild.Kind);
                    }
                    await child.CommitAsync(Ct);
                }
                await root.CommitAsync(Ct);
            }
            finally
            {
                await CleanUpAsync(manager, name);
            }
        }

        [Fact]
        public async Task AnotherContext_RunsBesideTheStream()
        {
            var manager = fixture.RequireManager();
            var name = await SeedAsync(manager, 3);
            try
            {
                await using var context = await fixture.Provider!.CreateContextAsync(ContextOptions.Default, Ct);
                var loaded = 0;

                await foreach (var _ in StreamOf(context, name))
                    loaded += (await manager.LoadAsync(Named(name), Ct)).Count();

                Assert.Equal(9, loaded);
            }
            finally
            {
                await CleanUpAsync(manager, name);
            }
        }
    }
}
