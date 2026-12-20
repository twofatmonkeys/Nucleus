using Microsoft.Extensions.Logging;
using TFM.Nucleus.Data.Providers;
using TFM.Nucleus.Data.SQLite;

namespace TFM.Nucleus.Tests
{
    // ---- Entities ------------------------------------------------------------------------------

    [Deletable]
    public class CtiKeeper : CoreObject<CtiKeeper>
    {
        [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }

    [Deletable]
    public class CtiTroop : CoreObject<CtiTroop>
    {
        [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>Kept by a key that only a [TableIndex] indexes.</summary>
        [LinkedBy(nameof(CtiMonkey.TroopId))]
        public NucleusLinkedCollection<CtiMonkey, CtiTroop> Members => GetLinkedCollection<CtiMonkey, CtiTroop>();

        [Deletable]
        public NucleusChildCollection<CtiFeeding, CtiTroop> Feedings => GetChildCollection<CtiFeeding, CtiTroop>();
    }

    [TableIndex("Troop", nameof(TroopId))]
    [TableIndex("KeeperBorn", nameof(Keeper), nameof(Born))]
    [TableIndex("MentorBorn", nameof(Mentor), nameof(Born), Unique = true)]
    [TableIndex("Carer", nameof(Carer), Unique = true)]
    [TableIndex("RegionBorn", nameof(Region), nameof(Born))]
    public class CtiMonkey : CoreObject<CtiMonkey>
    {
        [DatabaseColumn] public Guid? TroopId { get => GetValue<Guid?>(); set => SetValue(value); }

        [DatabaseColumn] public DateTime? Born { get => GetValue<DateTime?>(); set => SetValue(value); }

        /// <summary>A key a plain [TableIndex] leads with.</summary>
        [LinkedObject]
        [DatabaseColumn]
        public CtiKeeper? Keeper { get => GetValue<CtiKeeper>(); set => SetValue(value); }

        /// <summary>
        /// A key a unique [TableIndex] of two keys leads with, which cannot serve it alone where the
        /// engine filters unique indexes, and can where they hold every row.
        /// </summary>
        [LinkedObject]
        [DatabaseColumn]
        public CtiKeeper? Mentor { get => GetValue<CtiKeeper>(); set => SetValue(value); }

        /// <summary>A key a unique [TableIndex] of one key leads with.</summary>
        [LinkedObject]
        [DatabaseColumn]
        public CtiKeeper? Carer { get => GetValue<CtiKeeper>(); set => SetValue(value); }

        /// <summary>A key with no [TableIndex], which keeps its own index.</summary>
        [LinkedObject]
        [DatabaseColumn]
        public CtiKeeper? Backup { get => GetValue<CtiKeeper>(); set => SetValue(value); }

        /// <summary>Declared Indexed and led with by a [TableIndex] too.</summary>
        [DatabaseColumn(Indexed = true)] public string? Region { get => GetValue<string>(); set => SetValue(value); }
    }

    [TableIndex("ParentServed", "Parent", nameof(Served))]
    public class CtiFeeding : CoreChildObject<CtiFeeding, CtiTroop>
    {
        [DatabaseColumn] public DateTime? Served { get => GetValue<DateTime?>(); set => SetValue(value); }
    }

    /// <summary>
    /// A [TableIndex] that leads with a column serves a lookup by that column, so the column needs
    /// no index of its own: a foreign key or a child's parent column gets none, and a linked
    /// collection's key counts as indexed. A unique index of several keys does not count, because
    /// SQL Server filters it to rows whose keys are all set.
    /// </summary>
    public class CoveringTableIndexTests
    {
        private static readonly CatalogSnapshot Empty = new([], [], []);

        private static readonly Type[] Sanctuary = [typeof(CtiKeeper), typeof(CtiTroop), typeof(CtiMonkey), typeof(CtiFeeding)];

        private static (RecordingSchemaStore Store, SchemaManager Manager) Build(ISchemaDialect? dialect = null)
        {
            var store = new RecordingSchemaStore(Empty, Sanctuary) { ForeignKeys = true, Dialect = dialect ?? new SqlServerSchemaDialect(null) };
            var manager = store.Manager();
            manager.BuildSchema();
            return (store, manager);
        }

        private static ColumnSchema Column<T>(SchemaManager manager, string property) => manager.TableCache[typeof(T)][property];

        [Theory]
        [InlineData(nameof(CtiMonkey.TroopId), "Troop")]
        [InlineData(nameof(CtiMonkey.Keeper), "KeeperBorn")]
        [InlineData(nameof(CtiMonkey.Carer), "Carer")]
        [InlineData(nameof(CtiMonkey.Region), "RegionBorn")]
        [InlineData(nameof(CtiMonkey.Mentor), null)]
        [InlineData(nameof(CtiMonkey.Backup), null)]
        [InlineData(nameof(CtiMonkey.Born), null)]
        public void TheCoveringIndex_IsTheOneThatLeadsWithTheColumn_UnlessUniqueOverSeveralKeys(string property, string? index)
        {
            IObjectSchema schema = ObjectSchema.Get<CtiMonkey>();

            Assert.Equal(index, schema.GetCoveringTableIndex(schema.GetProperty(property)));
        }

        [Fact]
        public void AForeignKeyCovered_ByATableIndex_GetsNoIndexOfItsOwn()
        {
            var (_, manager) = Build();
            var keeper = Column<CtiMonkey>(manager, nameof(CtiMonkey.Keeper));

            Assert.True(keeper.HasForeignKey);
            Assert.False(keeper.HasColumnIndex);
            Assert.DoesNotContain(keeper, manager.TableCache[typeof(CtiMonkey)].IndexedColumns);
        }

        [Fact]
        public void AForeignKeyLedWithByAUniqueIndexOfOneKey_GetsNoIndexOfItsOwn()
        {
            var (_, manager) = Build();

            Assert.False(Column<CtiMonkey>(manager, nameof(CtiMonkey.Carer)).HasColumnIndex);
        }

        [Fact]
        public void AForeignKeyLedWithByAUniqueIndexOfSeveralKeys_KeepsItsOwnIndex()
        {
            var (_, manager) = Build();
            var mentor = Column<CtiMonkey>(manager, nameof(CtiMonkey.Mentor));

            Assert.True(mentor.HasForeignKey);
            Assert.True(mentor.HasColumnIndex);
        }

        [Theory]
        [InlineData(nameof(CtiMonkey.Mentor), "MentorBorn")]
        [InlineData(nameof(CtiMonkey.Keeper), "KeeperBorn")]
        [InlineData(nameof(CtiMonkey.Carer), "Carer")]
        [InlineData(nameof(CtiMonkey.Backup), null)]
        [InlineData(nameof(CtiMonkey.Born), null)]
        public void WhereUniqueIndexesHoldEveryRow_AUniqueIndexOfSeveralKeys_CoversItsFirstKey(string property, string? index)
        {
            IObjectSchema schema = ObjectSchema.Get<CtiMonkey>();

            Assert.Equal(index, schema.GetCoveringTableIndex(schema.GetProperty(property), uniqueIndexesFiltered: false));
        }

        public static TheoryData<string> WholeUniqueIndexDialects => ["SQLite", "PostgreSQL"];

        private static ISchemaDialect WholeUniqueIndexDialect(string name) =>
            name == "SQLite" ? new SqliteSchemaDialect() : new TFM.Nucleus.Data.PostgreSQL.PostgresSchemaDialect("public", null);

        [Theory]
        [MemberData(nameof(WholeUniqueIndexDialects))]
        public void OnAnEngineWhoseUniqueIndexesHoldEveryRow_AForeignKeyLedWithByAUniqueIndexOfSeveralKeys_GetsNoIndexOfItsOwn(string engine)
        {
            var (_, manager) = Build(WholeUniqueIndexDialect(engine));
            var mentor = Column<CtiMonkey>(manager, nameof(CtiMonkey.Mentor));

            Assert.True(mentor.HasForeignKey);
            Assert.Equal("MentorBorn", mentor.CoveringTableIndex);
            Assert.False(mentor.HasColumnIndex);
            Assert.True(Column<CtiMonkey>(manager, nameof(CtiMonkey.Backup)).HasColumnIndex);
        }

        [Fact]
        public void AForeignKeyNoTableIndexLeadsWith_KeepsItsOwnIndex()
        {
            var (_, manager) = Build();

            Assert.True(Column<CtiMonkey>(manager, nameof(CtiMonkey.Backup)).HasColumnIndex);
        }

        [Fact]
        public void AChildsParentColumnCovered_ByATableIndex_GetsNoIndexOfItsOwn()
        {
            var (_, manager) = Build();
            var parent = Column<CtiFeeding>(manager, "Parent");

            Assert.True(parent.Indexed);
            Assert.Equal("ParentServed", parent.CoveringTableIndex);
            Assert.False(parent.HasColumnIndex);
        }

        [Fact]
        public void ALinkedCollectionKey_OnlyATableIndexIndexes_IsAccepted()
        {
            IObjectSchema schema = ObjectSchema.Get<CtiTroop>();
            var members = schema.LinkedCollectionProperties.Single();

            Assert.Equal(nameof(CtiMonkey.TroopId), schema.GetLinkedCollectionKey(members).Name);
        }

        [Fact]
        public void TheLinkedCollectionKeysForeignKey_IsCoveredToo()
        {
            var (_, manager) = Build();
            var troop = Column<CtiMonkey>(manager, nameof(CtiMonkey.TroopId));

            Assert.True(troop.HasForeignKey);
            Assert.False(troop.HasColumnIndex);
        }

        [Fact]
        public void ADeclaredIndexATableIndexLeadsWithToo_IsKept_AndWarnedOf()
        {
            var (store, manager) = Build();

            Assert.True(Column<CtiMonkey>(manager, nameof(CtiMonkey.Region)).HasColumnIndex);
            var warning = Assert.Single(store.Logged, l => l.Level == LogLevel.Warning && l.Message.Contains("RegionBorn"));
            Assert.Contains("CtiMonkey.Region", warning.Message);
        }

        [Fact]
        public void ACoveredColumnsOldIndex_IsDroppedByTheSync()
        {
            var (_, manager) = Build();
            var table = manager.TableCache[typeof(CtiMonkey)];
            var keeper = Column<CtiMonkey>(manager, nameof(CtiMonkey.Keeper));
            var dialect = new SqlServerSchemaDialect(null);
            var name = SchemaComparer.PhysicalIndexName(table, keeper, dialect);
            List<CatalogIndex> existing =
                [new() { TableName = dialect.PhysicalName(table.TableName), IndexName = name, ColumnName = keeper.ColumnName, KeyOrdinal = 1 }];

            var (drop, create) = SchemaComparer.DiffColumnIndexes(table, existing, dialect);

            Assert.Contains(name, drop);
            Assert.DoesNotContain(keeper, create);
        }
    }
}
