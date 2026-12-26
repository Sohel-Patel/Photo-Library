using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PhotoLibrary.Server.Networking.Announcing;

/// <summary>
/// Asks Windows (its "Network List Manager") whether each connected network is Private or Public. .NET has no call for this, so the
/// Windows interfaces are written down here, only as far as they are used. The order of the methods is fixed by Windows.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsNetworkCategories
{
    private static readonly Guid NetworkListManagerClass = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");

    /// <summary>The category by adapter id. An adapter with several networks counts as Private only when all of them are.</summary>
    public static IReadOnlyDictionary<Guid, NetworkCategory> Read()
    {
        var result = new Dictionary<Guid, NetworkCategory>();
        var manager = (INetworkListManager)Activator.CreateInstance(Type.GetTypeFromCLSID(NetworkListManagerClass, throwOnError: true)!)!;
        manager.GetNetworkConnections(out var connections);
        while (connections.Next(1, out var connection, out var fetched) >= 0 && fetched == 1 && connection is not null)
        {
            connection.GetNetwork(out var network);
            connection.GetAdapterId(out var adapter);
            network.GetCategory(out var number);
            var category = number switch
            {
                0 => NetworkCategory.Public,
                1 => NetworkCategory.Private,
                2 => NetworkCategory.Domain,
                _ => NetworkCategory.Unknown,
            };
            result[adapter] = result.TryGetValue(adapter, out var earlier) && earlier != NetworkCategory.Private ? earlier : category;
        }

        return result;
    }

    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        void GetNetworks(int flags, [MarshalAs(UnmanagedType.IUnknown)] out object networks);

        void GetNetwork(Guid networkId, out INetwork network);

        void GetNetworkConnections(out IEnumNetworkConnections connections);
    }

    [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworkConnections
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object NewEnum();

        [PreserveSig]
        int Next(uint count, out INetworkConnection? connection, out uint fetched);
    }

    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        void GetNetwork(out INetwork network);

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool IsConnectedToInternet();

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool IsConnected();

        void GetConnectivity(out int connectivity);

        void GetConnectionId(out Guid connectionId);

        void GetAdapterId(out Guid adapterId);
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        void GetName([MarshalAs(UnmanagedType.BStr)] out string name);

        void SetName([MarshalAs(UnmanagedType.BStr)] string name);

        void GetDescription([MarshalAs(UnmanagedType.BStr)] out string description);

        void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);

        void GetNetworkId(out Guid networkId);

        void GetDomainType(out int domainType);

        void GetNetworkConnections(out IEnumNetworkConnections connections);

        void GetTimeCreatedAndConnected(out uint lowCreated, out uint highCreated, out uint lowConnected, out uint highConnected);

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool IsConnectedToInternet();

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool IsConnected();

        void GetConnectivity(out int connectivity);

        void GetCategory(out int category);
    }
}
