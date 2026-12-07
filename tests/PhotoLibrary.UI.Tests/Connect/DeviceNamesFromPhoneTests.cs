using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The name of the phone in the person's device list.</summary>
public sealed class DeviceNamesFromPhoneTests
{
    [Fact]
    public void PhoneName_IsUsedAsItIs_WithoutAndroidInFront()
    {
        Assert.Equal("Galaxy S21 FE", DeviceNames.FromPhone("Galaxy S21 FE", "SM-G990B2"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PhoneWithoutAName_UsesTheModel(string? name)
    {
        Assert.Equal("SM-G990B2", DeviceNames.FromPhone(name, "SM-G990B2"));
    }

    [Fact]
    public void PhoneWithoutNameAndModel_GetsAGenericName()
    {
        Assert.Equal(DeviceNames.UnknownPhone, DeviceNames.FromPhone(null, "  "));
    }

    [Fact]
    public void DeviceName_IsCutTo100Characters()
    {
        // The server refuses a device name over 100 characters, and then nobody could log in.
        var name = DeviceNames.FromPhone(new string('x', 250), null);

        Assert.Equal(DeviceNames.MaxLength, name.Length);
        Assert.Equal(100, DeviceNames.MaxLength);
    }

    [Fact]
    public void SpacesAndLineBreaks_AreRemoved()
    {
        Assert.Equal("My phone", DeviceNames.FromPhone("  My phone\r\n", null));
    }
}
