using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Tests
{
    /// <summary>
    /// A child collection left out of its parent's load, or lazy, loads through the stack that
    /// loaded the parent, never the ambient runtime; a parent no stack loaded cannot load it.
    /// </summary>
    public class ChildCollectionStackTests
    {
        /// <summary>The stack that loaded the parent: records the loads and attaches nothing.</summary>
        private sealed class StackLoader : ILinkedObjectLoader
        {
            public int Sync;
            public int Async;

            public ICoreObject? LoadLinkedObject(Type type, Guid id) => null;

            public void LoadChildCollection(INucleusChildCollection collection)
            {
                Sync++;
                collection.AttachLoaded([]);
            }

            public Task LoadChildCollectionAsync(INucleusChildCollection collection, CancellationToken cancellationToken = default)
            {
                Async++;
                collection.AttachLoaded([]);
                return Task.CompletedTask;
            }
        }

        /// <summary>An enclosure as a load leaves it, with its residents left out or lazy.</summary>
        private static OlEnclosure Loaded(bool lazy, ILinkedObjectLoader? stack)
        {
            var enclosure = new OlEnclosure { Name = "Canopy" };
            ((ICoreObject)enclosure).CommitChanges();
            ((INucleusChildCollection)enclosure.Residents).MarkUnloaded(lazy);
            if (stack is not null)
                ((ICoreObject)enclosure).BindLinkedObjectLoader(stack);
            return enclosure;
        }

        [Fact]
        public async Task LoadAsync_GoesThroughTheParentsStack()
        {
            var stack = new StackLoader();
            var enclosure = Loaded(lazy: false, stack);

            await enclosure.Residents.LoadAsync(TestContext.Current.CancellationToken);

            Assert.Equal(1, stack.Async);
            Assert.True(enclosure.Residents.IsLoaded);
        }

        [Fact]
        public void ALazyCollectionsFirstRead_GoesThroughTheParentsStack_WhenTheLoadGaveNoLoader()
        {
            var stack = new StackLoader();
            var enclosure = Loaded(lazy: true, stack);

            Assert.Empty(enclosure.Residents);

            Assert.Equal(1, stack.Sync);
        }

        [Fact]
        public async Task AParentNoStackLoaded_CannotLoadItsCollection()
        {
            var enclosure = Loaded(lazy: false, stack: null);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => enclosure.Residents.LoadAsync(TestContext.Current.CancellationToken));

            Assert.Contains("not loaded through a manager or context", ex.Message);
            Assert.Contains("LoadChildCollectionAsync", ex.Message);
        }

        [Fact]
        public void ALazyCollectionOfAParentNoStackLoaded_ThrowsOnItsFirstRead()
        {
            var enclosure = Loaded(lazy: true, stack: null);

            var ex = Assert.Throws<InvalidOperationException>(() => enclosure.Residents.Count);

            Assert.Contains("not loaded through a manager or context", ex.Message);
        }
    }
}
