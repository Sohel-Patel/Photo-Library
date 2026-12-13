using System.Net;
using System.Net.Sockets;
using System.Text;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.8e: the new parts of check 3.8 (Parts D and R, "Try again") and of check 3.R that need no phone.</summary>
public sealed class PhoneBackupFinalGateTests
{
    // ---------- Part D: which address of this computer the phone can reach ----------

    [Fact]
    public void PcAddress_IsTheOneOnTheSameNetworkAsThePhone()
    {
        var found = PhoneBackupAccessCheck.PcAddressOnTheNetworkOf("192.168.31.170", ["169.254.3.3", "10.0.0.7", "192.168.31.5", "192.168.56.1"]);

        Assert.Equal("192.168.31.5", found);
    }

    [Fact]
    public void PcAddress_IsNull_WhenTheComputerIsNotOnThePhonesNetwork()
    {
        Assert.Null(PhoneBackupAccessCheck.PcAddressOnTheNetworkOf("192.168.31.170", ["10.0.0.7", "192.168.56.1"]));
    }

    [Fact]
    public void PcAddress_IsNotTheAddressOfThePhoneItself()
    {
        Assert.Null(PhoneBackupAccessCheck.PcAddressOnTheNetworkOf("192.168.31.170", ["192.168.31.170"]));
    }

    // ---------- Part R: reading the screen of the Release app ----------

    private const string Dump = """
        <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
        <node index="0" text="Server address" resource-id="" class="android.widget.TextView" package="com.suhel.photos" content-desc="" checkable="false" checked="false" clickable="false" enabled="true" focusable="false" focused="false" scrollable="false" long-clickable="false" password="false" selected="false" bounds="[48,1072][1032,1144]" />
        <node index="1" text="" resource-id="" class="android.widget.EditText" package="com.suhel.photos" content-desc="" checkable="false" checked="false" clickable="true" enabled="true" focusable="true" focused="false" scrollable="false" long-clickable="false" password="true" selected="false" bounds="[48,1150][1032,1300]" />
        <node index="2" text="Backup now" resource-id="" class="android.widget.Button" package="com.suhel.photos" content-desc="" checkable="false" checked="false" clickable="true" enabled="false" focusable="true" focused="false" scrollable="false" long-clickable="false" password="false" selected="false" bounds="[48,1555][1032,1699]" />
        <node index="4" text="" resource-id="" class="android.view.View" package="com.suhel.photos" content-desc="Backup" checkable="false" checked="false" clickable="true" enabled="true" focusable="false" focused="false" scrollable="false" long-clickable="false" password="false" selected="false" bounds="[270,2098][540,2150]" />
        <node index="5" text="Backup" resource-id="" class="android.widget.TextView" package="com.suhel.photos" content-desc="" checkable="false" checked="false" clickable="false" enabled="true" focusable="false" focused="false" scrollable="false" long-clickable="false" password="false" selected="false" bounds="[0,0][0,0]" />
        <node index="3" text="Tom &amp; Jerry" resource-id="" class="android.view.View" package="com.suhel.photos" content-desc="" checkable="false" checked="false" clickable="false" enabled="true" focusable="false" focused="false" scrollable="false" long-clickable="false" password="false" selected="false" bounds="[0,0][0,0]" />
        </hierarchy>
        """;

    [Fact]
    public void ScreenNodes_ReadTextClassAndPlace()
    {
        var nodes = ScreenNodes.Parse(Dump);

        var label = nodes.First(n => n.Text == "Server address");
        Assert.Equal("android.widget.TextView", label.Class);
        Assert.Equal((540, 1108), label.Middle);
    }

    [Fact]
    public void ScreenNodes_KnowTextFieldsAndPasswordFields()
    {
        var field = ScreenNodes.Parse(Dump).Single(n => n.IsField);

        Assert.True(field.Password);
        Assert.True(field.Clickable);
    }

    [Fact]
    public void ScreenNodes_KnowAButtonThatIsSwitchedOff()
    {
        var button = ScreenNodes.Parse(Dump).Single(n => n.Text == "Backup now");

        Assert.False(button.Enabled);
        Assert.True(button.Clickable);
    }

    [Fact]
    public void ScreenNodes_DecodeXmlEntitiesInTheText()
    {
        Assert.Contains(ScreenNodes.Parse(Dump), n => n.Text == "Tom & Jerry");
    }

    [Fact]
    public void ScreenNodes_ATabIsABoxWithADescription_AndItsWordsInsideHaveNoPlace()
    {
        var nodes = ScreenNodes.Parse(Dump);

        var tab = nodes.Single(n => n.Description == "Backup");
        var words = nodes.Single(n => n.Text == "Backup");
        Assert.True(tab.HasPlace);
        Assert.True(tab.Clickable);
        Assert.False(words.HasPlace);
    }

    // ---------- "Try again": the go-between that refuses an upload start ----------

    [Fact]
    public async Task LinkProxy_RefuseUploadStarts_AnswersWith400_AndDoesNotPassTheRequestOn()
    {
        using var server = new SilentListener();
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = server.Port, RefuseUploadStarts = true };
        proxy.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("POST /api/v1/uploads HTTP/1.1\r\nHost: x\r\nUpload-Length: 5\r\n\r\n"));
        var buffer = new byte[200];
        var read = await stream.ReadAsync(buffer);

        Assert.StartsWith("HTTP/1.1 400", Encoding.ASCII.GetString(buffer, 0, read), StringComparison.Ordinal);
        Assert.Equal(1, proxy.RefusedStarts);
        Assert.Equal(0, server.BytesReceived);
    }

    [Fact]
    public async Task LinkProxy_RefuseUploadStarts_LeavesOtherRequestsAlone()
    {
        using var server = new SilentListener();
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = server.Port, RefuseUploadStarts = true };
        proxy.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("PATCH /api/v1/uploads/abc HTTP/1.1\r\n\r\n"));
        await server.WaitForBytesAsync();

        Assert.Equal(0, proxy.RefusedStarts);
        Assert.True(server.BytesReceived > 0);
    }

    [Fact]
    public async Task LinkProxy_RefuseUploadStarts_CanBeSwitchedOffAgain()
    {
        using var server = new SilentListener();
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = server.Port, RefuseUploadStarts = true };
        proxy.Start();
        proxy.RefuseUploadStarts = false;

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("POST /api/v1/uploads HTTP/1.1\r\n\r\n"));
        await server.WaitForBytesAsync();

        Assert.Equal(0, proxy.RefusedStarts);
        Assert.True(server.BytesReceived > 0);
    }

    /// <summary>A server that counts what it receives and never answers.</summary>
    private sealed class SilentListener : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private long _received;

        public SilentListener()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    var buffer = new byte[4096];
                    while (true)
                    {
                        var read = await client.GetStream().ReadAsync(buffer);
                        if (read == 0)
                        {
                            return;
                        }

                        Interlocked.Add(ref _received, read);
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
                {
                    // the test is over
                }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public long BytesReceived => Interlocked.Read(ref _received);

        public async Task WaitForBytesAsync()
        {
            for (var i = 0; i < 50 && BytesReceived == 0; i++)
            {
                await Task.Delay(50);
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
