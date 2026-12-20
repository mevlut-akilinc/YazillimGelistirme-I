using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SinavSistemi.Shared.Code;

/// <summary>
/// Öğrenci programına Windows "Job Object" ile sınır koyar:
///  - başka süreç başlatamaz (system("...") çalışmaz),
///  - en fazla <see cref="MaxMemoryBytes"/> bellek ayırabilir,
///  - Dispose edilince job içindeki her şey kapanır, geride çalışan süreç kalmaz.
/// </summary>
internal sealed class ProcessLimits : IDisposable
{
    public const long MaxMemoryBytes = 1024L * 1024 * 1024;

    private const uint LimitActiveProcess = 0x8, LimitProcessMemory = 0x100, LimitDieOnException = 0x400, LimitKillOnClose = 0x2000;
    private const int ExtendedLimitInformation = 9;

    private IntPtr _job;

    private ProcessLimits(IntPtr job) => _job = job;

    /// <summary>Sınırları uygular. Süreç çoktan bitmişse sınırlanacak bir şey yoktur, sessizce geçilir.</summary>
    public static ProcessLimits Apply(Process process)
    {
        var limits = new ProcessLimits(CreateJobObject(IntPtr.Zero, null));
        var info = new ExtendedLimits
        {
            LimitFlags = LimitActiveProcess | LimitProcessMemory | LimitDieOnException | LimitKillOnClose,
            ActiveProcessLimit = 1,
            ProcessMemoryLimit = (nuint)MaxMemoryBytes
        };
        bool ok = limits._job != IntPtr.Zero
                  && SetInformationJobObject(limits._job, ExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<ExtendedLimits>())
                  && AssignProcessToJobObject(limits._job, process.Handle);
        if (!ok && !process.HasExited)
        {
            int error = Marshal.GetLastWin32Error();
            try { process.Kill(true); } catch (InvalidOperationException) { }
            limits.Dispose();
            throw new InvalidOperationException($"Öğrenci programına sınır konulamadı (Windows hata {error}).");
        }
        return limits;
    }

    public void Dispose()
    {
        if (_job != IntPtr.Zero) CloseHandle(_job);
        _job = IntPtr.Zero;
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION (Basic + IO_COUNTERS + bellek alanları)
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
