using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TFM.Nucleus.Analyzers.Tests
{
    /// <summary>
    /// The modelling analyzer over sample code compiled against the real TFM.Nucleus: what each
    /// rule reports, and what it leaves alone.
    /// </summary>
    public class ModellingAnalyzerTests
    {
        private const string Usings = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using TFM.Nucleus;
            using TFM.Nucleus.Data;
            """;

        private const string Sanctuary = """
            namespace Sanctuary
            {
                public class Keeper : CoreObject<Keeper>
                {
                    [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }
                }

                public class Owner : CoreObject<Owner>
                {
                    [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }
                }

                public class Troop : CoreObject<Troop>
                {
                    [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }

                    [LinkedBy(nameof(Monkey.TroopId))]
                    public NucleusLinkedCollection<Monkey, Troop> Members => GetLinkedCollection<Monkey, Troop>();
                }

                public class Monkey : CoreObject<Monkey>
                {
                    [DatabaseColumn] public Guid TroopId { get => GetValue<Guid>(); set => SetValue(value); }

                    [DatabaseColumn(Indexed = true)] public string? Name { get => GetValue<string>(); set => SetValue(value); }

                    public NucleusChildCollection<Nap, Monkey> Naps => GetChildCollection<Nap, Monkey>();
                }

                public class Nap : CoreChildObject<Nap, Monkey>
                {
                    [DatabaseColumn] public int Minutes { get => GetValue<int>(); set => SetValue(value); }
                }
            }
            """;

        private static readonly Lazy<MetadataReference[]> References = new(() =>
        {
            var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Append(typeof(CoreObject).Assembly.Location)
                .Append(typeof(NucleusChildCollection<,>).Assembly.Location)
                .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First());
            return [.. paths.Select(p => MetadataReference.CreateFromFile(p))];
        });

        /// <summary>The analyzer's diagnostics for the code, which must compile without errors first.</summary>
        private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code)
        {
            var tree = CSharpSyntaxTree.ParseText($"{Usings}\n{Sanctuary}\n{code}", new CSharpParseOptions(LanguageVersion.Latest),
                cancellationToken: TestContext.Current.CancellationToken);
            var compilation = CSharpCompilation.Create("Sample", [tree], References.Value,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
            return await compilation.WithAnalyzers([new ModellingAnalyzer()])
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        }

        // ---- NUC001: a reference stored as a raw Guid -------------------------------------------

        [Fact]
        public async Task AStoredGuidNamedForAnEntity_IsReported()
        {
            var diagnostics = await AnalyzeAsync("""
                namespace Sanctuary
                {
                    public class Feeding : CoreObject<Feeding>
                    {
                        [DatabaseColumn] public Guid KeeperId { get => GetValue<Guid>(); set => SetValue(value); }
                        [DatabaseColumn] public Guid? MonkeyID { get => GetValue<Guid?>(); set => SetValue(value); }
                    }
                }
                """);

            Assert.Equal(2, diagnostics.Length);
            Assert.All(diagnostics, d => Assert.Equal(ModellingAnalyzer.RawReferenceId, d.Id));
            Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
            var keeper = Assert.Single(diagnostics, d => d.GetMessage().StartsWith("Feeding.KeeperId", StringComparison.Ordinal));
            Assert.Contains("[LinkedObject] Keeper Keeper", keeper.GetMessage());
            Assert.Contains(diagnostics, d => d.GetMessage().StartsWith("Feeding.MonkeyID keeps a reference to Monkey", StringComparison.Ordinal));
        }

        [Fact]
        public async Task TheMessage_PutsNoArticleBeforeTheTypeName()
        {
            var diagnostics = await AnalyzeAsync("""
                namespace Sanctuary
                {
                    public class Licence : CoreObject<Licence>
                    {
                        [DatabaseColumn] public Guid OwnerId { get => GetValue<Guid>(); set => SetValue(value); }
                    }
                }
                """);

            Assert.Equal(
                "Licence.OwnerId keeps a reference to Owner as a raw Guid. Hold it as a [LinkedObject] Owner Owner instead, include it where a listing reads it, and read its ID with GetLinkedID.",
                Assert.Single(diagnostics).GetMessage());
        }

        [Fact]
        public async Task AGuidKeptBesideAReference_IsReported()
        {
            var diagnostics = await AnalyzeAsync("""
                namespace Sanctuary
                {
                    public class Weighing : CoreObject<Weighing>
                    {
                        [LinkedObject, DatabaseColumn] public Keeper? Scales { get => GetValue<Keeper>(); set => SetValue(value); }
                        [DatabaseColumn] public Guid ScalesId { get => GetValue<Guid>(); set => SetValue(value); }
                    }
                }
                """);

            Assert.Contains("Weighing.ScalesId keeps a reference to Keeper", Assert.Single(diagnostics).GetMessage());
        }

        [Fact]
        public async Task ALinkedCollectionsKey_AForeignKey_AnUnstoredProperty_AndAnIdOfNothing_AreNotReported()
        {
            var diagnostics = await AnalyzeAsync("""
                namespace Sanctuary
                {
                    public class Visit : CoreObject<Visit>
                    {
                        [DatabaseColumn, ForeignKey(typeof(Keeper))] public Guid? KeeperId { get => GetValue<Guid?>(); set => SetValue(value); }
                        public Guid MonkeyId { get; set; }
                        [DatabaseColumn] public Guid SessionId { get => GetValue<Guid>(); set => SetValue(value); }
                        [DatabaseColumn] public string? TroopId { get => GetValue<string>(); set => SetValue(value); }
                    }

                    public class NotAnEntity
                    {
                        public Guid KeeperId { get; set; }
                    }
                }
                """);

            // Monkey.TroopId is the key Troop.Members names, declared in the shared sanctuary.
            Assert.Empty(diagnostics);
        }

        // ---- NUC002: a collection's members saved in a loop -----------------------------------

        [Fact]
        public async Task SavingEachChild_OrEachMember_InALoop_IsReported()
        {
            var diagnostics = await AnalyzeAsync("""
                namespace Sanctuary
                {
                    public class Store(IObjectDataManager data)
                    {
                        public async Task SaveNapsAsync(Monkey monkey, CancellationToken ct)
                        {
                            foreach (var nap in monkey.Naps)
                                await nap.SaveAsync(ct);
                        }

                        public async Task SaveMembersAsync(Troop troop, CancellationToken ct)
                        {
                            foreach (var member in troop.Members)
                                await data.SaveAsync(member, ct);
                        }

                        public void SaveNaps(Monkey monkey)
                        {
                            foreach (Nap nap in monkey.Naps)
                            {
                                nap.Minutes++;
                                nap.Save();
                            }
                        }
                    }
                }
                """);

            Assert.Equal(3, diagnostics.Length);
            Assert.All(diagnostics, d => Assert.Equal(ModellingAnalyzer.MemberSavedInLoopId, d.Id));
            Assert.Contains(diagnostics, d => d.GetMessage().StartsWith("SaveAsync saves each member of monkey.Naps", StringComparison.Ordinal));
            Assert.Contains(diagnostics, d => d.GetMessage().StartsWith("SaveAsync saves each member of troop.Members", StringComparison.Ordinal));
            Assert.Contains(diagnostics, d => d.GetMessage().StartsWith("Save saves each member of monkey.Naps", StringComparison.Ordinal));
        }

        [Fact]
        public async Task SavingTheRoot_OrRowsOfAPlainList_IsNotReported()
        {
            var diagnostics = await AnalyzeAsync("""
                namespace Sanctuary
                {
                    public class Store(IObjectDataManager data)
                    {
                        public async Task SaveAsync(Monkey monkey, List<Keeper> keepers, CancellationToken ct)
                        {
                            foreach (var nap in monkey.Naps)
                                nap.Minutes++;
                            await monkey.SaveAsync(ct);

                            foreach (var keeper in keepers)
                                await keeper.SaveAsync(ct);

                            foreach (var nap in monkey.Naps)
                                await data.SaveAsync(monkey, ct);
                        }
                    }
                }
                """);

            Assert.Empty(diagnostics);
        }

        [Fact]
        public async Task ACompilationWithoutNucleus_IsLeftAlone()
        {
            var tree = CSharpSyntaxTree.ParseText("public class Keeper { public System.Guid MonkeyId { get; set; } }",
                cancellationToken: TestContext.Current.CancellationToken);
            var withoutNucleus = References.Value.Where(r => !Path.GetFileName(r.Display ?? "").StartsWith("TFM.Nucleus", StringComparison.OrdinalIgnoreCase));
            var compilation = CSharpCompilation.Create("Plain", [tree], withoutNucleus, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var diagnostics = await compilation.WithAnalyzers([new ModellingAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

            Assert.Empty(diagnostics);
        }
    }
}
