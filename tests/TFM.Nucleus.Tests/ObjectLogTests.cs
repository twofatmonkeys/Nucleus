using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Tests
{
    public class OlSanctuary : CoreObject<OlSanctuary>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }

    public class OlKeeper : CoreObject<OlKeeper>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [LinkWhenLogging]
        [LinkedObject]
        [DatabaseColumn]
        public OlSanctuary? Sanctuary { get => GetValue<OlSanctuary>(); set => SetValue(value); }
    }

    [Deletable]
    public class OlEnclosure : CoreObject<OlEnclosure>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn]
        [AbbreviatedLogging]
        public string? Notes { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn]
        [SuppressLogging]
        public string? GateCode { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn]
        public int Capacity { get => GetValue<int>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        public string? Story { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        [DetailedLogging]
        public string? Plan { get => GetValue<string>(); set => SetValue(value); }

        [LinkWhenLogging]
        [LinkedObject]
        [DatabaseColumn]
        public OlKeeper? Keeper { get => GetValue<OlKeeper>(); set => SetValue(value); }

        [Deletable]
        public NucleusChildCollection<OlResident, OlEnclosure> Residents => GetChildCollection<OlResident, OlEnclosure>();
    }

    public class OlResident : CoreChildObject<OlResident, OlEnclosure>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        public NucleusChildCollection<OlFeed, OlResident> Feeds => GetChildCollection<OlFeed, OlResident>();
    }

    /// <summary>Every property logged in full, by the type's own declaration.</summary>
    [DetailedLogging]
    public class OlLedger : CoreObject<OlLedger>
    {
        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        public string? Text { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        [AbbreviatedLogging]
        public string? Secret { get => GetValue<string>(); set => SetValue(value); }
    }

    public abstract class OlDetailedBase<T> : CoreObject<T> where T : OlDetailedBase<T>;

    /// <summary>A type whose base declares [DetailedLogging].</summary>
    [DetailedLogging]
    public abstract class OlDetailedRoot<T> : OlDetailedBase<T> where T : OlDetailedRoot<T>;

    public class OlDerivedLedger : OlDetailedRoot<OlDerivedLedger>
    {
        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        public string? Text { get => GetValue<string>(); set => SetValue(value); }
    }

    /// <summary>A ToString() that throws: the log names it by type and ID.</summary>
    public class OlThrowingKeeper : CoreObject<OlThrowingKeeper>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        public override string ToString() => throw new InvalidOperationException("no name yet");
    }

    /// <summary>A ToString() that reads a reference: fine once it is loaded, empty while it is not.</summary>
    public class OlNamingKeeper : CoreObject<OlNamingKeeper>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [LinkedObject]
        [DatabaseColumn]
        public OlSanctuary? Sanctuary { get => GetValue<OlSanctuary>(); set => SetValue(value); }

        public override string ToString() => $"{Name} of {Sanctuary?.Name}";
    }

    /// <summary>The same, for the ILogger summary, whose warning is reported once per type.</summary>
    public class OlSummaryKeeper : CoreObject<OlSummaryKeeper>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [LinkedObject]
        [DatabaseColumn]
        public OlSanctuary? Sanctuary { get => GetValue<OlSanctuary>(); set => SetValue(value); }

        public override string ToString() => $"{Name} of {Sanctuary?.Name}";
    }

    /// <summary>A ToString() that relies on a reference being loaded, so it throws while it reads as empty.</summary>
    public class OlStrictKeeper : CoreObject<OlStrictKeeper>
    {
        [DatabaseColumn]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }

        [LinkedObject]
        [DatabaseColumn]
        public OlSanctuary? Sanctuary { get => GetValue<OlSanctuary>(); set => SetValue(value); }

        public override string ToString() => $"{Name} of {Sanctuary!.Name}";
    }

    public class OlFeed : CoreChildObject<OlFeed, OlResident>
    {
        [DatabaseColumn]
        public string? Food { get => GetValue<string>(); set => SetValue(value); }
    }

    /// <summary>
    /// The object log without a database: what a change produces (<see cref="ICoreObject.PendingChanges"/>,
    /// the entries and their links), and how the writer queues, writes and fails.
    /// </summary>
    public class ObjectLogTests
    {
        private sealed record Visitor(Guid ID, string Upn, string? FirstName, string? LastName, string DisplayName, string? IpAddress, string? UserAgent) : IUser;

        /// <summary>An IUser written before IpAddress and UserAgent existed.</summary>
        private sealed record OldVisitor(Guid ID, string Upn, string? FirstName, string? LastName, string DisplayName) : IUser;

        private sealed class Users(Func<IUser?> get) : IUserProvider
        {
            public IUser? Get() => get();
            public Task<IUser> GetRequiredAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IUser?> GetAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<IUser?>(null);
        }

        /// <summary>A store the writer saves through: it records each batch, or fails as told.</summary>
        private sealed class RecordingStore : IObjectDataManager
        {
            public List<NucleusObjectLogging> Written { get; } = [];
            public Queue<Exception> Failures { get; } = [];
            public TaskCompletionSource? Gate { get; set; }
            public int Saves;

#pragma warning disable CS0618 // Implementing the obsolete member is the point.
            public IDataProvider DataProvider => throw new NotSupportedException();
#pragma warning restore CS0618
            public IObjectSchemaProvider ObjectSchema => throw new NotSupportedException();
            public DataProviderStatus DataProviderStatus => DataProviderStatus.Ok;
            public Task<DataProviderStatus> InitializeDataProviderAsync() => Task.FromResult(DataProviderStatus.Ok);
            public IObjectDataAdaptor<T> Get<T>() where T : ICoreObject<T>, new() => throw new NotSupportedException();
            public Task SaveAsync<T>(T obj) where T : ICoreObject<T>, new() => throw new NotSupportedException();

            public async Task<INucleusCollection<T>?> SaveAsync<T>(IEnumerable<T> objs, CancellationToken token = default) where T : ICoreObject<T>, new()
            {
                Interlocked.Increment(ref Saves);
                if (Gate is { } gate)
                    await gate.Task;
                lock (Failures)
                    if (Failures.TryDequeue(out var failure))
                        throw failure;
                lock (Written)
                    Written.AddRange(objs.OfType<NucleusObjectLogging>());
                return null;
            }
        }

        private sealed class RecordingLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = [];
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (Entries)
                    Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        private sealed class CountingLoader : ILinkedObjectLoader
        {
            public int Calls;
            public ICoreObject? LoadLinkedObject(Type type, Guid id)
            {
                Calls++;
                return null;
            }
        }

        private static readonly Visitor Brenda = new(Guid.NewGuid(), "brenda@example.org", "Brenda", "Banana", "Brenda Banana", "203.0.113.7", "SanctuaryBrowser/1.0");

        private static ObjectLogWriter NewWriter(out RecordingStore store, IUser? user = null, bool enabled = true, ILogger? logger = null)
        {
            store = new RecordingStore();
            var writer = new ObjectLogWriter(new NucleusOptions { EnableObjectLog = enabled, AppName = "Sanctuary", AppVersion = "1.2.3" },
                () => new Users(() => user), logger ?? NullLogger.Instance);
            writer.Attach(store);
            return writer;
        }

        /// <summary>An object as a load leaves it: stored, not new, nothing pending.</summary>
        private static T Stored<T>(T obj) where T : ICoreObject
        {
            obj.CommitChanges();
            return obj;
        }

        private static IReadOnlyList<NucleusObjectLogging> Capture(ObjectLogWriter writer, params ICoreObject[] roots) =>
            Entities(((IObjectLogSink)writer).CaptureSave(roots));

        /// <summary>Captured entries as the entities the writer builds from them.</summary>
        private static List<NucleusObjectLogging> Entities(IReadOnlyList<IObjectLogEntry>? captured) =>
            [.. (captured ?? []).Cast<ObjectLogDraft>().Select(d => d.ToEntity())];

        private static ObjectLogDraft Draft(string text) => new(ObjectLogKind.Note, text, null, null);

        private static Guid[] LinkedIds(NucleusObjectLogging entry) => [.. entry.LinkedObjects.Select(l => l.LinkedObjectID)];

        #region PendingChanges

        [Fact]
        public void PendingChanges_OfAnUpdate_ListEachChangeWithItsStoredValue()
        {
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Capacity = 4, Notes = "quiet", GateCode = "1234" });
            enclosure.Name = "Big Canopy";
            enclosure.Notes = "loud";
            enclosure.GateCode = "9999";

            var changes = enclosure.PendingChanges.OrderBy(c => c.Property).ToList();

            Assert.Equal(
                [new PropertyChange("Name", "Canopy", "Big Canopy", false), new PropertyChange("Notes", "quiet", "loud", true)],
                changes);
        }

        [Fact]
        public void PendingChanges_OfACreate_ListTheInitialValues_LessTheIdTimestampAndParent()
        {
            var enclosure = Stored(new OlEnclosure { Name = "Canopy" });
            var resident = new OlResident { Name = "Brenda" };
            enclosure.Residents.Add(resident);

            Assert.Equal([new PropertyChange("Name", null, "Brenda", false)], resident.PendingChanges);
        }

        [Fact]
        public void PendingChanges_OfASuppressedType_AreEmpty()
        {
            var widget = Stored(new AuditSuppressedWidget { Name = "a" });
            widget.Name = "b";

            Assert.Empty(widget.PendingChanges);
            Assert.True(widget.HasChanges);
        }

        [Fact]
        public void PendingChanges_OfAnUnchangedObject_AreEmpty()
        {
            Assert.Empty(Stored(new OlEnclosure { Name = "Canopy" }).PendingChanges);
        }

        [Theory]
        [InlineData("Brenda", "Bruce", false, "updated Name from Brenda")]
        [InlineData(null, "Bruce", false, "set Name")]
        [InlineData("Brenda", null, false, "removed Brenda from Name")]
        [InlineData(null, null, false, "cleared Name")]
        [InlineData("Brenda", "Bruce", true, "updated Name to a new value")]
        [InlineData("Brenda", null, true, "cleared value from Name")]
        public void PropertyChange_IsWordedAsTheAuditSummaryWordsIt(string? from, string? to, bool abbreviated, string expected) =>
            Assert.Equal(expected, new PropertyChange("Name", from, to, abbreviated).ToString());

        #endregion

        #region Long values

        private const int Cut = PropertyChange.CappedLength;

        // A value exactly as long as the cap; everything below is relative to it.
        private static readonly string AtCap = new('a', Cut);

        private static string Count(int length) => length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

        [Fact]
        public void A_Value_OfTheCappedLength_IsWhole_AndALongerOne_IsCutWithItsLength()
        {
            Assert.Equal(250, Cut);
            Assert.Equal(AtCap, PropertyChange.Cap(AtCap));
            Assert.Equal($"{AtCap}... ({Count(Cut + 1)} chars)", PropertyChange.Cap(AtCap + "b"));
            Assert.Equal($"{AtCap}... (2,345 chars)", PropertyChange.Cap(new string('a', 2345)));
            Assert.Equal(AtCap + "b", PropertyChange.Cap(AtCap + "b", detailed: true));
        }

        [Fact]
        public void The_Summary_CapsALongValue_UnlessTheChangeIsDetailed()
        {
            var change = new PropertyChange("Story", AtCap + "tail", "new", false);

            Assert.Equal($"updated Story from {AtCap}... ({Count(Cut + 4)} chars)", change.ToString());
            Assert.Equal($"updated Story from {AtCap}tail", (change with { Detailed = true }).ToString());
            Assert.Equal("updated Story to a new value", (change with { Abbreviated = true, Detailed = true }).ToString());
        }

        [Fact]
        public void A_DetailedProperty_OrAPropertyOfADetailedType_IsMarkedDetailed()
        {
            var enclosure = Stored(new OlEnclosure { Story = "a", Plan = "b" });
            enclosure.Story = "c";
            enclosure.Plan = "d";
            var ledger = Stored(new OlLedger { Text = "a", Secret = "s" });
            ledger.Text = "b";
            ledger.Secret = "t";
            var derived = Stored(new OlDerivedLedger { Text = "a" });
            derived.Text = "b";

            Assert.False(enclosure.PendingChanges.Single(c => c.Property == nameof(OlEnclosure.Story)).Detailed);
            Assert.True(enclosure.PendingChanges.Single(c => c.Property == nameof(OlEnclosure.Plan)).Detailed);
            Assert.True(ledger.PendingChanges.Single(c => c.Property == nameof(OlLedger.Text)).Detailed);
            Assert.True(Assert.Single(derived.PendingChanges).Detailed);
            // An abbreviated property of a detailed type still records no values.
            var secret = ledger.PendingChanges.Single(c => c.Property == nameof(OlLedger.Secret));
            Assert.True(secret.Abbreviated);
            Assert.Equal("updated Secret to a new value", secret.ToString());
        }

        [Fact]
        public void The_ObjectLog_CapsLongValues_InItsTextAndItsJson_UnlessDetailed()
        {
            var writer = NewWriter(out _);
            var longStory = new string('s', Cut + 150);
            var longPlan = new string('p', Cut + 150);
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Story = longStory, Plan = longPlan });
            enclosure.Story = longStory + "!";
            enclosure.Plan = longPlan + "!";

            var entry = Assert.Single(Capture(writer, enclosure));

            using var json = JsonDocument.Parse(entry.ChangesJson!);
            var changes = json.RootElement.EnumerateArray().ToDictionary(c => c.GetProperty("property").GetString()!);
            Assert.Equal($"{new string('s', Cut)}... ({Count(Cut + 150)} chars)", changes["Story"].GetProperty("from").GetString());
            Assert.Equal($"{new string('s', Cut)}... ({Count(Cut + 151)} chars)", changes["Story"].GetProperty("to").GetString());
            Assert.Equal(longPlan, changes["Plan"].GetProperty("from").GetString());
            Assert.Equal(longPlan + "!", changes["Plan"].GetProperty("to").GetString());
            Assert.Contains($"updated Story from {new string('s', Cut)}... ({Count(Cut + 150)} chars)", entry.Entry);
            Assert.Contains($"updated Plan from {longPlan}", entry.Entry);
        }

        [Fact]
        public void The_ILoggerSummary_CapsLongValues_Too()
        {
            var logger = new RecordingLogger();
            var enclosure = Stored(new OlEnclosure { Story = new string('s', Cut + 150) });
            enclosure.Story = "short";

            ((ICoreObject)enclosure).CommitChanges(logger);

            var summary = Assert.Single(logger.Entries).Message;
            Assert.Contains($"updated Story from {new string('s', Cut)}... ({Count(Cut + 150)} chars)", summary);
            Assert.DoesNotContain(new string('s', Cut + 1), summary);
        }

        #endregion

        #region Capture

        [Fact]
        public void A_GraphSave_GivesAnEntryPerChangedObject_EachLinkedToItsOwners()
        {
            var writer = NewWriter(out _, Brenda);
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Capacity = 4 });
            var unchanged = new OlResident { Name = "Quiet" };
            enclosure.Residents.Add(unchanged);
            Stored(enclosure);
            enclosure.Capacity = 6;
            var resident = new OlResident { Name = "Brenda" };
            enclosure.Residents.Add(resident);
            var feed = new OlFeed { Food = "Bananas" };
            resident.Feeds.Add(feed);

            var entries = Capture(writer, enclosure);

            Assert.Equal(3, entries.Count);
            var updated = Assert.Single(entries, e => e.ObjectID == enclosure.ID);
            Assert.Equal(ObjectLogKind.Updated, updated.Kind);
            Assert.Equal($"Updated {enclosure}, updated Capacity from 4.", updated.Entry);
            Assert.Equal(typeof(OlEnclosure).FullName, updated.ObjectType);
            var created = Assert.Single(entries, e => e.ObjectID == feed.ID);
            Assert.Equal(ObjectLogKind.Created, created.Kind);
            Assert.Equal([feed.ID, resident.ID, enclosure.ID], LinkedIds(created));
            Assert.Equal(typeof(OlEnclosure).FullName, created.LinkedObjects.Single(l => l.LinkedObjectID == enclosure.ID).LinkedObjectType);
            Assert.DoesNotContain(entries, e => e.ObjectID == unchanged.ID);
        }

        [Fact]
        public void A_ToStringThatThrows_IsNamedByTypeAndID_TheOtherEntriesKept_AndReportedOnce()
        {
            var logger = new RecordingLogger();
            var writer = NewWriter(out _, logger: logger);
            var throwing = Stored(new OlThrowingKeeper { Name = "a" });
            throwing.Name = "b";
            var other = Stored(new OlSanctuary { Name = "Canopy" });
            other.Name = "Big Canopy";

            var entries = Capture(writer, throwing, other);
            Capture(writer, throwing);

            Assert.Equal(2, entries.Count);
            Assert.Equal($"Updated OlThrowingKeeper - {throwing.ID}, updated Name from a.", entries.Single(e => e.ObjectID == throwing.ID).Entry);
            Assert.Equal($"Updated {other}, updated Name from Canopy.", entries.Single(e => e.ObjectID == other.ID).Entry);
            var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
            Assert.Contains("OlThrowingKeeper", warning.Message);
            Assert.Contains("no name yet", warning.Message);
        }

        [Fact]
        public void A_ToStringThatReadsAnUnloadedReference_ReadsItAsEmpty_AndKeepsTheRestOfTheName()
        {
            var logger = new RecordingLogger();
            var writer = NewWriter(out _, logger: logger);
            var keeper = Stored(new OlNamingKeeper { Name = "Mavis" });
            ((ICoreObject)keeper).BindValue(nameof(OlNamingKeeper.Sanctuary), Guid.NewGuid());
            var loader = new CountingLoader();
            ((ICoreObject)keeper).BindLinkedObjectLoader(loader);
            keeper.Name = "Mavis Jones";

            var entry = Assert.Single(Capture(writer, keeper));

            Assert.Equal(0, loader.Calls);
            Assert.Equal("Updated Mavis Jones of , updated Name from Mavis.", entry.Entry);
            var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
            Assert.Contains("OlNamingKeeper.Sanctuary", warning.Message);
            Assert.Contains("left empty", warning.Message);
            Assert.Contains("GetLinkedID", warning.Message);
            // Outside the log the reference still loads as it always did.
            Assert.Null(keeper.Sanctuary);
            Assert.Equal(1, loader.Calls);
        }

        [Fact]
        public void A_ToStringThatThrowsOnAnUnloadedReference_IsNamedByTypeAndID_AndTheWarningNamesTheReference()
        {
            var logger = new RecordingLogger();
            var writer = NewWriter(out _, logger: logger);
            var keeper = Stored(new OlStrictKeeper { Name = "Mavis" });
            ((ICoreObject)keeper).BindValue(nameof(OlStrictKeeper.Sanctuary), Guid.NewGuid());
            var loader = new CountingLoader();
            ((ICoreObject)keeper).BindLinkedObjectLoader(loader);
            keeper.Name = "Mavis Jones";

            var entry = Assert.Single(Capture(writer, keeper));

            Assert.Equal(0, loader.Calls);
            Assert.Equal($"Updated OlStrictKeeper - {keeper.ID}, updated Name from Mavis.", entry.Entry);
            var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
            Assert.Contains("OlStrictKeeper.Sanctuary", warning.Message);
            Assert.Contains("NullReferenceException", warning.Message);
            Assert.Contains("GetLinkedID", warning.Message);
        }

        [Fact]
        public void A_ToStringThatReadsAHeldReference_IsUsed()
        {
            var writer = NewWriter(out _);
            var keeper = new OlNamingKeeper { Name = "Mavis", Sanctuary = new OlSanctuary { Name = "Canopy" } };

            var entry = Assert.Single(Capture(writer, keeper), e => e.ObjectID == keeper.ID);

            Assert.Equal("Created Mavis of Canopy.", entry.Entry);
        }

        [Fact]
        public void The_ILoggerSummary_IsGuardedTheSameWay()
        {
            var logger = new RecordingLogger();
            var keeper = Stored(new OlSummaryKeeper { Name = "Mavis" });
            ((ICoreObject)keeper).BindValue(nameof(OlSummaryKeeper.Sanctuary), Guid.NewGuid());
            var loader = new CountingLoader();
            ((ICoreObject)keeper).BindLinkedObjectLoader(loader);
            keeper.Name = "Mavis Jones";

            ((ICoreObject)keeper).CommitChanges(logger);

            Assert.Equal(0, loader.Calls);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.StartsWith("Updated Mavis Jones of , updated Name from Mavis"));
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("OlSummaryKeeper.Sanctuary"));
            Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Error);
        }

        [Fact]
        public void An_ObjectWithNothingToWrite_GivesNoEntry()
        {
            var writer = NewWriter(out _);

            Assert.Null(((IObjectLogSink)writer).CaptureSave([Stored(new OlEnclosure { Name = "Canopy" })]));
        }

        [Fact]
        public void A_SuppressedType_GivesNoEntry()
        {
            var writer = NewWriter(out _);
            var widget = Stored(new AuditSuppressedWidget { Name = "a" });
            widget.Name = "b";

            Assert.Null(((IObjectLogSink)writer).CaptureSave([widget, new AuditSuppressedWidget { Name = "c" }]));
        }

        [Fact]
        public void The_LogsOwnEntries_AreNeverLogged()
        {
            var writer = NewWriter(out _);

            Assert.Null(((IObjectLogSink)writer).CaptureSave([new NucleusObjectLogging { Entry = "x" }]));
        }

        [Fact]
        public void A_RemovedChild_GivesARemovedEntry_LinkedToItsOwner()
        {
            var writer = NewWriter(out _);
            var enclosure = new OlEnclosure { Name = "Canopy" };
            var resident = new OlResident { Name = "Brenda" };
            enclosure.Residents.Add(resident);
            Stored(enclosure);
            enclosure.Residents.Remove(resident);

            var entry = Assert.Single(Capture(writer, enclosure));

            Assert.Equal(ObjectLogKind.Removed, entry.Kind);
            Assert.Equal($"Removed {resident} from {enclosure}.", entry.Entry);
            Assert.Equal([resident.ID, enclosure.ID], LinkedIds(entry));
            Assert.Null(entry.ChangesJson);
        }

        [Fact]
        public void A_LinkWhenLoggingReference_HeldAsAnId_IsLinkedWithoutLoadingIt()
        {
            var writer = NewWriter(out _);
            var keeperId = Guid.NewGuid();
            var enclosure = Stored(new OlEnclosure { Name = "Canopy" });
            ((ICoreObject)enclosure).BindValue(nameof(OlEnclosure.Keeper), keeperId);
            var loader = new CountingLoader();
            ((ICoreObject)enclosure).BindLinkedObjectLoader(loader);
            enclosure.Name = "Big Canopy";

            var entry = Assert.Single(Capture(writer, enclosure));

            Assert.Equal([enclosure.ID, keeperId], LinkedIds(entry));
            Assert.Equal(typeof(OlKeeper).FullName, entry.LinkedObjects[1].LinkedObjectType);
            Assert.Equal(0, loader.Calls);
        }

        [Fact]
        public void A_LinkWhenLoggingReference_HeldAsAnObject_BringsItsOwnDeclaredLinks()
        {
            var writer = NewWriter(out _);
            var sanctuary = Stored(new OlSanctuary { Name = "Portly Primate" });
            var keeper = Stored(new OlKeeper { Name = "Bruce", Sanctuary = sanctuary });
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Keeper = keeper });
            enclosure.Name = "Big Canopy";

            var entry = Assert.Single(Capture(writer, enclosure));

            Assert.Equal([enclosure.ID, keeper.ID, sanctuary.ID], LinkedIds(entry));
        }

        [Fact]
        public void The_ChangesJson_HoldsEachChange_AndNoValuesForAnAbbreviatedOne()
        {
            var writer = NewWriter(out _);
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Capacity = 1200, Notes = "quiet" });
            enclosure.Capacity = 1500;
            enclosure.Notes = "loud";
            enclosure.Name = null;

            var entry = Assert.Single(Capture(writer, enclosure));

            using var json = JsonDocument.Parse(entry.ChangesJson!);
            var changes = json.RootElement.EnumerateArray().ToDictionary(c => c.GetProperty("property").GetString()!);
            Assert.Equal("1200", changes["Capacity"].GetProperty("from").GetString());
            Assert.Equal("1500", changes["Capacity"].GetProperty("to").GetString());
            Assert.Equal("Canopy", changes["Name"].GetProperty("from").GetString());
            Assert.Equal(JsonValueKind.Null, changes["Name"].GetProperty("to").ValueKind);
            Assert.True(changes["Notes"].GetProperty("abbreviated").GetBoolean());
            Assert.False(changes["Notes"].TryGetProperty("from", out _));
            Assert.DoesNotContain("quiet", entry.ChangesJson);
            Assert.DoesNotContain("loud", entry.ChangesJson);
        }

        [Fact]
        public void A_ChangedReference_IsWrittenAsItsId()
        {
            var writer = NewWriter(out _);
            var keeper = Stored(new OlKeeper { Name = "Bruce" });
            var enclosure = Stored(new OlEnclosure { Name = "Canopy" });
            enclosure.Keeper = keeper;

            var entry = Assert.Single(Capture(writer, enclosure));

            using var json = JsonDocument.Parse(entry.ChangesJson!);
            Assert.Equal(keeper.ID.ToString(), json.RootElement[0].GetProperty("to").GetString());
        }

        [Fact]
        public void Entries_CarryTheSignedInUser_TheirIp_AndTheApplication_ButNotTheUserAgent()
        {
            var writer = NewWriter(out _, Brenda);

            var entry = Assert.Single(Capture(writer, new OlEnclosure { Name = "Canopy" }));

            Assert.Equal(Brenda.ID, entry.UserID);
            Assert.Equal("Brenda Banana", entry.UserName);
            Assert.Equal("203.0.113.7", entry.IpAddress);
            Assert.Equal("Sanctuary", entry.AppName);
            Assert.Equal("1.2.3", entry.AppVersion);
            Assert.DoesNotContain(typeof(NucleusObjectLogging).GetProperties(), p => p.Name.Contains("Agent", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ObjectLogKind.Created, entry.Kind);
            Assert.Equal($"Created {entry.ObjectType?.Split('.')[^1]} - {entry.ObjectID}.", entry.Entry);
            using var json = JsonDocument.Parse(entry.ChangesJson!);
            Assert.Equal(JsonValueKind.Null, json.RootElement[0].GetProperty("from").ValueKind);
            Assert.Equal("Canopy", json.RootElement[0].GetProperty("to").GetString());
        }

        [Fact]
        public void An_IUserWrittenBeforeTheClientMembers_HasNoIpOrUserAgent()
        {
            IUser old = new OldVisitor(Guid.NewGuid(), "old@example.org", null, null, "Old");
            var writer = NewWriter(out _, old);

            var entry = Assert.Single(Capture(writer, new OlEnclosure { Name = "Canopy" }));

            Assert.Null(old.IpAddress);
            Assert.Null(old.UserAgent);
            Assert.Equal(old.ID, entry.UserID);
            Assert.Null(entry.IpAddress);
        }

        [Fact]
        public void Nobody_SignedIn_GivesEntriesWithNoUser()
        {
            var writer = NewWriter(out _, user: null);

            var entry = Assert.Single(Capture(writer, new OlEnclosure { Name = "Canopy" }));

            Assert.Null(entry.UserID);
            Assert.Null(entry.UserName);
            Assert.Null(entry.IpAddress);
        }

        [Fact]
        public void A_FailingUserProvider_GivesEntriesWithNoUser_AndWarnsOnce()
        {
            var logger = new RecordingLogger();
            var writer = new ObjectLogWriter(new NucleusOptions(), () => new Users(() => throw new InvalidOperationException("no request")), logger);
            writer.Attach(new RecordingStore());

            var first = Assert.Single(Capture(writer, new OlEnclosure { Name = "a" }));
            Assert.Single(Capture(writer, new OlEnclosure { Name = "b" }));

            Assert.Null(first.UserID);
            Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        }

        [Fact]
        public void A_DeleteByPredicate_GivesAnEntryPerId_OrOneThatCountsThem()
        {
            var writer = NewWriter(out _);
            var schema = ObjectSchema.Get(typeof(OlEnclosure));
            var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
            var sink = (IObjectLogSink)writer;

            var each = Entities(sink.CaptureDeleted(schema, ids, 2));
            var counted = Assert.Single(Entities(sink.CaptureDeleted(schema, [], 25_000)));

            Assert.Equal(ids, each.Select(e => e.ObjectID!.Value));
            Assert.All(each, e => Assert.Equal(ObjectLogKind.Deleted, e.Kind));
            Assert.Equal(ids, each.Select(e => Assert.Single(e.LinkedObjects).LinkedObjectID));
            Assert.Null(counted.ObjectID);
            Assert.Equal("Deleted 25000 OlEnclosure rows by a predicate.", counted.Entry);
            Assert.Empty(counted.LinkedObjects);
            Assert.Null(sink.CaptureDeleted(schema, [], 0));
        }

        [Fact]
        public void A_DeleteByObject_GivesAnEntryLinkedToTheObjectAndItsDeclaredLinks()
        {
            var writer = NewWriter(out _);
            var keeper = Stored(new OlKeeper { Name = "Bruce" });
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Keeper = keeper });

            var entry = Assert.Single(Entities(((IObjectLogSink)writer).CaptureDeleted([enclosure])));

            Assert.Equal(ObjectLogKind.Deleted, entry.Kind);
            Assert.Equal($"Deleted {enclosure}.", entry.Entry);
            Assert.Equal([enclosure.ID, keeper.ID], LinkedIds(entry));
        }

        #endregion

        #region Writer

        [Fact]
        public async Task A_Note_IsWritten_LinkedToEachStoredObjectGiven()
        {
            var writer = NewWriter(out var store, Brenda);
            var keeper = Stored(new OlKeeper { Name = "Bruce" });
            var enclosure = Stored(new OlEnclosure { Name = "Canopy", Keeper = keeper });

            writer.Write("Gate left open overnight.", enclosure, null, new OlSanctuary());
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            var note = Assert.Single(store.Written);
            Assert.Equal(ObjectLogKind.Note, note.Kind);
            Assert.Equal("Gate left open overnight.", note.Entry);
            Assert.Null(note.ObjectID);
            Assert.Equal(Brenda.ID, note.UserID);
            Assert.Equal([enclosure.ID, keeper.ID], LinkedIds(note));
        }

        [Fact]
        public async Task Queued_Entries_AreWrittenInBatches()
        {
            var writer = NewWriter(out var store);
            var sink = (IObjectLogSink)writer;
            var entries = Enumerable.Range(0, ObjectLogWriter.BatchSize + 20).Select(i => (IObjectLogEntry)Draft($"e{i}")).ToList();

            sink.Enqueue(entries);
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.Equal(entries.Count, store.Written.Count);
            Assert.InRange(store.Saves, 2, entries.Count);
        }

        [Fact]
        public async Task Switched_Off_ItKeepsNothing()
        {
            var writer = NewWriter(out var store, enabled: false);
            var sink = (IObjectLogSink)writer;

            writer.Write("ignored");
            var captured = sink.CaptureSave([new OlEnclosure { Name = "Canopy" }]);
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.False(writer.IsEnabled);
            Assert.Null(captured);
            Assert.Empty(store.Written);
        }

        [Fact]
        public void Without_AManager_ItIsOff()
        {
            var writer = new ObjectLogWriter(new NucleusOptions(), () => null, null);

            Assert.False(writer.IsEnabled);
        }

        [Fact]
        public async Task A_StoreThatCannotKeepEntries_TurnsTheLogOff_WithOneWarning()
        {
            var logger = new RecordingLogger();
            var writer = NewWriter(out var store, logger: logger);
            var sink = (IObjectLogSink)writer;

            sink.StoreUnavailable("its tables are missing");
            sink.StoreUnavailable("its tables are missing");
            writer.Write("ignored");
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.False(writer.IsEnabled);
            Assert.Empty(store.Written);
            Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("its tables are missing"));
        }

        [Fact]
        public async Task A_FailedWrite_DropsTheBatch_ReportsIt_AndNeverThrows()
        {
            var logger = new RecordingLogger();
            var writer = NewWriter(out var store, logger: logger);
            store.Failures.Enqueue(new InvalidOperationException("disk full"));

            writer.Write("lost");
            await writer.FlushAsync(TestContext.Current.CancellationToken);
            writer.Write("kept");
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.Equal("kept", Assert.Single(store.Written).Entry);
            Assert.Single(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("disk full"));
        }

        [Fact]
        public async Task A_TransientFailure_IsTriedAgain()
        {
            var writer = NewWriter(out var store);
            store.Failures.Enqueue(new DatabaseException("deadlock", DatabaseErrorKind.Other, transient: true, null));

            writer.Write("kept");
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.Equal("kept", Assert.Single(store.Written).Entry);
            Assert.Equal(2, store.Saves);
        }

        [Fact]
        public async Task A_FullQueue_ShedsNewEntries_WithoutWaiting()
        {
            var logger = new RecordingLogger();
            var writer = NewWriter(out var store, logger: logger);
            store.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sink = (IObjectLogSink)writer;
            sink.Enqueue([Draft("first")]);
            // The writer has taken the first entry and is held in its save, so the queue is empty.
            while (Volatile.Read(ref store.Saves) == 0)
                await Task.Delay(5, TestContext.Current.CancellationToken);

            var more = Enumerable.Range(0, ObjectLogWriter.Capacity + 7).Select(_ => (IObjectLogEntry)Draft("more")).ToList();
            sink.Enqueue(more);
            store.Gate.SetResult();
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.Equal(7, writer.Dropped);
            Assert.Equal(ObjectLogWriter.Capacity + 1, store.Written.Count);
            Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("queue is full"));
        }

        [Fact]
        public async Task Disposing_WritesWhatIsQueued()
        {
            var writer = NewWriter(out var store);

            writer.Write("last words");
            await writer.DisposeAsync();

            Assert.Equal("last words", Assert.Single(store.Written).Entry);
            Assert.False(writer.IsEnabled);
        }

        [Fact]
        public async Task The_HistoryOfANewObject_IsEmpty_WithoutAQuery()
        {
            var writer = NewWriter(out _);

            Assert.Empty(await writer.LoadHistoryAsync(new OlEnclosure(), cancellationToken: TestContext.Current.CancellationToken));
        }

        #endregion

        #region A read-only schema

        private static readonly Type[] LoggedStore = [typeof(TestGrowingWidget), typeof(NucleusObjectLogging), typeof(NucleusObjectLogLink)];

        [Fact]
        public void A_ReadOnlySchemaMissingOnlyTheOptionalTables_StartsWithoutThem()
        {
            var widgets = QueryGoldenCorpus.TableOf(typeof(TestGrowingWidget));
            var store = new RecordingSchemaStore(SchemaCatalog.Current("sqlserver", widgets), LoggedStore) { ReadOnlySchema = true };
            var schema = store.Manager();

            Assert.Equal(DataSchemaStatus.Ok, schema.Initialize());

            Assert.True(schema.IsLeftOut(typeof(NucleusObjectLogging)));
            Assert.True(schema.IsLeftOut(typeof(NucleusObjectLogLink)));
            Assert.False(schema.IsLeftOut(typeof(TestGrowingWidget)));
            Assert.Null(schema.GetTableSchema(typeof(NucleusObjectLogging)));
            Assert.Empty(store.InTransaction);
            Assert.Contains(store.Logged, e => e.Level == LogLevel.Warning && e.Message.Contains("tbl_ObjectLog") && e.Message.Contains("left out"));
        }

        [Fact]
        public void A_ReadOnlySchemaMissingAnotherTable_FailsAsBefore_WithTheOptionalTablesKept()
        {
            var store = new RecordingSchemaStore(new CatalogSnapshot([], [], []), LoggedStore) { ReadOnlySchema = true };
            var schema = store.Manager();

            Assert.Equal(DataSchemaStatus.NotCurrent, schema.Initialize());

            Assert.False(schema.IsLeftOut(typeof(NucleusObjectLogging)));
            Assert.Contains(schema.GetTables(), t => t.ObjectSchema.Type == typeof(NucleusObjectLogging));
            Assert.DoesNotContain(store.Logged, e => e.Message.Contains("left out"));
        }

        [Fact]
        public void A_WritableSchema_CreatesTheOptionalTables()
        {
            var widgets = QueryGoldenCorpus.TableOf(typeof(TestGrowingWidget));
            var store = new RecordingSchemaStore(SchemaCatalog.Current("sqlserver", widgets), LoggedStore);
            var schema = store.Manager();

            Assert.Equal(DataSchemaStatus.Ok, schema.Initialize());

            Assert.False(schema.IsLeftOut(typeof(NucleusObjectLogging)));
            Assert.Contains(store.InTransaction, s => s.Contains("CREATE TABLE [dbo].[tbl_ObjectLog]", StringComparison.Ordinal));
            Assert.Contains(store.InTransaction, s => s.Contains("CREATE TABLE [dbo].[tbl_ObjectLogLink]", StringComparison.Ordinal));
        }

        #endregion

        #region Manager and registration

        [Fact]
        public async Task A_ManagerSave_QueuesItsEntries_OnceCommitted()
        {
            var writer = NewWriter(out var store, Brenda);
            var manager = new ObjectDataManager(new FakeDataProvider(), new ObjectSchemaProvider(), null) { ObjectLog = writer };
            var enclosure = Stored(new OlEnclosure { Name = "Canopy" });
            enclosure.Name = "Big Canopy";

            await manager.SaveAsync(enclosure, TestContext.Current.CancellationToken);
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            var entry = Assert.Single(store.Written);
            Assert.Equal($"Updated {enclosure}, updated Name from Canopy.", entry.Entry);
            Assert.Empty(enclosure.PendingChanges);
        }

        [Fact]
        public async Task A_FailedManagerSave_QueuesNothing()
        {
            var writer = NewWriter(out var store);
            var provider = new FakeDataProvider { CommitFailure = new InvalidOperationException("commit failed") };
            var manager = new ObjectDataManager(provider, new ObjectSchemaProvider(), null) { ObjectLog = writer };
            var enclosure = Stored(new OlEnclosure { Name = "Canopy" });
            enclosure.Name = "Big Canopy";

            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveAsync(enclosure, TestContext.Current.CancellationToken));
            await writer.FlushAsync(TestContext.Current.CancellationToken);

            Assert.Empty(store.Written);
        }

        /// <summary>The registration of an application on a fake provider, with a user provider unless told otherwise.</summary>
        private static ServiceCollection Registered(Action<NucleusOptions>? configure = null, bool users = true)
        {
            var services = new ServiceCollection();
            services.AddNucleus(o =>
            {
                o.ReadOnlySchema = false;
                configure?.Invoke(o);
            });
            services.AddSingleton<IDataProvider>(new FakeDataProvider());
            services.AddNucleusData();
            if (users)
                services.AddSingleton<IUserProvider>(new Users(() => Brenda));
            return services;
        }

        [Fact]
        public void AddNucleus_RegistersOneLog_UnderBothContracts_OnByDefault()
        {
            using var built = Registered().BuildServiceProvider();

            var log = built.GetRequiredService<IObjectLog>();

            Assert.Same(log, built.GetRequiredService<IObjectLogSink>());
            Assert.True(log.IsEnabled);
        }

        [Fact]
        public void EnableObjectLog_False_TurnsItOff()
        {
            using var built = Registered(o => o.EnableObjectLog = false).BuildServiceProvider();

            Assert.False(built.GetRequiredService<IObjectLog>().IsEnabled);
        }

        [Fact]
        public void Without_AUserProvider_TheManagerRefusesToStart()
        {
            using var built = Registered(users: false).BuildServiceProvider();

            var refused = Assert.Throws<UserProviderNotRegisteredException>(() => built.GetRequiredService<IObjectDataManager>());

            Assert.Contains(nameof(NucleusOptions.BypassUserRegistration), refused.Message);
            Assert.IsAssignableFrom<NucleusException>(refused);
            // The application's log resolves the manager too, so it refuses the same way.
            Assert.Throws<UserProviderNotRegisteredException>(() => built.GetRequiredService<IObjectLog>());
        }

        [Fact]
        public void Without_AUserProvider_TheManagerRefusesToStart_EvenWithTheLogOff()
        {
            using var built = Registered(o => o.EnableObjectLog = false, users: false).BuildServiceProvider();

            Assert.Throws<UserProviderNotRegisteredException>(() => built.GetRequiredService<IObjectDataManager>());
        }

        [Fact]
        public void BypassUserRegistration_StartsWithoutOne_AndLogsWithNoUser()
        {
            using var built = Registered(o => o.BypassUserRegistration = true, users: false).BuildServiceProvider();
            _ = built.GetRequiredService<IObjectDataManager>();

            var entry = Assert.Single(Entities(built.GetRequiredService<IObjectLogSink>().CaptureSave([new OlEnclosure { Name = "Canopy" }])));

            Assert.Null(entry.UserID);
        }

        [Fact]
        public void BypassUserRegistration_IsOffByDefault() =>
            Assert.False(new NucleusOptions().BypassUserRegistration);

        [Fact]
        public void A_UserProviderRegisteredAfterAddNucleusData_Counts()
        {
            // Registered last, as Registered() does: the check runs when the manager is resolved, not when it is registered.
            using var built = Registered().BuildServiceProvider();

            Assert.NotNull(built.GetRequiredService<IObjectDataManager>());
        }

        [Fact]
        public void A_ScopedUserProvider_UnderScopeValidation_CountsAsRegistered_ButGivesNoUser()
        {
            var services = Registered(users: false);
            services.AddScoped<IUserProvider>(_ => new Users(() => Brenda));
            using var built = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var sink = built.GetRequiredService<IObjectLogSink>();
            _ = built.GetRequiredService<IObjectDataManager>();

            var entry = Assert.Single(Entities(sink.CaptureSave([new OlEnclosure { Name = "Canopy" }])));

            Assert.Null(entry.UserID);
        }

        #endregion
    }
}
