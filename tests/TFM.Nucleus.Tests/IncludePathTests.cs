using TFM.Nucleus.Abstractions.Interfaces;
using TFM.Nucleus.Data.Queries;
using TFM.Nucleus.Data.SQL;

namespace TFM.Nucleus.Tests
{
    /// <summary>A troop's residents are a linked collection; each has a keeper and lazy naps.</summary>
    public class IpTroop : CoreObject<IpTroop>
    {
        [DatabaseColumn] public string? Motto { get => GetValue<string>(); set => SetValue(value); }

        [LinkedBy(nameof(IpResident.TroopId))]
        public NucleusLinkedCollection<IpResident, IpTroop> Residents => GetLinkedCollection<IpResident, IpTroop>();
    }

    public class IpResident : CoreObject<IpResident>
    {
        [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn(Indexed = true)] public Guid TroopId { get => GetValue<Guid>(); set => SetValue(value); }

        [LinkedObject]
        [DatabaseColumn]
        public IpKeeper? Keeper { get => GetValue<IpKeeper>(); set => SetValue(value); }

        [RetrieveOnDemand]
        public NucleusChildCollection<IpNap, IpResident> Naps => GetChildCollection<IpNap, IpResident>();
    }

    public class IpNap : CoreChildObject<IpNap, IpResident>
    {
        [DatabaseColumn] public int Minutes { get => GetValue<int>(); set => SetValue(value); }
    }

    public class IpKeeper : CoreObject<IpKeeper>
    {
        [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }

    /// <summary>
    /// A nested include is a dotted path of steps, each a child collection, a linked collection or
    /// a [LinkedObject] of the type the step before it reaches; a select builds a linked query
    /// under the step before for each, sharing a step two paths go through.
    /// </summary>
    public class IncludePathTests
    {
        private static readonly IObjectSchema Troop = ObjectSchema.Get(typeof(IpTroop));

        [Fact]
        public void Resolve_ReadsEachStepOnTheTypeTheStepBeforeReaches()
        {
            var steps = IncludePaths.Resolve(Troop, "Residents.Keeper");

            Assert.Equal(["Residents", "Keeper"], steps.Select(s => s.Name));
            Assert.True(steps[0].IsLinkedCollection);
            Assert.True(steps[1].IsLinkedObject);
            Assert.Equal(typeof(IpKeeper), IncludePaths.Reaches(steps[1]));
            Assert.Equal(typeof(IpNap), IncludePaths.Reaches(IncludePaths.Resolve(Troop, "Residents.Naps")[1]));
        }

        [Fact]
        public void Resolve_AStepThatIsNoneOfTheThree_ThrowsNamingTheStepAndThePath()
        {
            var ex = Assert.Throws<ArgumentException>(() => IncludePaths.Resolve(Troop, "Residents.Name"));

            Assert.Contains("IpResident.Name is not", ex.Message);
            Assert.Contains("IpTroop.Residents.Name", ex.Message);
        }

        [Fact]
        public void Resolve_ASingleName_ThrowsAsANameAlwaysHas()
        {
            var ex = Assert.Throws<ArgumentException>(() => IncludePaths.Resolve(Troop, "Motto"));

            Assert.StartsWith("IpTroop.Motto is not a child collection, a linked collection or a [LinkedObject] property.", ex.Message);
            Assert.DoesNotContain("include path", ex.Message);
        }

        [Fact]
        public void IncludePath_AddsALinkedQueryUnderTheStepBefore()
        {
            var select = Select(typeof(IpTroop), typeof(IpResident), typeof(IpKeeper), typeof(IpNap));

            Assert.True(select.IncludePath("Residents.Keeper"));

            var residents = Assert.Single(select.LinkedQueries);
            Assert.Equal("Residents", residents.LinkedCollectionProperty);
            var keeper = Assert.Single(residents.LinkedQueries);
            Assert.Equal("Keeper", keeper.LinkedObjectProperty);
        }

        [Fact]
        public void IncludePath_TwoPathsThroughOneStep_ShareItsQuery()
        {
            var select = Select(typeof(IpTroop), typeof(IpResident), typeof(IpKeeper), typeof(IpNap));

            select.IncludePath("Residents.Keeper");
            select.IncludePath("Residents.Naps");
            select.IncludeLinkedCollection("Residents");

            var residents = Assert.Single(select.LinkedQueries);
            Assert.Equal(2, residents.LinkedQueries.Count);
            Assert.Contains(residents.LinkedQueries, q => q.LinkedObjectProperty == "Keeper");
            Assert.Contains(residents.LinkedQueries, q => q.ChildCollectionProperty == "Naps");
        }

        [Fact]
        public void IncludePath_ThroughAReferenceAnotherProviderStores_Throws()
        {
            var select = Select(typeof(IpTroop), typeof(IpResident), typeof(IpNap));

            var ex = Assert.Throws<InvalidQueryException>(() => select.IncludePath("Residents.Keeper"));
            Assert.Contains("IpResident.Keeper refers to IpKeeper", ex.Message);
        }

        [Fact]
        public void IncludePath_ToAChildCollectionAnotherProviderStores_IsFalse()
        {
            var select = Select(typeof(IpTroop), typeof(IpResident), typeof(IpKeeper));

            Assert.False(select.IncludePath("Residents.Naps"));
        }

        [Fact]
        public void ThenInclude_IncludesThePathFromTheRoot()
        {
            var provider = new FakeDataProvider();
            var manager = new ObjectDataManager(provider, new ObjectSchemaProvider());
            NucleusRuntime.Current = manager;

            _ = manager.Get<IpTroop>()
                .Include(t => t.Residents).ThenInclude(r => r.Keeper)
                .Include(t => t.Residents).ThenInclude(r => r.Naps)
                .Where(t => t.Motto == "why stand").ToList();

            var query = provider.CreatedQueries.OfType<FakeQuery>().First(q => q.EntityType == typeof(IpTroop));
            Assert.Equal(["Residents"], query.IncludedLinkedCollections);
            Assert.Equal(["Residents.Keeper", "Residents.Naps"], query.IncludedPaths);
        }

        private static SelectQuery Select(params Type[] stored)
        {
            var tables = stored.ToDictionary(t => t, t => new TableSchema(ObjectSchema.Get(t)));
            return new SelectQuery(SqlServerQueryRenderer.Instance, tables[stored[0]], t => tables.GetValueOrDefault(t));
        }
    }
}
