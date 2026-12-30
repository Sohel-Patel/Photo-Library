using Android.Content;
using Android.Net.Wifi;
using Android.OS;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The real "stay awake" locks of a backup (task 3.8c): a partial wake lock (the processor keeps running with the screen off) and a
/// Wi-Fi lock (Wi-Fi does not go to sleep). <see cref="BackupController"/> takes them ONCE when "Backup now" starts and lets them go
/// ONCE however the backup ends; this class only does what it is told and never throws. Both have the tag
/// <see cref="Tag"/>, so a check can ask the system (<c>dumpsys power</c>, <c>dumpsys wifi</c>) whether one is still held.
/// </summary>
public sealed class AndroidBackupLocks : IBackupLocks
{
    public const string Tag = "PhotoLibrary:backup";

    private readonly Context _context = Android.App.Application.Context;
    private PowerManager.WakeLock? _wake;
    private WifiManager.WifiLock? _wifi;

    /// <summary>True while this class holds a wake lock or a Wi-Fi lock (the app's own view; the check asks the system too).</summary>
    public bool IsHeld => _wake?.IsHeld == true || _wifi?.IsHeld == true;

    public void Acquire(TimeSpan? limit)
    {
        try
        {
            if (_wake is null && _context.GetSystemService(Context.PowerService) is PowerManager power)
            {
                _wake = power.NewWakeLock(WakeLockFlags.Partial, Tag);
                _wake?.SetReferenceCounted(false); // one Acquire, one Release: never a count that was forgotten
            }

            if (_wake is { IsHeld: false })
            {
                if (limit is { } time)
                {
                    _wake.Acquire((long)time.TotalMilliseconds);
                }
                else
                {
                    _wake.Acquire();
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"wake lock not taken: {exception.Message}");
        }

        try
        {
            if (_wifi is null && _context.ApplicationContext?.GetSystemService(Context.WifiService) is WifiManager wifi)
            {
                // The "high performance" mode keeps Wi-Fi at full speed while the screen is off. Android 14 marks the constant as old
                // (it behaves like the low-latency mode there); it is still the one mode that exists on every Android from 10 up.
#pragma warning disable CA1422
                _wifi = wifi.CreateWifiLock(Android.Net.WifiMode.FullHighPerf, Tag);
#pragma warning restore CA1422
                _wifi?.SetReferenceCounted(false);
            }

            if (_wifi is { IsHeld: false })
            {
                _wifi.Acquire();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"Wi-Fi lock not taken: {exception.Message}");
        }
    }

    public void Release()
    {
        try
        {
            if (_wake is { IsHeld: true })
            {
                _wake.Release();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"wake lock not released: {exception.Message}");
        }

        try
        {
            if (_wifi is { IsHeld: true })
            {
                _wifi.Release();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"Wi-Fi lock not released: {exception.Message}");
        }
    }
}
