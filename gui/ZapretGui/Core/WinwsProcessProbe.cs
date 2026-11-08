using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZapretGui.Core;

/// <summary>
/// PID и рабочий набор winws.exe для плиток панели. Process.GetProcessesByName
/// перебирает все процессы системы (на большой машине — несколько миллисекунд),
/// а плитки обновляются дважды в секунду. Поэтому найденный PID запоминается,
/// а дальше проверяется напрямую через дескриптор процесса: это микросекунды.
/// Перебор остаётся только на случай, когда процесс поднят службой или чужим лаунчером.
/// </summary>
public static class WinwsProcessProbe
{
    private const string ProcessName = "winws";
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorAccessDenied = 5;

    private static readonly TimeSpan EnumerateCooldown = TimeSpan.FromSeconds(2);
    private static readonly object Sync = new();
    private static int _knownPid;
    private static long _enumeratedAt;

    /// <summary>
    /// Возвращает PID и память процесса. MemoryMb равен NaN, если процесс жив,
    /// но прочитать его память не позволили права.
    /// </summary>
    public static (int? Pid, double MemoryMb) Sample()
    {
        int known;
        lock (Sync) known = _knownPid;

        if (known != 0)
        {
            if (TryRead(known, out var memory)) return (known, memory);
            lock (Sync) _knownPid = 0;   // процесс завершился — ищем заново
        }

        if (!CanEnumerate()) return (null, double.NaN);

        var found = Enumerate();
        lock (Sync) _knownPid = found ?? 0;
        if (found is not int pid) return (null, double.NaN);
        return (pid, TryRead(pid, out var mb) ? mb : double.NaN);
    }

    /// <summary>Сбрасывает запомненный PID: следующий замер переберёт процессы заново.</summary>
    public static void Forget()
    {
        lock (Sync)
        {
            _knownPid = 0;
            _enumeratedAt = 0;
        }
    }

    private static bool CanEnumerate()
    {
        lock (Sync)
        {
            if (_enumeratedAt != 0 &&
                Stopwatch.GetElapsedTime(_enumeratedAt) < EnumerateCooldown)
                return false;
            _enumeratedAt = Stopwatch.GetTimestamp();
            return true;
        }
    }

    private static int? Enumerate()
    {
        try
        {
            var processes = Process.GetProcessesByName(ProcessName);
            try
            {
                return processes.Length > 0 ? processes[0].Id : null;
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        catch
        {
            // Перечисление процессов может быть недоступно политикой — это не ошибка приложения.
            return null;
        }
    }

    /// <summary>
    /// false — процесса с таким PID уже нет. true — процесс жив; память может быть NaN.
    /// </summary>
    private static bool TryRead(int pid, out double memoryMb)
    {
        memoryMb = double.NaN;

        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return Marshal.GetLastWin32Error() == ErrorAccessDenied;

        try
        {
            var counters = new ProcessMemoryCounters { cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
            if (K32GetProcessMemoryInfo(handle, ref counters, counters.cb))
                memoryMb = counters.WorkingSetSize.ToUInt64() / 1024d / 1024d;
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(
        IntPtr process,
        ref ProcessMemoryCounters counters,
        uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
    }
}
