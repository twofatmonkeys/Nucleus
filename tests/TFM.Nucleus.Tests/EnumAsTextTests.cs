using System.Linq.Expressions;

namespace TFM.Nucleus.Tests
{
    public enum EatPayment
    {
        Bank = 1,
        Card = 2,
        Cash = 3,
    }

    public enum EatVeryLongNames
    {
        AMemberWhoseNameIsLongerThanFiftyCharactersByAFairMargin,
        Short,
    }

    [Flags]
    public enum EatFlags
    {
        None = 0,
        Fed = 1,
        Groomed = 2,
    }

    public class EatVisit : CoreObject<EatVisit>
    {
        [DatabaseColumn(EnumAsText = true)]
        public EatPayment Payment { get => GetValue<EatPayment>(); set => SetValue(value); }

        [DatabaseColumn(EnumAsText = true)]
        public EatPayment? Refund { get => GetValue<EatPayment?>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.Unicode, EnumAsText = true)]
        public EatVeryLongNames Label { get => GetValue<EatVeryLongNames>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.NotSpecified, 20, EnumAsText = true)]
        public EatPayment Sized { get => GetValue<EatPayment>(); set => SetValue(value); }

        [DatabaseColumn]
        public EatPayment AsNumber { get => GetValue<EatPayment>(); set => SetValue(value); }
    }

    public class EatOnText : CoreObject<EatOnText>
    {
        [DatabaseColumn(EnumAsText = true)]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }

    public class EatOnFlags : CoreObject<EatOnFlags>
    {
        [DatabaseColumn(EnumAsText = true)]
        public EatFlags Care { get => GetValue<EatFlags>(); set => SetValue(value); }
    }

    /// <summary>
    /// An enum stored as its member's name (<c>EnumAsText</c>): the column it gets, what is
    /// written and read, how a query binds it, and the declarations refused. No database.
    /// </summary>
    public class EnumAsTextTests
    {
        private static TableSchema Table() => new(ObjectSchema.Get<EatVisit>());

        private static (string Sql, ParameterCollection Parameters) Parse(Expression<Func<EatVisit, bool>> predicate)
        {
            var query = new SelectQuery(SqlServerQueryRenderer.Instance, Table(), t => new TableSchema(ObjectSchema.Get(t)));
            ExpressionParser.ParseExpressionToQuery(query, predicate.Body);
            return (SqlSnapshot.Normalize(query.BuildQuery()), query.Where.AllParameters());
        }

        /// <summary>A visit as a load binds it: column by column, through BindValue.</summary>
        private static EatVisit Loaded(string property, object? value)
        {
            var visit = new EatVisit();
            ((ICoreObject)visit).BindValue(nameof(ICoreObject.ID), Guid.NewGuid());
            ((ICoreObject)visit).BindValue(property, value);
            return visit;
        }

        private static object? OnlyValue(ParameterCollection parameters) => Assert.Single(parameters)!.Value;

        // ---- The column ------------------------------------------------------------------------

        [Fact]
        public void TheColumn_IsText_SizedToFifty()
        {
            var column = Table()[nameof(EatVisit.Payment)];

            Assert.True(column.EnumAsText);
            Assert.Equal(ColumnTypeIntent.AnsiString, column.Intent);
            Assert.Equal(50, column.DataLength);
            Assert.Equal(typeof(string), column.ClrType);
        }

        [Fact]
        public void ALongerName_GrowsTheColumnInStepsOfFifty_AndUnicodeIsKept()
        {
            var column = Table()[nameof(EatVisit.Label)];

            Assert.Equal(ColumnTypeIntent.UnicodeString, column.Intent);
            Assert.Equal(100, column.DataLength);
        }

        [Fact]
        public void ADeclaredLength_Wins()
        {
            Assert.Equal(20, Table()[nameof(EatVisit.Sized)].DataLength);
        }

        [Fact]
        public void AnEnumNotDeclaredSo_IsStillANumber()
        {
            var column = Table()[nameof(EatVisit.AsNumber)];

            Assert.False(column.EnumAsText);
            Assert.Equal(ColumnTypeIntent.Int32, column.Intent);
        }

        [Theory]
        [InlineData(typeof(EatOnText), "not an enum")]
        [InlineData(typeof(EatOnFlags), "[Flags]")]
        public void ADeclarationThatCannotHold_FailsTheSchema(Type type, string reason)
        {
            var ex = Assert.Throws<ObjectSchemaException>(() => ObjectSchema.Get(type));

            Assert.Contains(reason, ex.Message);
        }

        // ---- Writing and reading -----------------------------------------------------------------

        [Fact]
        public void AValue_IsWrittenAsItsName()
        {
            var column = Table()[nameof(EatVisit.Payment)];

            Assert.Equal("Card", column.GetClrValue(EatPayment.Card));
            Assert.Equal("Cash", column.GetClrValue(3));
            Assert.Null(column.GetClrValue(null));
        }

        [Fact]
        public void AValueNoMemberHas_IsRefusedOnTheWayIn()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Table()[nameof(EatVisit.Payment)].GetClrValue((EatPayment)9));

            Assert.Contains("no name to store", ex.Message);
        }

        [Theory]
        [InlineData("Bank", EatPayment.Bank)]
        [InlineData("card", EatPayment.Card)]
        [InlineData("CASH", EatPayment.Cash)]
        [InlineData(" Bank ", EatPayment.Bank)]
        public void AStoredName_IsReadIgnoringCase(string stored, EatPayment expected)
        {
            var visit = Loaded("Payment", stored);

            Assert.Equal(expected, visit.Payment);
        }

        [Fact]
        public void ANullableEnum_ReadsANameOrNull()
        {
            var visit = Loaded("Refund", "Card");
            var none = Loaded("Refund", null);

            Assert.Equal(EatPayment.Card, visit.Refund);
            Assert.Null(none.Refund);
        }

        [Theory]
        [InlineData("Cheque")]
        [InlineData("2")]
        [InlineData("")]
        public void ANameNoMemberHas_OrANumber_FailsTheRead(string stored)
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                Loaded("Payment", stored));

            Assert.Contains("EatVisit.Payment", ex.Message);
            Assert.Contains("Bank, Card, Cash", ex.Message);
        }

        [Fact]
        public void ARowRead_ReadsAName_AsTheEnum()
        {
            var row = new ResultRow(new Dictionary<string, int> { ["Payment"] = 0 }, ["card"]);

            Assert.Equal(EatPayment.Card, row.Get<EatPayment>("Payment"));
            Assert.Equal(EatPayment.Card, row.Get<EatPayment?>("Payment"));
        }

        // ---- Queries -----------------------------------------------------------------------------

        [Fact]
        public void AnEquality_BindsTheName()
        {
            var (sql, parameters) = Parse(v => v.Payment == EatPayment.Card);

            Assert.Contains("[Payment]=@p0", sql);
            Assert.Equal("Card", OnlyValue(parameters));
        }

        [Fact]
        public void AClosureVariable_AndANullableEnum_BindTheName()
        {
            var refund = (EatPayment?)EatPayment.Bank;
            var payment = EatPayment.Cash;

            Assert.Equal("Bank", OnlyValue(Parse(v => v.Refund == refund).Parameters));
            Assert.Equal("Cash", OnlyValue(Parse(v => v.Payment != payment).Parameters));
            Assert.Equal("Cash", OnlyValue(Parse(v => payment == v.Payment).Parameters));
        }

        [Fact]
        public void AList_BindsTheNames()
        {
            EatPayment[] wanted = [EatPayment.Bank, EatPayment.Cash];
            var list = new List<EatPayment> { EatPayment.Card };

            var fromArray = OnlyValue(Parse(v => wanted.Contains(v.Payment)).Parameters);
            var fromList = OnlyValue(Parse(v => list.Contains(v.Payment)).Parameters);

            Assert.Equal(["Bank", "Cash"], ((IEnumerable<object>)fromArray!).Cast<string>().Order());
            Assert.Equal(["Card"], ((IEnumerable<object>)fromList!).Cast<string>());
        }

        [Fact]
        public void AnOrderComparison_IsRefused()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Parse(v => v.Payment > EatPayment.Bank));

            Assert.Contains("compare names", Assert.IsType<NotSupportedException>(ex.InnerException).Message);
        }

        [Fact]
        public void AnEnumStoredAsANumber_StillBindsTheNumber()
        {
            Assert.Equal(2, OnlyValue(Parse(v => v.AsNumber == EatPayment.Card).Parameters));
        }
    }
}
