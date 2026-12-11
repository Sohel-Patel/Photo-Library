using Android.Content;
using Android.Net;
using Android.OS;
using AndroidX.Core.Content;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The network watcher and the battery watcher (task 3.8c). It listens to Android (the default network and its "metered" flag; the
/// battery level and the charger) and rings <see cref="Changed"/> only when the facts of <see cref="DeviceConditions"/> changed, which
/// is the pause hook of <see cref="BackupController"/> ("Wi-Fi only" on mobile data, battery below 15 %). How the raw readings
/// become those facts is plain C# in <see cref="DeviceConditionRules"/>, tested on the PC. The watchers live as long as the app's
/// process, which the foreground service keeps alive during a backup.
/// </summary>
public sealed class AndroidDeviceConditions : IDeviceConditions, IDisposable
{
    private readonly Context _context = Android.App.Application.Context;
    private readonly ConnectivityManager? _connectivity;
    private readonly NetworkWatcher _networkWatcher;
    private readonly BatteryReceiver _batteryReceiver;
    private readonly Lock _lock = new();
    private DeviceConditions _current;
    private int? _battery;
    private bool _charging;

    public AndroidDeviceConditions()
    {
        _connectivity = _context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
        _networkWatcher = new NetworkWatcher(this);
        _batteryReceiver = new BatteryReceiver(this);

        // The battery broadcast is "sticky": registering gives the newest reading at once.
        var sticky = ContextCompat.RegisterReceiver(_context, _batteryReceiver, new IntentFilter(Intent.ActionBatteryChanged), ContextCompat.ReceiverNotExported);
        if (sticky is not null)
        {
            ReadBattery(sticky, raise: false);
        }

        try
        {
            _connectivity?.RegisterDefaultNetworkCallback(_networkWatcher);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"network watcher not started: {exception.Message}");
        }

        _current = new DeviceConditions(ReadNetwork(), _battery, _charging);
    }

    public event Action? Changed;

    public DeviceConditions Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _connectivity?.UnregisterNetworkCallback(_networkWatcher);
            _context.UnregisterReceiver(_batteryReceiver);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Already gone: nothing to do.
        }
    }

    private NetworkKind ReadNetwork()
    {
        var network = _connectivity?.ActiveNetwork;
        var capabilities = network is null ? null : _connectivity?.GetNetworkCapabilities(network);
        return DeviceConditionRules.NetworkFrom(
            hasNetwork: capabilities is not null,
            // Not "validated": a home Wi-Fi with no internet still reaches the home server.
            canReachInternet: capabilities?.HasCapability(NetCapability.Internet) == true,
            isNotMetered: capabilities?.HasCapability(NetCapability.NotMetered) == true);
    }

    private void ReadBattery(Intent intent, bool raise)
    {
        var level = intent.GetIntExtra(BatteryManager.ExtraLevel, -1);
        var scale = intent.GetIntExtra(BatteryManager.ExtraScale, -1);
        var status = intent.GetIntExtra(BatteryManager.ExtraStatus, -1);
        _battery = DeviceConditionRules.BatteryPercentFrom(level, scale);
        _charging = DeviceConditionRules.IsCharging(status);
        if (raise)
        {
            Update();
        }
    }

    private void Update()
    {
        bool changed;
        lock (_lock)
        {
            var next = new DeviceConditions(ReadNetwork(), _battery, _charging);
            changed = next != _current;
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private sealed class NetworkWatcher(AndroidDeviceConditions owner) : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network) => owner.Update();

        public override void OnLost(Network network) => owner.Update();

        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities) => owner.Update();
    }

    private sealed class BatteryReceiver(AndroidDeviceConditions owner) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent is not null)
            {
                owner.ReadBattery(intent, raise: true);
            }
        }
    }
}
