using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Tests.Setup;

public class ByteFormatTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void Gigabytes_AreShownWithOneDecimal()
    {
        Assert.Equal("1.5 GB", ByteFormat.Gigabytes(Gb + Gb / 2));
        Assert.Equal("0.0 GB", ByteFormat.Gigabytes(0));
        Assert.Equal("931.3 GB", ByteFormat.Gigabytes(1000L * 1000 * 1000 * 1000)); // a "1 TB" disk, as Windows shows it
    }

    [Fact]
    public void WholeGigabytes_CutsOffTheRest()
    {
        Assert.Equal(1, ByteFormat.WholeGigabytes(Gb + Gb / 2));
        Assert.Equal(0, ByteFormat.WholeGigabytes(Gb - 1));
    }
}
