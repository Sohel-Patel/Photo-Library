using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 5.3e: the switch "Automatic backup", its words, the note for updated phones and the help steps.</summary>
public sealed class AutomaticBackupScreenTests
{
    // "Now" is 11 Dec 2026, 16:00 UTC; the phone's time zone is UTC.
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 11, 16, 0, 0, TimeSpan.Zero));
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");
    private static readonly PermissionSnapshot AllAllowed = new(PhotoAccess.All, PhotoLocation: true, Notifications: true);

    private static BackupScreen Screen(BackupSummary? summary, bool on = true, bool wifiOnly = true) =>
        BackupScreen.From(
            new BackupStatus(BackupPhase.Idle, null, null, summary, null), null, AllAllowed, null, Time, Culture,
            BackupChoice.Everything, new AutoBackupView(on, wifiOnly));

    private static BackupSummary Summary(int waiting = 0, DateTimeOffset? lastFull = null, bool ranByHand = true) =>
        new(10, waiting, 0, 0, 0, 0, 0, null) { LastFullBackup = lastFull, RanByHand = ranByHand };

    [Fact]
    public void Card_ShowsTheLastFullBackupAndHowManyWait()
    {
        var card = Screen(Summary(waiting: 3, lastFull: new DateTimeOffset(2026, 12, 10, 21, 40, 0, TimeSpan.Zero))).Auto!;

        Assert.Equal("Last full backup yesterday at 21:40", card.LastFullLine);
        Assert.Equal("3 items are waiting.", card.WaitingLine);
        Assert.Null(card.StartsAfter);

        var never = Screen(Summary(ranByHand: false)).Auto!;
        Assert.Equal(BackupTexts.NoFullBackupYet, never.LastFullLine);
        Assert.Equal("Nothing is waiting.", never.WaitingLine);
        Assert.Equal(BackupTexts.AutoStartsAfterFirst, never.StartsAfter);
    }

    [Fact]
    public void Card_IsThereAlsoWhenSwitchedOff()
    {
        var card = Screen(Summary(lastFull: Time.GetUtcNow(), ranByHand: false), on: false).Auto!;

        Assert.False(card.On);
        Assert.Equal(BackupTexts.AutoOffText, card.Text);
        Assert.NotNull(card.LastFullLine);
        Assert.Null(card.StartsAfter);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Card_NeverPromisesAtOnce(bool wifiOnly)
    {
        var text = Screen(Summary(), wifiOnly: wifiOnly).Auto!.Text;

        Assert.Contains("about once a day, not at once", text);
        Assert.Contains("Android decides when", text);
        Assert.Equal(wifiOnly, text.Contains("Wi-Fi", StringComparison.Ordinal));
    }

    [Fact]
    public void SwitchOff_RemovesTheJobs()
    {
        var settings = new FakeSettings { AutoBackup = true };
        var plan = new Plan();
        var stopped = 0;
        var auto = new AutoBackupSwitch(settings, plan, () => stopped++);
        auto.Apply();

        auto.Set(false);

        Assert.False(plan.Planned);
        Assert.Equal(1, stopped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewNote_IsGoneAfterTheAnswer(bool turnOn)
    {
        var settings = new FakeSettings { AutoBackup = false, ShowAutoBackupNote = true };
        var plan = new Plan();
        var auto = new AutoBackupSwitch(settings, plan, () => { });
        Assert.True(auto.ShowNote);

        auto.AnswerNote(turnOn);

        Assert.False(auto.ShowNote);
        Assert.False(settings.ShowAutoBackupNote);
        Assert.Equal(turnOn, settings.AutoBackup);
        Assert.Equal(turnOn, plan.Planned);
    }

    [Fact]
    public void SetupPage_SaysThatBackupIsAutomatic()
    {
        Assert.StartsWith("Backup is automatic.", BackupSetup.AutomaticText);
        Assert.Contains("\"Backup now\"", BackupSetup.AutomaticText);
        Assert.Contains("Android decides when", BackupSetup.AutomaticText);
    }

    [Fact]
    public void SetupPage_WithTheSwitchOff_DoesNotSayAutomatic()
    {
        Assert.Equal(BackupSetup.AutomaticText, BackupSetup.AutomaticTextFor(on: true));
        Assert.StartsWith("Off.", BackupSetup.AutomaticTextFor(on: false));
    }

    [Theory]
    [InlineData("samsung", "Never sleeping apps")]
    [InlineData("OPPO", "Allow auto-launch")]
    [InlineData("realme", "Allow auto-launch")]
    [InlineData("OnePlus", "Allow auto-launch")]
    public void KnownMaker_SeesItsOwnSteps(string maker, string words)
    {
        Assert.Contains(BackgroundSteps.For(maker), step => step.Contains(words, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Google")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownPhone_SeesGeneralSteps(string? maker)
    {
        var steps = BackgroundSteps.For(maker);

        Assert.Contains(steps, step => step.Contains("Unrestricted", StringComparison.Ordinal));
        Assert.Equal(BackgroundSteps.NeverForceStop, steps[^1]);
    }

    private sealed class Plan : IAutoBackupPlan
    {
        public bool Planned { get; private set; }

        void IAutoBackupPlan.Plan(bool wifiOnly) => Planned = true;

        public void Remove() => Planned = false;
    }
}
