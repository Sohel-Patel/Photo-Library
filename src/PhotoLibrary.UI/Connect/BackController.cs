namespace PhotoLibrary.UI.Connect;

/// <summary>
/// What the Android Back button needs while the app runs, and what it can do (task 3.3c). The rules are in
/// <see cref="BackButtonRules"/>; this class keeps the facts they need and runs the answer:
/// <list type="bullet">
/// <item>the page the person is on (told by the app's <c>BackWatch</c> component on every address change);</item>
/// <item>the questions that are open (each <c>ConfirmDialog</c> signs in with a "cancel me" action);</item>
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
    private string _path = "";
    private string? _connectFrom; // "settings" or "login": where Connect was opened from

    /// <summary>The situation changed: the phone's Back callback looks at <see cref="Current"/> again.</summary>
    public event Action? Changed;

    /// <summary>Goes to a page (<c>""</c> = Photos, <c>settings</c>) and replaces the history entry. Set by the app's <c>BackWatch</c>.</summary>
    public Func<string, Task>? Navigate { get; set; }

    /// <summary>What Back does right now.</summary>
    public BackAction Current
    {
        get
        {
            lock (_lock)
            {
                return BackButtonRules.Decide(new BackSituation(_path, _questions.Count > 0, _connectFrom));
            }
        }
    }

    /// <summary>The page changed. Leaving the Connect page forgets where it was opened from.</summary>
    public void PageChanged(string relativePath)
    {
        lock (_lock)
        {
            _path = BackButtonRules.NormalPath(relativePath);
            if (_path != "connect")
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

    /// <summary>A question is on the screen. <paramref name="cancel"/> answers it with "Cancel". Dispose the result when the question is gone.</summary>
    public IDisposable QuestionOpened(Func<Task> cancel)
    {
        lock (_lock)
        {
            _questions.Add(cancel);
        }

        Changed?.Invoke();
        return new QuestionRegistration(this, cancel);
    }

    /// <summary>
    /// Does what the Back button means now. Returns what it did; <see cref="BackAction.LeaveToSystem"/> means: nothing, it is not ours.
    /// </summary>
    public async Task<BackAction> HandleBackAsync()
    {
        Func<Task>? cancel = null;
        BackAction action;
        lock (_lock)
        {
            action = BackButtonRules.Decide(new BackSituation(_path, _questions.Count > 0, _connectFrom));
            if (action == BackAction.CancelQuestion)
            {
                cancel = _questions[^1]; // the newest question is the one on top
            }
        }

        switch (action)
        {
            case BackAction.CancelQuestion:
                await cancel!();
                break;
            case BackAction.GoToPhotos:
                await GoAsync("");
                break;
            case BackAction.GoToSettings:
                await GoAsync("settings");
                break;
            case BackAction.GoToLogin:
                await GoAsync("login");
                break;
        }

        return action;
    }

    private Task GoAsync(string page) => Navigate?.Invoke(page) ?? Task.CompletedTask;

    private void QuestionClosed(Func<Task> cancel)
    {
        lock (_lock)
        {
            _questions.Remove(cancel);
        }

        Changed?.Invoke();
    }

    private sealed class QuestionRegistration(BackController owner, Func<Task> cancel) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                owner.QuestionClosed(cancel);
            }
        }
    }
}
