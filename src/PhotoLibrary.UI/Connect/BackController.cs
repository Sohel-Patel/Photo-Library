namespace PhotoLibrary.UI.Connect;

/// <summary>
/// What the Android Back button needs while the app runs, and what it can do (task 3.3c). The rules are in
/// <see cref="BackButtonRules"/>; this class keeps the facts they need and runs the answer:
/// <list type="bullet">
/// <item>the page the person is on (told by the app's <c>BackWatch</c> component on every address change);</item>
/// <item>the questions that are open (each <c>ConfirmDialog</c> signs in with a "cancel me" action);</item>
/// <item>the selection of photos (the grid signs in with a "cancel" action while it is on);</item>
/// <item>where Connect was opened from ("Change server" in Settings or on the Login page say so before they go there);</item>
/// <item>how to go to another tab (<see cref="Navigate"/>, set by <c>BackWatch</c>).</item>
/// </list>
/// The phone's own Back callback asks <see cref="Current"/> to know whether Back is ours (then it is switched on) or not (then
/// MAUI's handling and Android's default stay in charge). One window means one controller, so it is a singleton.
/// </summary>
public sealed class BackController
{
    private readonly object _lock = new();
    private readonly List<Func<Task>> _questions = [];
    private readonly List<Func<Task>> _selections = []; // one in practice
    private int _viewers; // how many photo viewers say they are open (one in practice)
    private string _path = "";
    private string? _connectFrom; // "settings" or "login": where Connect was opened from

    /// <summary>The situation changed: the phone's Back callback looks at <see cref="Current"/> again.</summary>
    public event Action? Changed;

    /// <summary>Goes to a page (<c>""</c> = Photos, <c>settings</c>) and replaces the history entry. Set by the app's <c>BackWatch</c>.</summary>
    public Func<string, Task>? Navigate { get; set; }

    /// <summary>The photo viewer says it is open. The phone app paints the edges of the screen black while it is (see ScreenEdges).</summary>
    public bool ViewerIsOpen
    {
        get
        {
            lock (_lock)
            {
                return _viewers > 0;
            }
        }
    }

    /// <summary>What Back does right now.</summary>
    public BackAction Current
    {
        get
        {
            lock (_lock)
            {
                return BackButtonRules.Decide(Situation);
            }
        }
    }

    private BackSituation Situation => new(_path, _questions.Count > 0, _connectFrom, _viewers > 0, _selections.Count > 0);

    /// <summary>The address changed (a new page, or the viewer opened or closed). Leaving the Connect page forgets where it was opened from.</summary>
    public void PageChanged(string relativePath)
    {
        lock (_lock)
        {
            _path = relativePath; // as the browser shows it: "#viewer" at the end means the viewer is open
            if (BackButtonRules.NormalPath(_path) != "connect")
            {
                _connectFrom = null;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>"Change server" calls this just before it opens Connect. <paramref name="page"/> is <c>settings</c> or <c>login</c>: Back returns there.</summary>
    public void ConnectIsOpenedFrom(string page)
    {
        lock (_lock)
        {
            _connectFrom = page;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The photo viewer is open (it has added its history entry): Back is left to MAUI, which goes one step back and closes it.
    /// The viewer tells this itself, because the app is not always told about the <c>#viewer</c> address change. Dispose the result when the viewer is closed.
    /// </summary>
    public IDisposable ViewerOpened()
    {
        lock (_lock)
        {
            _viewers++;
        }

        Changed?.Invoke();
        return new ViewerRegistration(this);
    }

    /// <summary>A question is on the screen. <paramref name="cancel"/> answers it with "Cancel". Dispose the result when the question is gone.</summary>
    public IDisposable QuestionOpened(Func<Task> cancel) => SignIn(_questions, cancel);

    /// <summary>Photos are being selected. <paramref name="cancel"/> ends the selection. Dispose the result when it has ended.</summary>
    public IDisposable SelectionStarted(Func<Task> cancel) => SignIn(_selections, cancel);

    private CancelRegistration SignIn(List<Func<Task>> list, Func<Task> cancel)
    {
        lock (_lock)
        {
            list.Add(cancel);
        }

        Changed?.Invoke();
        return new CancelRegistration(this, list, cancel);
    }

    /// <summary>
    /// Does what the Back button means now. Returns what it did. <see cref="BackAction.LeaveToSystem"/> means: nothing, it is not ours.
    /// <see cref="BackAction.MoveToBackground"/> means: nothing here, the phone's callback moves the app to the background.
    /// </summary>
    public async Task<BackAction> HandleBackAsync()
    {
        Func<Task>? cancel = null;
        BackAction action;
        lock (_lock)
        {
            action = BackButtonRules.Decide(Situation);
            cancel = action switch
            {
                BackAction.CancelQuestion => _questions[^1], // the newest question is the one on top
                BackAction.EndSelection => _selections[^1],
                _ => null,
            };
        }

        switch (action)
        {
            case BackAction.CancelQuestion or BackAction.EndSelection:
                await cancel!();
                break;
            case BackAction.GoToPhotos:
                await GoAsync("");
                break;
            case BackAction.GoToSettings:
                await GoAsync("settings");
                break;
            case BackAction.GoToBackup:
                await GoAsync("backup");
                break;
            case BackAction.GoToConnect:
                await GoAsync("connect");
                break;
            case BackAction.GoToLogin:
                await GoAsync("login");
                break;
        }

        return action;
    }

    private Task GoAsync(string page) => Navigate?.Invoke(page) ?? Task.CompletedTask;

    private void SignOut(List<Func<Task>> list, Func<Task> cancel)
    {
        lock (_lock)
        {
            list.Remove(cancel);
        }

        Changed?.Invoke();
    }

    private void ViewerClosed()
    {
        lock (_lock)
        {
            _viewers = Math.Max(0, _viewers - 1);
        }

        Changed?.Invoke();
    }

    private sealed class ViewerRegistration(BackController owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                owner.ViewerClosed();
            }
        }
    }

    private sealed class CancelRegistration(BackController owner, List<Func<Task>> list, Func<Task> cancel) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                owner.SignOut(list, cancel);
            }
        }
    }
}
