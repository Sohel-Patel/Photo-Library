using System.Net;
using System.Net.Sockets;
using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The Release server of check 2.4 (never started or published in these tests).</summary>
public sealed class PublishedServerTests
{
    [Fact]
    public void PublishedServer_ArgumentsUseTheGivenFolderAndPort()
    {
        var arguments = PublishedServer.BuildArguments(@"C:\t\publish\PhotoLibrary.Server.dll", @"C:\t\config.json", @"C:\t\storage", 51234);

        Assert.Equal(@"C:\t\publish\PhotoLibrary.Server.dll", arguments[0]);
        Assert.Equal(@"C:\t\config.json", ValueAfter(arguments, "--ConfigFile"));
        Assert.Equal(@"C:\t\storage", ValueAfter(arguments, "--StorageRoot"));
        Assert.Equal("51234", ValueAfter(arguments, "--Port"));
        Assert.Equal("false", ValueAfter(arguments, "--ListenOnNetwork")); // this computer only
        Assert.DoesNotContain(arguments, argument => argument.Contains(".devdata", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FreePort_IsNotInUse()
    {
        var port = PublishedServer.FindFreePort();

        // If the port were in use, this would throw.
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        listener.Stop();
        Assert.NotEqual(5080, port);
    }

    private static string ValueAfter(IReadOnlyList<string> arguments, string name) =>
        arguments[arguments.ToList().IndexOf(name) + 1];
}
