using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace ZapretGui.Core;

/// <summary>
/// Счётчики сетевых интерфейсов для графика. NetworkInterface.GetAllNetworkInterfaces()
/// на машине с Hyper-V, Npcap и VPN-фильтрами занимает десятки миллисекунд, а графику
/// нужен замер дважды в секунду. Поэтому список нужных адаптеров берётся у
/// NetworkInterface редко и кэшируется по GUID, а сами счётчики читаются одним вызовом
/// GetIfTable2 (iphlpapi) примерно за миллисекунду.
///
/// Набор адаптеров остаётся прежним: интерфейсы в состоянии Up, кроме Loopback и Tunnel.
/// </summary>
public static class NetworkCounters
{
    private const uint IfTypeSoftwareLoopback = 24;
    private const uint IfTypeTunnel = 131;
    private const uint IfOperStatusUp = 1;
    private const uint ErrorInsufficientBuffer = 122;

    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RefreshCooldown = TimeSpan.FromSeconds(2);

    private static readonly object Sync = new();
    private static HashSet<Guid>? _countedAdapters;
    private static long _refreshedAt;
    private static long _refreshAttemptedAt;

    /// <summary>
    /// Снимок счётчиков всех учитываемых адаптеров. Ошибки не бросает: пустой список
    /// означает, что читать счётчики сейчас не удалось.
    /// </summary>
    public static IReadOnlyList<AdapterTrafficSnapshot> Read()
    {
        var rows = ReadRows();
        if (rows.Count == 0) return Array.Empty<AdapterTrafficSnapshot>();

        var counted = EnsureAdapters(rows);
        if (counted.Count == 0) return Array.Empty<AdapterTrafficSnapshot>();

        var snapshots = new List<AdapterTrafficSnapshot>(counted.Count);
        foreach (var row in rows)
        {
            if (!IsCounted(row)) continue;
            if (!counted.Contains(row.InterfaceGuid)) continue;

            snapshots.Add(new AdapterTrafficSnapshot(
                row.InterfaceGuid.ToString("B"),
                Saturate((ulong)row.InUcastPkts + row.OutUcastPkts),
                Saturate(row.InOctets),
                Saturate(row.OutOctets)));
        }

        // Ни одного известного адаптера не нашлось (например, сменились GUID после
        // переустановки драйвера) — перечитываем список при следующем замере.
        if (snapshots.Count == 0) Invalidate();
        return snapshots;
    }

    /// <summary>Сбрасывает кэш адаптеров: следующий замер перечитает список у NetworkInterface.</summary>
    public static void Invalidate()
    {
        lock (Sync)
        {
            _countedAdapters = null;
            _refreshedAt = 0;
        }
    }

    private static HashSet<Guid> EnsureAdapters(IReadOnlyList<MibIfRow2> rows)
    {
        HashSet<Guid>? cached;
        long refreshedAt;
        lock (Sync)
        {
            cached = _countedAdapters;
            refreshedAt = _refreshedAt;
        }

        bool stale = refreshedAt == 0 ||
                     Stopwatch.GetElapsedTime(refreshedAt) >= CacheLifetime;
        if (!stale && cached is not null)
        {
            // Новый адаптер, которого в кэше нет, — единственный повод перечитать
            // список раньше срока: подключили VPN или сетевую карту.
            foreach (var row in rows)
            {
                if (!IsCounted(row)) continue;
                if (cached.Contains(row.InterfaceGuid)) continue;
                stale = true;
                break;
            }
        }

        if (!stale && cached is not null) return cached;

        return RefreshAdapters() ?? cached ?? new HashSet<Guid>();
    }

    private static HashSet<Guid>? RefreshAdapters()
    {
        lock (Sync)
        {
            if (_refreshAttemptedAt != 0 &&
                Stopwatch.GetElapsedTime(_refreshAttemptedAt) < RefreshCooldown)
                return null;
            _refreshAttemptedAt = Stopwatch.GetTimestamp();
        }

        var ids = new HashSet<Guid>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (Guid.TryParse(nic.Id, out var guid)) ids.Add(guid);
            }
        }
        catch
        {
            return null;
        }

        lock (Sync)
        {
            _countedAdapters = ids;
            _refreshedAt = Stopwatch.GetTimestamp();
        }
        return ids;
    }

    private static bool IsCounted(in MibIfRow2 row) =>
        row.OperStatus == IfOperStatusUp &&
        row.Type is not (IfTypeSoftwareLoopback or IfTypeTunnel) &&
        row.InterfaceGuid != Guid.Empty;

    private static List<MibIfRow2> ReadRows()
    {
        var rows = new List<MibIfRow2>(32);
        uint result = GetIfTable2(out IntPtr table);
        if (result == ErrorInsufficientBuffer)
        {
            // Таблица выросла между запросом и чтением — повторяем один раз.
            result = GetIfTable2(out table);
        }
        if (result != 0) return rows;

        try
        {
            int count = Marshal.ReadInt32(table);
            int rowSize = Marshal.SizeOf<MibIfRow2>();
            if (count <= 0) return rows;

            // MIB_IF_TABLE2 = { ULONG NumEntries; MIB_IF_ROW2 Table[]; } с выравниванием
            // строки до 8 байт, поэтому первая строка идёт со смещения 8.
            IntPtr rowPtr = IntPtr.Add(table, 8);
            for (int i = 0; i < count; i++, rowPtr = IntPtr.Add(rowPtr, rowSize))
                rows.Add(Marshal.PtrToStructure<MibIfRow2>(rowPtr));
        }
        finally
        {
            FreeMibTable(table);
        }

        return rows;
    }

    private static long Saturate(ulong value) => value > long.MaxValue ? long.MaxValue : (long)value;

    [DllImport("iphlpapi.dll")]
    private static extern uint GetIfTable2(out IntPtr table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr table);

    /// <summary>
    /// MIB_IF_ROW2 из ipmib.h. Поля объявлены в исходном порядке: раскладку задаёт
    /// неуправляемая структура, и любое переставленное поле сдвинет все счётчики.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Alias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }
}
