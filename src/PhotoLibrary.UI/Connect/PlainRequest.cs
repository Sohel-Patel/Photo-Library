namespace PhotoLibrary.UI.Connect;

/// <summary>
/// One request over plain HTTP that is on its way, from right before it is sent until its answer was read (task 5.4d). <see cref="ServerConnection"/>
/// counts them, so "encrypted from now on" is only true when none is left.
/// </summary>
public sealed class PlainRequest : IDisposable
{
    private readonly CancellationTokenSource _cut = new();
    private readonly Action<PlainRequest> _ended;
    private int _over;

    internal PlainRequest(Action<PlainRequest> ended) => _ended = ended;

    /// <summary>Cancelled when the app does not wait for this request: it moves to the encrypted address now.</summary>
    public CancellationToken Cut => _cut.Token;

    internal void WhenCut(Action action) => _cut.Token.Register(action);

    internal void ThrowIfCut()
    {
        if (_cut.IsCancellationRequested)
        {
            throw new IOException("The app uses the encrypted connection now. The plain one was closed.");
        }
    }

    internal void CutNow() => _cut.Cancel();

    /// <summary>The request is over. Calling it again does nothing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _over, 1) == 0)
        {
            _ended(this);
        }
    }
}
