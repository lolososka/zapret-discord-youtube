using System.Diagnostics;
using System.Net.NetworkInformation;
using ZapretGui.Core;

namespace ZapretGui.Smoke;

/// <summary>
/// Проверки «горячих» замеров. График панели опрашивает сетевые счётчики дважды в секунду,
/// и раньше каждый замер стоил десятки миллисекунд — при свёрнутом окне это давало
/// заметный холостой расход процессора. Здесь фиксируется и состав адаптеров
/// (он не должен отличаться от прежнего), и стоимость замера.
/// </summary>
internal static class PerformanceSmoke
{
    private static int _checks;

    public static int Run()
    {
        _checks = 0;

        NetworkCountersMatchNetworkInterface();
        NetworkCounterReadIsCheap();
        WinwsProbeIsCheapAndStable();
        ServiceProbeMatchesScQuery();

        return _checks;
    }

    private static void Check(bool value, string message)
    {
        _checks++;
        if (!value) throw new InvalidOperationException(message);
    }

    private static HashSet<string> ExpectedAdapterIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (Guid.TryParse(nic.Id, out var guid)) ids.Add(guid.ToString("B"));
        }
        return ids;
    }

    private static void NetworkCountersMatchNetworkInterface()
    {
        var expected = ExpectedAdapterIds();
        var actual = NetworkCounters.Read()
            .Select(snapshot => snapshot.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Check(expected.SetEquals(actual),
            "GetIfTable2 must expose exactly the interfaces NetworkInterface reported: " +
            $"expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");

        foreach (var snapshot in NetworkCounters.Read())
        {
            Check(snapshot.Packets >= 0 && snapshot.ReceivedBytes >= 0 && snapshot.SentBytes >= 0,
                "Adapter counters must never be negative (unsigned values are saturated).");
            Check(!string.IsNullOrWhiteSpace(snapshot.Id),
                "Every adapter snapshot must carry the adapter GUID as its id.");
        }
    }

    private static void NetworkCounterReadIsCheap()
    {
        NetworkCounters.Read();   // прогрев: первый вызов заполняет кэш адаптеров

        const int iterations = 20;
        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++) NetworkCounters.Read();
        stopwatch.Stop();

        double perCall = stopwatch.Elapsed.TotalMilliseconds / iterations;
        Check(perCall < 10,
            $"Reading NIC counters must stay cheap for a 2 Hz chart, but took {perCall:0.0} ms per call.");

        // Прямое перечисление адаптеров остаётся в коде как источник списка, и именно
        // его стоимость была причиной рывков. Замер даёт ориентир, а не жёсткий предел:
        // на машине с двумя адаптерами разница меньше.
        var slow = Stopwatch.StartNew();
        _ = ExpectedAdapterIds();
        slow.Stop();
        Console.WriteLine(
            $"NIC counters: {perCall:0.000} ms/call (NetworkInterface enumeration: " +
            $"{slow.Elapsed.TotalMilliseconds:0.000} ms)");
    }

    private static void WinwsProbeIsCheapAndStable()
    {
        var stopwatch = Stopwatch.StartNew();
        var first = WinwsProcessProbe.Sample();
        stopwatch.Stop();
        Check(stopwatch.Elapsed.TotalMilliseconds < 500,
            "The first winws.exe probe must not hang the sampler.");

        var second = WinwsProcessProbe.Sample();
        Check(first.Pid == second.Pid,
            "Two consecutive probes must agree on the winws.exe PID.");

        Check(!first.Pid.HasValue || first.Pid > 0,
            "A detected winws.exe PID must be a real process id.");
        Check(double.IsNaN(first.MemoryMb) || first.MemoryMb >= 0,
            "Reported winws.exe memory must be a non-negative value or NaN when unreadable.");

        WinwsProcessProbe.Forget();
    }

    private static void ServiceProbeMatchesScQuery()
    {
        foreach (var name in new[] { ZapretServiceManager.ServiceName, "WinDivert" })
        {
            Check(ServiceStatusProbe.TryQuery(name, out var fast),
                $"The service control manager must answer for '{name}'.");

            var expected = MapScOutput(ProcessUtil.ScAsync($"query \"{name}\"").GetAwaiter().GetResult());
            Check(fast == expected,
                $"SCM state for '{name}' ({fast}) must match sc.exe ({expected}).");
        }
    }

    private static ServiceState MapScOutput(ProcResult result)
    {
        var text = result.All;
        if (result.ExitCode == 1060 || text.Contains("1060", StringComparison.Ordinal))
            return ServiceState.NotInstalled;

        if (text.Contains("START_PENDING", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("STOP_PENDING", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PAUSE_PENDING", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("CONTINUE_PENDING", StringComparison.OrdinalIgnoreCase))
            return ServiceState.Pending;

        if (text.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
            return ServiceState.Running;

        if (text.Contains("STOPPED", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PAUSED", StringComparison.OrdinalIgnoreCase))
            return ServiceState.Stopped;

        return result.Success ? ServiceState.Unknown : ServiceState.NotInstalled;
    }
}
