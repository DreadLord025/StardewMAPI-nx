using Xunit;

namespace StardewMAPI.Nx.NativeStubs.Tests;

public sealed class PeImageInspectorTests
{
    [Fact]
    public void HasCliMetadata_ManagedFixtureAssembly_ReturnsTrue()
    {
        byte[] bytes = File.ReadAllBytes(TestWorkspace.FixtureAssemblyPath);

        Assert.True(PeImageInspector.HasCliMetadata(bytes));
        Assert.True(PeImageInspector.HasCliMetadata(TestWorkspace.FixtureAssemblyPath));
    }

    [Fact]
    public void HasCliMetadata_SyntheticNativePeWithoutComDescriptor_ReturnsFalse()
    {
        byte[] nativePe = SyntheticPe.Create(withCliMetadata: false);

        Assert.False(PeImageInspector.HasCliMetadata(nativePe));
    }

    [Fact]
    public void HasCliMetadata_SyntheticPeWithComDescriptor_ReturnsTrue()
    {
        byte[] managedPeHeader = SyntheticPe.Create(withCliMetadata: true);

        Assert.True(PeImageInspector.HasCliMetadata(managedPeHeader));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x4D, 0x5A })]
    [InlineData(new byte[] { 0x00, 0x01, 0x02, 0x03 })]
    [InlineData(new byte[] { 0x7F, 0x45, 0x4C, 0x46, 0x02, 0x01, 0x01, 0x00 })]
    public void HasCliMetadata_NonPeOrTruncatedBytes_ReturnsFalse(byte[] bytes)
    {
        Assert.False(PeImageInspector.HasCliMetadata(bytes));
    }

    [Fact]
    public void HasCliMetadata_TruncatedAtOptionalHeader_ReturnsFalse()
    {
        byte[] managedPeHeader = SyntheticPe.Create(withCliMetadata: true);

        Assert.False(PeImageInspector.HasCliMetadata(managedPeHeader.AsSpan(0, 0x80 + 60)));
    }
}
