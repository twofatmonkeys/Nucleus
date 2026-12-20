namespace TFM.Nucleus.IntegrationTests
{
    /// <summary>
    /// ColumnDataType.Binary and LargeBinary end to end: a bounded and an unlimited binary column
    /// keep the bytes they are given, a large value included, and the schema reads back as current.
    /// </summary>
    public abstract class BinaryColumnIntegrationTests(DatabaseFixture fixture)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task BoundedAndUnlimitedColumns_KeepTheirBytes()
        {
            var manager = fixture.RequireManager();
            var marker = $"bc-{Guid.NewGuid():N}";
            var fingerprint = Guid.NewGuid().ToByteArray();
            var photo = new byte[100_000];
            new Random(7).NextBytes(photo);
            try
            {
                var blob = new IntBinaryBlob { Marker = marker, Fingerprint = fingerprint, Photo = photo };
                await manager.SaveAsync(blob, Ct);

                var loaded = await manager.LoadByIDAsync<IntBinaryBlob>(blob.ID, Ct);

                Assert.Equal(fingerprint, loaded!.Fingerprint);
                Assert.Equal(photo, loaded.Photo);
                Assert.Equal(DataProviderStatus.Ok, await fixture.Provider!.CheckSchemaIsCurrentAsync());
            }
            finally
            {
                await manager.DeleteWhereAsync<IntBinaryBlob>(b => b.Marker == marker, Ct);
            }
        }
    }
}
