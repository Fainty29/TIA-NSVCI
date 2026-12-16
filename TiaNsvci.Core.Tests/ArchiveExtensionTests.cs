using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class ArchiveExtensionTests
    {
        [Fact]
        public void ap21_maps_to_zap21() =>
            Assert.Equal(".zap21", ArchiveExtension.FromProjectExtension(".ap21"));

        [Fact]
        public void ap20_maps_to_zap20() =>
            Assert.Equal(".zap20", ArchiveExtension.FromProjectExtension(".ap20"));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(".txt")]
        [InlineData(".ap")]
        public void unknown_falls_back_to_zap20(string ext) =>
            Assert.Equal(".zap20", ArchiveExtension.FromProjectExtension(ext));

        [Theory]
        [InlineData(".zap20")]
        [InlineData(".zap21")]
        [InlineData(".ZAP21")]
        public void IsArchive_accepts_zap20_zap21_upper_case(string ext) =>
            Assert.True(ArchiveExtension.IsArchive(ext));

        [Theory]
        [InlineData(".zip")]
        [InlineData(".ap21")]
        [InlineData(".zap")]
        [InlineData(null)]
        public void IsArchive_rejects_zip_and_ap21(string ext) =>
            Assert.False(ArchiveExtension.IsArchive(ext));
    }
}
