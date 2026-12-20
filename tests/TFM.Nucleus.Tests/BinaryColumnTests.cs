namespace TFM.Nucleus.Tests
{
    public class BcScan : CoreObject<BcScan>
    {
        [DatabaseColumn(ColumnDataType.Binary)]
        public byte[]? Thumbprint { get => GetValue<byte[]>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.Binary, 16)]
        public byte[]? Fingerprint { get => GetValue<byte[]>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.LargeBinary)]
        public byte[]? Photo { get => GetValue<byte[]>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.LargeBinary, 32)]
        public byte[]? Recording { get => GetValue<byte[]>(); set => SetValue(value); }

        [DatabaseColumn(ColumnDataType.LargeBinary, ExternalStorage = true)]
        public byte[]? Archive { get => GetValue<byte[]>(); set => SetValue(value); }

        [DatabaseColumn]
        public byte[]? Plain { get => GetValue<byte[]>(); set => SetValue(value); }
    }

    public class BcBinaryText : CoreObject<BcBinaryText>
    {
        [DatabaseColumn(ColumnDataType.Binary)]
        public string? Name { get => GetValue<string>(); set => SetValue(value); }
    }

    public class BcBoundedExternal : CoreObject<BcBoundedExternal>
    {
        [DatabaseColumn(ColumnDataType.Binary, ExternalStorage = true)]
        public byte[]? Scan { get => GetValue<byte[]>(); set => SetValue(value); }
    }

    /// <summary>
    /// <see cref="ColumnDataType.Binary"/> and <see cref="ColumnDataType.LargeBinary"/>: a bounded
    /// and an unlimited binary column, on a byte[] property only. No database.
    /// </summary>
    public class BinaryColumnTests
    {
        private static TableSchema Table() => new(ObjectSchema.Get<BcScan>());

        [Theory]
        [InlineData(nameof(BcScan.Thumbprint), ColumnSchema.DefaultBoundedBinaryLength)]
        [InlineData(nameof(BcScan.Fingerprint), 16)]
        [InlineData(nameof(BcScan.Photo), ColumnSchema.MaxLength)]
        [InlineData(nameof(BcScan.Recording), ColumnSchema.MaxLength)]
        [InlineData(nameof(BcScan.Plain), ColumnSchema.MaxLength)]
        public void EachIsABinaryColumn_OfItsLength(string property, int length)
        {
            var column = Table()[property];

            Assert.Equal(ColumnTypeIntent.Binary, column.Intent);
            Assert.Equal(length, column.DataLength);
            Assert.Equal(typeof(byte[]), column.ClrType);
        }

        [Theory]
        [InlineData(nameof(BcScan.Thumbprint), "[VarBinary](8000) NULL")]
        [InlineData(nameof(BcScan.Fingerprint), "[VarBinary](16) NULL")]
        [InlineData(nameof(BcScan.Photo), "[VarBinary](max) NULL")]
        public void SqlServer_WritesVarbinaryOfThatLength(string property, string definition) =>
            Assert.Equal(definition, SqlServerTypeMapper.TypeDefinition(Table()[property]));

        [Fact]
        public void AnUnlimitedColumn_CanBeStoredExternally()
        {
            var archive = Table()[nameof(BcScan.Archive)];

            Assert.True(archive.ExternalStorage);
            Assert.True(archive.IsMax);
        }

        [Fact]
        public void TheSchemaCheck_MatchesTheLengthItWrote()
        {
            var dialect = new SqlServerSchemaDialect(null);
            var thumbprint = Table()[nameof(BcScan.Thumbprint)];

            Assert.True(dialect.ColumnMatches(thumbprint, new CatalogColumn { Name = "Thumbprint", TypeName = "varbinary", DataLength = 8000 }));
            Assert.False(dialect.ColumnMatches(thumbprint, new CatalogColumn { Name = "Thumbprint", TypeName = "varbinary", DataLength = -1 }));
        }

        [Theory]
        [InlineData(typeof(BcBinaryText), "Binary columns hold a byte[]")]
        [InlineData(typeof(BcBoundedExternal), "use ColumnDataType.LargeBinary")]
        public void ADeclarationThatCannotHold_FailsAtSchemaBuild(Type type, string reason)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => new TableSchema(ObjectSchema.Get(type)));

            Assert.Contains(reason, ex.Message);
        }
    }
}
