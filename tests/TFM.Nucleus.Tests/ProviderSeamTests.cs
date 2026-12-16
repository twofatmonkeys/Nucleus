using Microsoft.Extensions.Logging.Abstractions;

namespace TFM.Nucleus.Tests
{
    /// <summary>
    /// Runs the neutral stack (ObjectDataManager + ObjectDataAdaptor LINQ) end-to-end against the
    /// SQL-free FakeDataProvider. If any neutral code needs SQL, these tests fail structurally.
    /// </summary>
    public class ProviderSeamTests
    {
        private static (ObjectDataManager Manager, FakeDataProvider Provider) NewManager()
        {
            var provider = new FakeDataProvider();
            var manager = new ObjectDataManager(provider, new ObjectSchemaProvider(), null);
            return (manager, provider);
        }

        private static Dictionary<string, object?> WidgetRow(Guid id, string name, int quantity) => new()
        {
            ["ID"] = id,
            ["Name"] = name,
            ["Quantity"] = quantity,
        };

        [Fact]
        public void Load_WithPredicate_MaterializesThroughFakeProvider()
        {
            var (manager, provider) = NewManager();
            var id = Guid.NewGuid();
            provider.SetupRows<TestWidget>(WidgetRow(id, "Alpha", 1), WidgetRow(Guid.NewGuid(), "Beta", 2));

            var adaptor = manager.Get<TestWidget>();
            var results = adaptor.Where(w => w.Quantity > 0).ToList();

            Assert.Equal(2, results.Count);
            Assert.Contains(results, w => w.ID == id && w.Name == "Alpha");
            var parsed = Assert.IsType<FakeQuery>(provider.CreatedQueries.Single());
            Assert.Contains(parsed.WhereParameters, p => p.Name == "Quantity" && p.Operator == Operator.GreaterThan);
        }

        [Fact]
        public async Task SaveAsync_ExecutesQueryTransactionallyAndCommits()
        {
            var (manager, provider) = NewManager();
            var widget = new TestWidget { Name = "New", Quantity = 3 };

            await manager.SaveAsync(widget);

            var context = Assert.Single(provider.Contexts);
            Assert.True(context.HasTransaction);
            var executed = Assert.IsType<FakeQuery>(Assert.Single(context.ExecutedQueries));
            Assert.Equal(FakeQueryKind.InsertAndUpdate, executed.Kind);
            Assert.Same(widget, Assert.Single(executed.Objects));
            Assert.False(context.RolledBack);
            Assert.False(widget.HasChanges);
        }

        /// <summary>
        /// The assemblies that must not know which database stores the data: the three core
        /// layers. The store packages that used to sit beside them live with the libraries whose
        /// contracts they implement, and code against these layers the same way.
        /// </summary>
        public static IEnumerable<System.Reflection.Assembly> NeutralAssemblies() =>
            new[]
            {
                typeof(IQueryParameter),                                    // TFM.Nucleus.Abstractions
                typeof(CoreObject),                                         // TFM.Nucleus
                typeof(Parameter),                                          // TFM.Nucleus.Data
            }.Select(t => t.Assembly).Distinct();

        /// <summary>Every provider package's assembly name, and the engine client it is built on.</summary>
        public static readonly string[] ProviderAssemblyNames =
            ["TFM.Nucleus.Data.SQL", "Microsoft.Data.SqlClient", "TFM.Nucleus.Data.PostgreSQL", "Npgsql",
             "TFM.Nucleus.Data.SQLite", "Microsoft.Data.Sqlite", "SQLitePCLRaw.core"];

        [Fact]
        public void NeutralAssemblies_ReferenceNoProvider()
        {
            var offenders = NeutralAssemblies()
                .SelectMany(a => a.GetReferencedAssemblies().Select(r => (Assembly: a.GetName().Name, Reference: r.Name)))
                .Where(x => ProviderAssemblyNames.Contains(x.Reference))
                .Select(x => $"{x.Assembly} references {x.Reference}")
                .ToList();

            Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
        }

        [Fact]
        public void ProviderAssemblies_DoNotReferenceEachOther()
        {
            var sqlReferences = typeof(SQLConfiguration).Assembly.GetReferencedAssemblies().Select(r => r.Name).ToList();
            var postgresReferences = typeof(TFM.Nucleus.Data.PostgreSQL.PostgresConfiguration).Assembly.GetReferencedAssemblies().Select(r => r.Name).ToList();
            var sqliteReferences = typeof(TFM.Nucleus.Data.SQLite.SqliteConfiguration).Assembly.GetReferencedAssemblies().Select(r => r.Name).ToList();

            Assert.DoesNotContain("TFM.Nucleus.Data.PostgreSQL", sqlReferences);
            Assert.DoesNotContain("Npgsql", sqlReferences);
            Assert.DoesNotContain("TFM.Nucleus.Data.SQLite", sqlReferences);
            Assert.DoesNotContain("Microsoft.Data.Sqlite", sqlReferences);
            Assert.DoesNotContain("TFM.Nucleus.Data.SQL", postgresReferences);
            Assert.DoesNotContain("Microsoft.Data.SqlClient", postgresReferences);
            Assert.DoesNotContain("TFM.Nucleus.Data.SQLite", postgresReferences);
            Assert.DoesNotContain("Microsoft.Data.Sqlite", postgresReferences);
            Assert.DoesNotContain("TFM.Nucleus.Data.SQL", sqliteReferences);
            Assert.DoesNotContain("Microsoft.Data.SqlClient", sqliteReferences);
            Assert.DoesNotContain("TFM.Nucleus.Data.PostgreSQL", sqliteReferences);
            Assert.DoesNotContain("Npgsql", sqliteReferences);
        }

        [Fact]
        public void NeutralAssemblies_ContainNoSqlText()
        {
            // Tripwire: string literals are compiled into the #US heap as UTF-16, so a raw byte
            // scan of the neutral assemblies finds any SQL-flavoured literal. Rendering belongs
            // exclusively to provider assemblies. The query model lives in TFM.Nucleus.Data, so
            // the keywords a renderer writes around it (joiners, ordering, paging, locking hints
            // and catalog names of either dialect) are markers too, and so are the names of a
            // provider's types and registration, which a neutral assembly has no reason to spell.
            string[] sqlMarkers =
            [
                "SELECT ", "INSERT INTO", "UPDATE ", "DELETE FROM", "[dbo]", "IS NULL", "WITH(NOLOCK)", "SCOPE_IDENTITY",
                " AND ", " OR ", "WHERE ", " FROM ", "ORDER BY", " ASC", " DESC", "LIKE", "ROWLOCK", "NOLOCK",
                "@@ROWCOUNT", "COUNT_BIG", "ROW_NUMBER", "COLLATE", "CONTAINS(", "OFFSET ", "LIMIT ", "RETURNING",
                "CREATE ", "DROP ", "ALTER ", "VALUES", "pg_", "information_schema", "INFORMATION_SCHEMA", "sys.", "::",
                "SqlException", "SqlClient", "PostgresException", "Npgsql", "AddNucleusSQLDataProvider", "AddNucleusSqlServer", "AddNucleusPostgres",
                "sqlite_schema", "sqlite_master", "PRAGMA", "pragma_", "SqliteException", "Microsoft.Data.Sqlite", "AddNucleusSqlite", "nucleus_like",
            ];

            var offenders = new List<string>();
            foreach (var assembly in NeutralAssemblies())
            {
                var literals = StringLiterals(assembly.Location);
                foreach (var marker in sqlMarkers)
                {
                    if (literals.Any(literal => literal.Contains(marker, StringComparison.Ordinal)))
                        offenders.Add($"{assembly.GetName().Name}: \"{marker}\"");
                }
            }

            Assert.True(offenders.Count == 0,
                $"SQL text found in neutral assemblies:{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
        }

        [Fact]
        public void TheLiteralScan_ReadsTheLiteralsTheCodeWrites() =>
            // A scan that read nothing would pass the tripwire above for any code.
            Assert.Contains("A signed-in user is required and nobody is signed in.",
                StringLiterals(typeof(UserRequiredException).Assembly.Location));

        /// <summary>
        /// Every string literal the assembly holds: its #US heap, read entry by entry. The scan used
        /// to search the whole file's bytes, which also matched metadata tables by chance (two row
        /// indices of 0x003A read as "::"); only the literals say what the code writes.
        /// </summary>
        private static List<string> StringLiterals(string path)
        {
            using var pe = new System.Reflection.PortableExecutable.PEReader(System.IO.File.OpenRead(path));
            var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            List<string> literals = [];
            // Offset 0 of the heap is the empty string; the first literal starts at 1.
            var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(1);
            while (!handle.IsNil)
            {
                literals.Add(metadata.GetUserString(handle));
                handle = System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetNextHandle(metadata, handle);
            }
            return literals;
        }
    }
}
