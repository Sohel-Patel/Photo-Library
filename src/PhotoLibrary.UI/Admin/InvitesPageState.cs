using System.Globalization;
using PhotoLibrary.Contracts.Invites;

namespace PhotoLibrary.UI.Admin;

/// <summary>Where the invite that is shown as a QR code stands.</summary>
public enum InviteStage
{
    /// <summary>No invite is shown. The page has the label box and "Make an invite" (an invite is made only after a click).</summary>
    NotStarted,

    /// <summary>An invite is being made.</summary>
    Making,

    /// <summary>The QR code is shown and nobody has used it yet.</summary>
    Waiting,

    /// <summary>A phone used the invite and a new account was made.</summary>
    Used,

    /// <summary>The time is over and nobody used the invite.</summary>
    Expired,

    /// <summary>The invite was cancelled (from the list, or in another tab).</summary>
    Cancelled,

    /// <summary>No invite could be made (no usable address, or the server cannot be reached). <see cref="InvitesPageState.Message"/> says why.</summary>
    Problem,
}

/// <summary>
/// The rules of the admin's invites page (<c>/admin/invites</c>, task 4.6f), in plain C# so they can be tested without a browser.
/// The page calls <see cref="LoadAsync"/> when it opens (only the list: no invite is made), <see cref="MakeAsync"/> when the admin
/// clicks, <see cref="TickAsync"/> about once a second, <see cref="CancelAsync"/> for "Cancel invite" and <see cref="Leave"/> when the
/// page is closed. <b>Leaving the page does not cancel an invite</b> (owner's answer Q3): several invites may be open at once.
/// The secret code is only inside <see cref="Link"/>; this class never writes it anywhere, and the list never has it.
/// </summary>
public sealed class InvitesPageState(AdminClient client, TimeProvider clock)
{
    /// <summary>How often the server is asked while the shown invite waits.</summary>
    public const int PollSeconds = 2;

    private Guid? _shownId;
    private DateTimeOffset _lastPoll;
    private bool _polling;
    private int _generation;

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    /// <summary>The note the admin types before "Make an invite" (at most <see cref="InviteCreateRequest.MaxLabelLength"/> characters; the page also limits the box).</summary>
    public string Label { get; set; } = "";

    public InviteStage Stage { get; private set; } = InviteStage.NotStarted;

    /// <summary>The text of the QR code (a secret: only draw it as a picture, never show or log it). Null when there is no live invite shown.</summary>
    public string? Link { get; private set; }

    /// <summary>The addresses a phone may try, in plain words, for a person who types the address instead.</summary>
    public IReadOnlyList<string> Addresses { get; private set; } = [];

    /// <summary>When the shown invite stops working.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>The label the shown invite got (null: none).</summary>
    public string? ShownLabel { get; private set; }

    /// <summary>The name of the new account, once the shown invite is used.</summary>
    public string? UsedBy { get; private set; }

    /// <summary>A short message for the person: why no invite could be made, or why the last action did not work. Null when all is well.</summary>
    public string? Message { get; private set; }

    /// <summary>Open and recent invites, newest first. Never the codes.</summary>
    public IReadOnlyList<InviteListItem> Invites { get; private set; } = [];

    /// <summary>True until the list was read for the first time.</summary>
    public bool Loading { get; private set; } = true;

    /// <summary>Why the list could not be read, or null.</summary>
    public string? LoadError { get; private set; }

    public DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>Whole seconds left of the shown invite (0 when over, or when none is shown).</summary>
    public int SecondsLeft => ExpiresAt is { } end ? Math.Max(0, (int)Math.Ceiling((end - clock.GetUtcNow()).TotalSeconds)) : 0;

    /// <summary>The time left as the page shows it, for example "59:41".</summary>
    public string TimeLeftText
    {
        get
        {
            var seconds = SecondsLeft;
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
    }

    /// <summary>Reads the list. Makes no invite.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var outcome = await client.GetInvitesAsync(cancellationToken);
        Loading = false;
        if (outcome is { Ok: true, Value: { } list })
        {
            LoadError = null;
            Invites = list.OrderByDescending(i => i.CreatedAtUtc).ToList();
            ApplyToShown();
        }
        else
        {
            LoadError = outcome.Message ?? "The invites could not be read.";
        }

        Raise();
    }

    /// <summary>Makes an invite and shows it. The label box is emptied for the next one.</summary>
    public async Task MakeAsync(CancellationToken cancellationToken)
    {
        if (Stage == InviteStage.Making)
        {
            return;
        }

        var generation = ++_generation;
        var label = string.IsNullOrWhiteSpace(Label) ? null : Label.Trim();
        Stage = InviteStage.Making;
        Message = null;
        Link = null;
        UsedBy = null;
        _shownId = null;
        Raise();

        var outcome = await client.CreateInviteAsync(label, cancellationToken);
        if (generation != _generation)
        {
            return;
        }

        if (outcome is { Ok: true, Value: { } invite })
        {
            _shownId = invite.Id;
            Link = invite.InviteLink;
            Addresses = invite.Addresses;
            ExpiresAt = invite.ExpiresAtUtc;
            ShownLabel = label;
            Label = "";
            _lastPoll = clock.GetUtcNow();
            Stage = InviteStage.Waiting;
        }
        else
        {
            Stage = InviteStage.Problem;
            Message = outcome.CannotReach ? outcome.Message : (outcome.Message ?? "An invite could not be made.");
        }

        Raise();
        if (Stage == InviteStage.Waiting)
        {
            await LoadAsync(cancellationToken); // the new invite is in the list at once
        }
    }

    /// <summary>
    /// Called about once a second. While the shown invite waits it draws the countdown again and, every <see cref="PollSeconds"/>
    /// seconds, reads the list to see whether a phone used the invite.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        if (Stage != InviteStage.Waiting)
        {
            return;
        }

        var now = clock.GetUtcNow();
        if (ExpiresAt is { } end && end <= now)
        {
            // The time is over: ask once more, because a phone may have used it in the last second.
            _lastPoll = DateTimeOffset.MinValue;
        }

        if (_polling || (now - _lastPoll).TotalSeconds < PollSeconds)
        {
            Raise(); // only the countdown changed
            return;
        }

        _polling = true;
        _lastPoll = now;
        var generation = _generation;
        try
        {
            await LoadAsync(cancellationToken);
            if (generation == _generation && Stage == InviteStage.Waiting && ExpiresAt is { } over && over <= clock.GetUtcNow())
            {
                Stage = InviteStage.Expired;
                Link = null;
            }
        }
        finally
        {
            _polling = false;
        }

        Raise();
    }

    /// <summary>"Cancel invite" for one invite of the list (the shown one or another).</summary>
    public async Task CancelAsync(Guid inviteId, CancellationToken cancellationToken)
    {
        Message = null;
        var outcome = await client.CancelInviteAsync(inviteId, cancellationToken);
        if (!outcome.Ok && outcome.StatusCode != 404) // 404: it is gone already, the list read below shows that
        {
            Message = outcome.Message ?? "The invite could not be cancelled."; // 409 says "This invite was already used."
        }

        if (outcome.Ok && inviteId == _shownId)
        {
            Stage = InviteStage.Cancelled;
            Link = null;
        }

        await LoadAsync(cancellationToken);
    }

    /// <summary>
    /// The page is closed. Nothing is cancelled: the invites stay open until they are used, expire or are cancelled in the list.
    /// The link (the secret) is forgotten, so a later visit starts clean.
    /// </summary>
    public void Leave()
    {
        _generation++;
        Stage = InviteStage.NotStarted;
        Link = null;
        UsedBy = null;
        Message = null;
        _shownId = null;
        ExpiresAt = null;
    }

    // What the list says about the invite that is shown as a QR code.
    private void ApplyToShown()
    {
        if (_shownId is not { } id || Stage != InviteStage.Waiting)
        {
            return;
        }

        var item = Invites.FirstOrDefault(i => i.Id == id);
        if (item is null)
        {
            return;
        }

        switch (item.State)
        {
            case InviteStates.Used:
                Stage = InviteStage.Used;
                UsedBy = item.UsedByUserName;
                Link = null; // a used invite is worth nothing: do not keep it
                break;
            case InviteStates.Cancelled:
                Stage = InviteStage.Cancelled;
                Link = null;
                break;
            case InviteStates.Expired:
                Stage = InviteStage.Expired;
                Link = null;
                break;
        }
    }

    private void Raise() => Changed?.Invoke();
}
