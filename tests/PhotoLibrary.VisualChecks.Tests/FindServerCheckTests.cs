using System.Net;
using Makaretu.Dns;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The rules of check 4.9 Part A and of the 4.9c steps in check 4.1 Part B. No server, no network, no Administrator.</summary>
public sealed class FindServerCheckTests
{
    private const string Program = @"C:\Program Files\PhotoLibrary\PhotoLibrary.Server.exe";

    private static readonly Guid ServerId = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
    private static readonly IPAddress Own = IPAddress.Parse("192.168.1.5");

    private static readonly FirewallRule Discovery = new("True", "Inbound", "Allow", "Private", "UDP", "5353", Program, "LocalSubnet");

    private static Message RightAnnouncement()
    {
        const string instance = "PhotoLibrary-01234567._photolibrary._tcp.local";
        const string host = "photolibrary-01234567.local";
        var message = new Message { QR = true };
        message.Answers.Add(new PTRRecord { Name = MdnsListener.ServiceType, DomainName = instance });
        message.Answers.Add(new SRVRecord { Name = instance, Port = 5091, Target = host });
        message.Answers.Add(new TXTRecord { Name = instance, Strings = ["id=0123456789abcdef0123456789abcdef"] });
        message.Answers.Add(new ARecord { Name = host, Address = Own });
        return message;
    }

    [Fact]
    public void CheckServers_DoNotAnnounce()
    {
        // They run on copies with the same server id as the dev server. Only check 4.9 itself asks for it.
        foreach (var arguments in new[]
        {
            CopyServer.BuildArguments(@"C:\t\config.json", @"C:\t\storage", 51234, []),
            PublishedServer.BuildArguments(@"C:\t\PhotoLibrary.Server.dll", @"C:\t\config.json", @"C:\t\storage", 51234),
            TempServer.BuildCommand(@"C:\repo", @"C:\t\config.json", null).Arguments,
            TempServer.BuildCommand(@"C:\repo", @"C:\t\config.json", @"C:\pub\PhotoLibrary.Server.exe").Arguments,
        })
        {
            Assert.Equal("false", arguments[arguments.ToList().IndexOf("--AnnounceOnNetwork") + 1]);
        }

        var announcing = TempServer.BuildCommand(@"C:\repo", @"C:\t\config.json", null, announce: true).Arguments;
        Assert.Equal("true", announcing[announcing.ToList().IndexOf("--AnnounceOnNetwork") + 1]);
    }

    [Fact]
    public void RightAnnouncement_HasNoProblems()
    {
        Assert.Empty(MdnsListener.Problems(RightAnnouncement(), ServerId, 5091, [Own]));
    }

    [Fact]
    public void AnnouncementWithAnythingMoreOrWrong_IsAProblem()
    {
        var more = RightAnnouncement();
        more.Answers.OfType<TXTRecord>().Single().Strings.Add("version=0.3.0");
        Assert.Single(MdnsListener.Problems(more, ServerId, 5091, [Own]));

        var extraRecord = RightAnnouncement();
        extraRecord.AdditionalRecords.Add(new ARecord { Name = "grandmas-pc.local", Address = Own });
        Assert.Single(MdnsListener.Problems(extraRecord, ServerId, 5091, [Own]));

        Assert.Single(MdnsListener.Problems(RightAnnouncement(), ServerId, 5092, [Own])); // another port
        Assert.Single(MdnsListener.Problems(RightAnnouncement(), ServerId, 5091, [IPAddress.Parse("192.168.1.6")])); // not this PC
        Assert.NotEmpty(MdnsListener.Problems(RightAnnouncement(), Guid.NewGuid(), 5091, [Own])); // another server
    }

    [Fact]
    public void ServerWithEncryptedConnections_AnnouncesTheirPortToo_AndNothingElse()
    {
        // 4.1 Part B, 2026-12-31: the installed 0.6.0 service announces "tls=5093", and the check still wanted the id alone.
        var encrypted = RightAnnouncement();
        encrypted.Answers.OfType<TXTRecord>().Single().Strings.Add("tls=5093");

        Assert.Empty(MdnsListener.Problems(encrypted, ServerId, 5091, [Own], 5093));
        Assert.Single(MdnsListener.Problems(encrypted, ServerId, 5091, [Own])); // a server without it must not say it
        Assert.Single(MdnsListener.Problems(encrypted, ServerId, 5091, [Own], 5443)); // another port
        Assert.Single(MdnsListener.Problems(RightAnnouncement(), ServerId, 5091, [Own], 5093)); // it must say it
    }

    [Fact]
    public void ForbiddenWords_AreFoundInAPacket_WhateverTheirCapitals()
    {
        var message = RightAnnouncement();
        message.Answers.OfType<TXTRecord>().Single().Strings.Add("pc=GRANDMAS-PC");

        Assert.Equal(["grandmas-pc"], MdnsListener.WordsFoundIn(message.ToByteArray(), ["grandmas-pc", "0.3.0"]));
    }

    [Fact]
    public void CleanStop_TalksOnlyToTheGivenProcess()
    {
        var script = ConsoleStop.BuildScript(4242);

        Assert.Contains("AttachConsole(4242)", script);
        Assert.Contains("GenerateConsoleCtrlEvent(0, 0)", script); // Ctrl+C, to that console only
        Assert.DoesNotContain("Stop-Process", script);
    }

    [Fact]
    public void DiscoveryRule_ExactlyAsPlanned_IsAccepted()
    {
        Assert.True(Discovery.IsDiscoveryRuleFor(Program));
    }

    [Fact]
    public void DiscoveryRule_ThatIsWiderOrSwitchedOff_IsRefused()
    {
        foreach (var wrong in new[]
        {
            Discovery with { Enabled = "False" },
            Discovery with { Profile = "Any" },
            Discovery with { Profile = "Private, Public" },
            Discovery with { RemoteAddress = "Any" },
            Discovery with { RemoteAddress = "" },
            Discovery with { Protocol = "TCP" },
            Discovery with { LocalPort = "Any" },
            Discovery with { Program = @"C:\other.exe" },
        })
        {
            Assert.False(wrong.IsDiscoveryRuleFor(Program), wrong.ToString());
        }
    }

    [Fact]
    public void FirewallRule_IsReadWithItsRemoteAddress()
    {
        var rule = Assert.Single(FirewallRule.ParseList("""[{"Enabled":"True","RemoteAddress":"LocalSubnet","LocalPort":"5353"}]"""));

        Assert.Equal("LocalSubnet", rule.RemoteAddress);
    }

    [Fact]
    public void PartB_RefusesToStart_WhenTheDiscoveryRuleExists_AndNoticesOneThatIsLeft()
    {
        var clean = new MachineState(false, false, 0, false, false, false, false, false);
        var left = clean with { DiscoveryRules = 1 };

        Assert.Single(left.ReasonsNotToStart(5092));
        Assert.Single(MachineState.Differences(clean, left));
    }

    [Theory]
    [InlineData(false, false, "Service profile: Removed the profile.", true)]
    [InlineData(true, true, "Service profile: It will be removed at the next restart.", true)]
    [InlineData(true, false, "Service profile: It will be removed at the next restart.", false)] // nothing will remove it
    [InlineData(true, true, "Service profile: exit code 3", false)] // not said in the log
    [InlineData(false, true, "Service profile: Removed the profile.", false)] // a task was left behind
    public void ServiceProfile_MustBeGone_OrMarkedForTheNextRestart(bool exists, bool task, string log, bool isRight)
    {
        Assert.Equal(isRight, InstalledServiceCheck.ProfileIsCleanedUp(exists, task, [log]));
    }

    [Fact]
    public void NewNames_AreTheSameAsInTheInstallerAndTheProfileScript()
    {
        var folder = Path.Combine(TempServer.FindRepoRoot(AppContext.BaseDirectory, null), "deploy", "windows");
        var installer = File.ReadAllText(Path.Combine(folder, "PhotoLibrary.iss"));
        var script = File.ReadAllText(Path.Combine(folder, "remove-service-profile.ps1"));

        Assert.Contains($"#define DiscoveryRuleName \"{InstalledNames.DiscoveryRule}\"", installer);
        Assert.Contains($"#define ProfileTaskName \"{InstalledNames.ProfileTask}\"", installer);
        Assert.Contains($"$taskName = '{InstalledNames.ProfileTask}'", script);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(WindowsMachine.ServiceSid(InstalledNames.ServiceName).Value, script);
        }
    }
}
