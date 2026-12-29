#if DEBUG
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Mobile.DebugEngine;

// DEBUG BUILDS ONLY: the whole file is inside one #if DEBUG (see DebugEngineHost). Opened only by check 3.7 (through
// Blazor.navigateTo("engine-test")): it is not in the bottom bar and no other page links to it.

/// <summary>
/// The Debug engine page: Run, Stop, Pause, Resume, "fingerprints only" and one box for test commands, and the numbers as text with
/// test ids (and machine-readable <c>data-</c> parts) for check 3.7. It is a plain C# component, so the file can sit inside #if DEBUG
/// (a .razor file cannot).
/// </summary>
[Route(DebugEnginePage.RouteText)]
public sealed class DebugEnginePage : ComponentBase, IDisposable
{
    public const string RouteText = "/engine-test";

    private string _command = "";
    private (BackupSummary Summary, IReadOnlyList<BackupItemInfo> Items)? _list;
    private Timer? _timer;

    [Inject]
    private DebugEngineHost Host { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        Host.Changed += OnChanged;
        await Host.EnsureReadyAsync();
        await ReloadAsync();
        _timer = new Timer(_ => OnChanged(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void OnChanged() => _ = InvokeAsync(async () =>
    {
        await ReloadAsync();
        StateHasChanged();
    });

    private async Task ReloadAsync()
    {
        try
        {
            _list = await Host.ReadListAsync();
        }
        catch (ObjectDisposedException)
        {
            // The list was just replaced ("reset list"): the next draw reads the new one.
        }
    }

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        var progress = Host.Progress;
        var result = Host.Result;
        var seq = 0;

        b.OpenElement(seq++, "div");
        b.AddAttribute(seq++, "class", "engine-test");

        b.OpenElement(seq++, "h1");
        b.AddContent(seq++, "Engine test (Debug)");
        b.CloseElement();

        Button(b, ref seq, "engine-run", "Run", () => _ = Host.StartRunAsync());
        Button(b, ref seq, "engine-stop", "Stop", Host.StopRun);
        Button(b, ref seq, "engine-pause", "Pause", Host.PauseRun);
        Button(b, ref seq, "engine-resume", "Resume", Host.ResumeRun);
        Button(b, ref seq, "engine-hash", "Fingerprints only", () => _ = Host.HashOnlyAsync());

        b.OpenElement(seq++, "input");
        b.AddAttribute(seq++, "type", "text");
        b.AddAttribute(seq++, "data-testid", "engine-command");
        b.AddAttribute(seq++, "value", _command);
        b.AddAttribute(seq++, "oninput", EventCallback.Factory.Create<ChangeEventArgs>(this, e => _command = e.Value?.ToString() ?? ""));
        b.CloseElement();
        Button(b, ref seq, "engine-do", "Do", () => _ = Host.RunCommandAsync(_command));
        Line(b, ref seq, "engine-sqlite", $"SQLite: {Host.SqliteText}", ("data-ok", Host.SqliteOk ? "true" : "false"), ("data-version", Host.SqliteText));

        Line(b, ref seq, "engine-status",
            progress is null
                ? (Host.IsRunning ? "starting..." : "idle")
                : $"{progress.Stage} {progress.ItemNumber}/{progress.ItemCount} {progress.FileName} {Mb(progress.BytesDone)}/{Mb(progress.BytesTotal)} MB",
            ("data-running", Host.IsRunning ? "true" : "false"),
            ("data-paused", Host.Pause.IsPaused ? "true" : "false"),
            ("data-runs-started", Host.RunsStarted.ToString(CultureInfo.InvariantCulture)),
            ("data-runs-ended", Host.RunsEnded.ToString(CultureInfo.InvariantCulture)),
            ("data-stage", progress?.Stage.ToString() ?? ""),
            ("data-item", progress?.ItemNumber.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-items", progress?.ItemCount.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-file", progress?.FileName ?? ""),
            ("data-bytes-done", progress?.BytesDone.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-bytes-total", progress?.BytesTotal.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-run-bytes", progress?.RunBytesSent.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-speed", progress?.BytesPerSecond.ToString("0", CultureInfo.InvariantCulture) ?? ""),
            ("data-reason", progress?.Reason ?? ""));

        Line(b, ref seq, "engine-result",
            result is null ? "no result yet" : $"{result.Kind}: {result.Message}",
            ("data-kind", result?.Kind.ToString() ?? ""),
            ("data-message", result?.Message ?? ""),
            ("data-reason", result?.Reason ?? ""),
            ("data-not-backed-up", result?.ItemsNotBackedUp.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-confirmed", result?.ItemsConfirmed.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-uploaded", result?.ItemsUploaded.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("data-bytes-sent", result?.BytesSent.ToString(CultureInfo.InvariantCulture) ?? ""));

        var s = _list?.Summary;
        Line(b, ref seq, "engine-summary",
            s is null ? "no list yet" : $"backed up {s.BackedUp}, waiting {s.Waiting}, not accepted {s.NotAcceptedType}+{s.NotAcceptedRefused}, too big {s.TooBig}, deleted on server {s.DeletedOnServer}, skipped {s.SkippedStillWriting}",
            ("data-backed-up", Num(s?.BackedUp)),
            ("data-waiting", Num(s?.Waiting)),
            ("data-not-accepted-type", Num(s?.NotAcceptedType)),
            ("data-not-accepted-refused", Num(s?.NotAcceptedRefused)),
            ("data-too-big", Num(s?.TooBig)),
            ("data-deleted-on-server", Num(s?.DeletedOnServer)),
            ("data-skipped", Num(s?.SkippedStillWriting)),
            ("data-outside", Num(s?.OutsideChoiceCount)),
            ("data-nothing-in-choice", s is { NothingInChoice: true } ? "true" : "false"),
            ("data-albums", string.Join("|", s?.NotBackedUpAlbums.Select(a => $"{a.Name}={a.Count}") ?? [])));

        Line(b, ref seq, "engine-io", $"files opened {Host.FilesOpened}, bytes read {Host.BytesRead}, list calls {Host.ListCalls}",
            ("data-files-opened", Host.FilesOpened.ToString(CultureInfo.InvariantCulture)),
            ("data-items-read", string.Join("|", Host.ItemsRead)),
            ("data-bytes-read", Host.BytesRead.ToString(CultureInfo.InvariantCulture)),
            ("data-list-calls", Host.ListCalls.ToString(CultureInfo.InvariantCulture)));

        Line(b, ref seq, "engine-hash-result", Host.HashResult, ("data-text", Host.HashResult));
        Line(b, ref seq, "engine-command-result", Host.CommandResult, ("data-text", Host.CommandResult), ("data-busy", Host.IsBusy ? "true" : "false"), ("data-count", Host.CommandsDone.ToString(CultureInfo.InvariantCulture)));


        b.OpenElement(seq++, "ul");
        b.AddAttribute(seq++, "data-testid", "engine-items");
        foreach (var item in _list?.Items ?? [])
        {
            b.OpenElement(seq++, "li");
            b.AddAttribute(seq++, "data-testid", "engine-item");
            b.AddAttribute(seq++, "data-name", item.FileName);
            b.AddAttribute(seq++, "data-id", item.ItemId);
            b.AddAttribute(seq++, "data-state", item.State.ToString());
            b.AddAttribute(seq++, "data-reason", item.NotAcceptedReason?.ToString() ?? "");
            b.AddAttribute(seq++, "data-tries", item.Tries.ToString(CultureInfo.InvariantCulture));
            b.AddAttribute(seq++, "data-offset", item.LastOffset.ToString(CultureInfo.InvariantCulture));
            b.AddAttribute(seq++, "data-size", item.SizeBytes.ToString(CultureInfo.InvariantCulture));
            b.AddAttribute(seq++, "data-sha", item.Sha256 ?? "");
            b.AddAttribute(seq++, "data-sent", item.SentByThisPhone ? "true" : "false");
            b.AddAttribute(seq++, "data-gone", item.IsGone ? "true" : "false");
            b.AddAttribute(seq++, "data-problem", item.LastProblem ?? "");
            b.AddContent(seq++, $"{item.FileName}: {item.State}");
            b.CloseElement();
        }

        b.CloseElement();

        b.OpenElement(seq++, "pre");
        b.AddAttribute(seq++, "data-testid", "engine-log");
        b.AddContent(seq++, string.Join('\n', Host.LogLines.TakeLast(300)));
        b.CloseElement();

        b.CloseElement();
    }

    private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);

    private static string Num(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static void Line(RenderTreeBuilder b, ref int seq, string testId, string text, params (string Name, string Value)[] data)
    {
        b.OpenElement(seq++, "p");
        b.AddAttribute(seq++, "data-testid", testId);
        foreach (var (name, value) in data)
        {
            b.AddAttribute(seq++, name, value);
        }

        b.AddContent(seq++, text);
        b.CloseElement();
    }

    private static void Button(RenderTreeBuilder b, ref int seq, string testId, string text, Action onClick)
    {
        b.OpenElement(seq++, "button");
        b.AddAttribute(seq++, "type", "button");
        b.AddAttribute(seq++, "data-testid", testId);
        b.AddAttribute(seq++, "onclick", EventCallback.Factory.Create(onClick.Target ?? new object(), onClick));
        b.AddContent(seq++, text);
        b.CloseElement();
    }

    public void Dispose()
    {
        Host.Changed -= OnChanged;
        _timer?.Dispose();
    }
}
#endif
