using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.UI.Components.Status;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The message about a download belongs to the app: it stays until the file is saved or the download failed.</summary>
public sealed class DownloadMessagesTests
{
    private readonly FakeTimeProvider _clock = new();
    private readonly Dictionary<string, TaskCompletionSource<DownloadOutcome>> _running = [];
    private readonly DownloadMessages _messages;

    public DownloadMessagesTests() => _messages = new DownloadMessages(
        (link, _, token) =>
        {
            Assert.False(token.CanBeCanceled); // closing the photo must not stop it
            return (_running[link] = new TaskCompletionSource<DownloadOutcome>()).Task;
        },
        _clock);

    private static DownloadOutcome Saved(string name) => new(DownloadResult.Saved, name, null);

    private static DownloadOutcome Failed(string why) => new(DownloadResult.NotSaved, null, why);

    [Fact]
    public async Task Message_StaysUntilTheFileIsSaved_AndThenGoesAwayByItself()
    {
        var download = _messages.DownloadAsync("/a", "beach.jpg");
        _clock.Advance(TimeSpan.FromHours(1));
        _messages.Close(_messages.All[0]); // not possible while the file is coming

        Assert.Equal("Saving beach.jpg to Downloads. Keep the app open.", Assert.Single(_messages.All).Text);

        _running["/a"].SetResult(Saved("beach (1).jpg"));
        await download;
        Assert.Equal("Saved beach (1).jpg in Downloads.", Assert.Single(_messages.All).Text);

        _clock.Advance(DownloadMessages.SavedStays);
        await WaitUntilAsync(() => _messages.All.Count == 0);
    }

    [Fact]
    public async Task FailedDownload_StaysUntilThePersonClosesIt()
    {
        var download = _messages.DownloadAsync("/a", "beach.jpg");
        _running["/a"].SetResult(Failed(DownloadTexts.Stopped));
        await download;
        _clock.Advance(TimeSpan.FromHours(1));

        var message = Assert.Single(_messages.All);
        Assert.Equal((DownloadMessageKind.Failed, DownloadTexts.Stopped), (message.Kind, message.Text));

        _messages.Close(message);
        Assert.Empty(_messages.All);
    }

    [Fact]
    public async Task UnexpectedError_IsAFailure_AndNotSavingForEver()
    {
        var download = _messages.DownloadAsync("/a", "beach.jpg");
        _running["/a"].SetException(new InvalidOperationException("something new"));
        await download;

        Assert.Equal(DownloadTexts.CannotSave, Assert.Single(_messages.All).Text);
    }

    [Fact]
    public async Task SecondDownload_DoesNotHideTheOneThatIsStillRunning()
    {
        _ = _messages.DownloadAsync("/a", "long video.mp4");
        var second = _messages.DownloadAsync("/b", "beach.jpg");
        _ = _messages.DownloadAsync("/a", "long video.mp4"); // tapped again: not loaded twice

        Assert.Equal(2, _messages.All.Count);

        _running["/b"].SetResult(Failed(DownloadTexts.Stopped));
        await second;
        _ = _messages.DownloadAsync("/c", "tree.jpg"); // the old failure makes room, the running video does not
        Assert.Equal(
            ["Saving tree.jpg to Downloads. Keep the app open.", "Saving long video.mp4 to Downloads. Keep the app open."],
            _messages.All.Select(message => message.Text));
    }

    [Fact]
    public async Task OnlyAFinishedMessage_HasACloseButton()
    {
        var download = _messages.DownloadAsync("/a", "beach.jpg");
        Assert.DoesNotContain("download-message-close", await FirstDraw.HtmlAsync<DownloadMessageList>(_messages, new BackController()));

        _running["/a"].SetResult(Saved("beach.jpg"));
        await download;
        Assert.Contains("download-message-close", await FirstDraw.HtmlAsync<DownloadMessageList>(_messages, new BackController()));
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }
}
