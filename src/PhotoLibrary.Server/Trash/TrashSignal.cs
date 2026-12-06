using PhotoLibrary.Server.Background;

namespace PhotoLibrary.Server.Trash;

/// <summary>
/// The trash purge's wake-up bell. Empty trash rings it (and Delete forever, when the purge is busy),
/// so the background pass deletes the marked items at once. How the bell works: <see cref="WakeSignal"/>.
/// </summary>
public sealed class TrashSignal(TimeProvider time) : WakeSignal(time);
