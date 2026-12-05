namespace PhotoLibrary.Core.Assets;

/// <summary>
/// When a photo or video was taken.
/// <see cref="Utc"/> is used to sort the timeline. <see cref="Local"/> is the clock time where
/// the photo was taken, used for the month folder and to show the time.
/// </summary>
public sealed record TakenDate(DateTime Utc, DateTime Local, DateSource Source);
