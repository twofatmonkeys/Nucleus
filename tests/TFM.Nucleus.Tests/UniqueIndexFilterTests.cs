using TFM.Nucleus.Data.PostgreSQL;
using TFM.Nucleus.Data.Schema;
using TFM.Nucleus.Data.SQL;
using TFM.Nucleus.Data.SQLite;

namespace TFM.Nucleus.Tests
{
    /// <summary>
    /// A unique index lets several rows hold a null. SQL Server needs a filter to non-null keys
    /// for that. PostgreSQL and SQLite do not, and use a filtered index for an order only when
    /// the query leaves the nulls out too, so their unique indexes are created whole and the
    /// schema check replaces a filtered one.
    /// </summary>
    public class UniqueIndexFilterTests
    {
        private static readonly PostgresSchemaDialect Postgres = new("public", null);
        private static readonly SqlServerSchemaDialect SqlServer = new(null);
        private static readonly SqliteSchemaDialect Sqlite = new();

        private static TableSchema Table() => new(ObjectSchema.Get<TestUniqueWidget>());

        private static List<CatalogIndex> Stored(TableSchema table, bool filtered) =>
        [
            .. table.IndexedColumns.Select(c => new CatalogIndex
            {
                TableName = table.TableName,
                IndexName = IndexNaming.ColumnIndexName(table, c),
                ColumnName = c.ColumnName,
                IsUnique = c.Unique,
                HasFilter = c.Unique && filtered,
                IsDescending = c.IndexDescending,
            }),
        ];

        [Fact]
        public void APostgresUniqueIndex_IsNotFiltered()
        {
            var table = Table();

            var sql = Postgres.CreateIndex(table, table["Code"]).Text;

            Assert.StartsWith("CREATE UNIQUE INDEX ", sql);
            Assert.DoesNotContain("WHERE", sql);
            Assert.False(Postgres.FiltersUniqueIndexes);
        }

        [Fact]
        public void ASqliteUniqueIndex_IsNotFiltered()
        {
            var table = Table();

            var sql = Sqlite.CreateIndex(table, table["Code"]).Text;

            Assert.StartsWith("CREATE UNIQUE INDEX ", sql);
            Assert.DoesNotContain("WHERE", sql);
            Assert.False(Sqlite.FiltersUniqueIndexes);
        }

        [Fact]
        public void OnSqlite_AWholeUniqueIndexIsCurrent_AndAFilteredOneIsReplaced()
        {
            var table = Table();

            var (dropWhole, createWhole) = SchemaComparer.DiffColumnIndexes(table, Stored(table, filtered: false), Sqlite);
            var (dropFiltered, createFiltered) = SchemaComparer.DiffColumnIndexes(table, Stored(table, filtered: true), Sqlite);

            Assert.Empty(dropWhole);
            Assert.Empty(createWhole);
            Assert.Equal(table.IndexedColumns.Count(c => c.Unique), dropFiltered.Count);
            Assert.Contains(createFiltered, c => c.ColumnName == "Code");
        }

        [Fact]
        public void ASqlServerUniqueIndex_StaysFilteredToNonNullKeys()
        {
            var table = Table();

            Assert.Contains("WHERE [Code] IS NOT NULL", SqlServerSchemaDialect.ColumnIndexSql(table, table["Code"]));
            Assert.True(((Data.Providers.ISchemaDialect)SqlServer).FiltersUniqueIndexes);
        }

        [Fact]
        public void OnPostgres_AWholeUniqueIndexIsCurrent_AndAFilteredOneIsReplaced()
        {
            var table = Table();

            var (dropWhole, createWhole) = SchemaComparer.DiffColumnIndexes(table, Stored(table, filtered: false), Postgres);
            var (dropFiltered, createFiltered) = SchemaComparer.DiffColumnIndexes(table, Stored(table, filtered: true), Postgres);

            Assert.Empty(dropWhole);
            Assert.Empty(createWhole);
            Assert.Equal(table.IndexedColumns.Count(c => c.Unique), dropFiltered.Count);
            Assert.Contains(createFiltered, c => c.ColumnName == "Code");
        }

        [Fact]
        public void OnSqlServer_AFilteredUniqueIndexIsCurrent_AndAWholeOneIsReplaced()
        {
            var table = Table();

            var (dropFiltered, _) = SchemaComparer.DiffColumnIndexes(table, Stored(table, filtered: true), SqlServer);
            var (dropWhole, createWhole) = SchemaComparer.DiffColumnIndexes(table, Stored(table, filtered: false), SqlServer);

            Assert.Empty(dropFiltered);
            Assert.Equal(table.IndexedColumns.Count(c => c.Unique), dropWhole.Count);
            Assert.Contains(createWhole, c => c.ColumnName == "Code");
        }
    }
}
