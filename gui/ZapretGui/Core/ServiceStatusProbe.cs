using System.Runtime.InteropServices;

namespace ZapretGui.Core;

/// <summary>
/// Состояние службы через Service Control Manager напрямую. Прежний путь запускал
/// sc.exe на каждый опрос (раз в пять секунд), а это создание процесса, консоль и
/// разбор локализованного текста. QueryServiceStatus — один вызов на ~0,08 мс и без
/// зависимости от кодовой страницы. Если SCM недоступен, вызывающий код возвращается
/// к sc.exe.
/// </summary>
public static class ServiceStatusProbe
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ErrorServiceDoesNotExist = 1060;

    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceStopPending = 3;
    private const uint ServiceRunning = 4;
    private const uint ServiceContinuePending = 5;
    private const uint ServicePausePending = 6;
    private const uint ServicePaused = 7;

    /// <summary>
    /// true — состояние получено (или службы нет). false — спросить SCM не удалось,
    /// и решение остаётся за sc.exe.
    /// </summary>
    public static bool TryQuery(string serviceName, out ServiceState state)
    {
        state = ServiceState.Unknown;
        if (string.IsNullOrWhiteSpace(serviceName)) return false;

        IntPtr manager = OpenSCManagerW(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero) return false;

        try
        {
            IntPtr service = OpenServiceW(manager, serviceName, ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                if (Marshal.GetLastWin32Error() != ErrorServiceDoesNotExist) return false;
                state = ServiceState.NotInstalled;
                return true;
            }

            try
            {
                var status = new ServiceStatus();
                if (!QueryServiceStatus(service, ref status, (uint)Marshal.SizeOf<ServiceStatus>()))
                    return false;

                state = status.CurrentState switch
                {
                    ServiceRunning => ServiceState.Running,
                    ServiceStopped or ServicePaused => ServiceState.Stopped,
                    ServiceStartPending or ServiceStopPending or
                        ServiceContinuePending or ServicePausePending => ServiceState.Pending,
                    _ => ServiceState.Unknown,
                };
                return true;
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr manager, string serviceName, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, ref ServiceStatus status, uint size);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    /// <summary>SERVICE_STATUS из winsvc.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }
}
