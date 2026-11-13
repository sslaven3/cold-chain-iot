using Cargo.Data.Models;

namespace Cargo.Tests;

public sealed class ReadingModelTests
{
    [Fact]
    public void CargoTempCJson_PreservesNullProbeValues()
    {
        var reading = new Reading
        {
            CargoTempCJson = "[9.58,null,9.57]"
        };

        Assert.Equal(3, reading.CargoTempC.Length);
        Assert.Equal(9.58f, reading.CargoTempC[0]);
        Assert.Null(reading.CargoTempC[1]);
        Assert.Equal(9.57f, reading.CargoTempC[2]);
    }

    [Fact]
    public void CargoTempCJson_NullInput_ProducesEmptyArray()
    {
        var reading = new Reading
        {
            CargoTempCJson = null
        };

        Assert.Empty(reading.CargoTempC);
    }
}
