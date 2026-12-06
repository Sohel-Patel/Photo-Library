using PhotoLibrary.Server.Background;

namespace PhotoLibrary.Server.Thumbnails;

/// <summary>
/// The thumbnail job's wake-up bell. A saved upload (or a restore from the trash) rings it, so new photos get
/// thumbnails at once, not only at the next timer tick. How the bell works: <see cref="WakeSignal"/>.
/// </summary>
public sealed class ThumbnailSignal(TimeProvider time) : WakeSignal(time);
