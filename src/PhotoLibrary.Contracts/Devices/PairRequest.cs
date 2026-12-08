using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Devices;

/// <summary>Body of <c>POST /api/v1/devices/pair</c> (no login): the phone gives the code it read from the QR code.</summary>
public sealed class PairRequest
{
    /// <summary>The secret code from the QR code. (A longer limit than a real code, so a wrong length is answered "not valid", not "bad request".)</summary>
    [Required, MaxLength(200)]
    public string Code { get; init; } = "";

    /// <summary>A name the person will recognise in the device list, e.g. "Pixel 8".</summary>
    [Required, MaxLength(100)]
    public string DeviceName { get; init; } = "";
}
