using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace T80.ConPty;

internal static class Win32
{
    internal sealed class ConsoleHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ConsoleHandle() : base(true) { }

        protected override bool ReleaseHandle()
        {
            ClosePseudoConsole(handle);
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Coord(short x, short y)
    {
        public readonly short X = x;
        public readonly short Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public uint Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedBytes, StandardInput, StandardOutput, StandardError;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long ProcessTimeLimit, JobTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    internal static Win32Exception Error(string operation)
    {
        int code = Marshal.GetLastPInvokeError();
        return new Win32Exception(code, $"{operation}: {new Win32Exception(code).Message}");
    }

    internal static SafeFileHandle CreateSessionJob()
    {
        const int JobObjectExtendedLimitInformation = 9;
        const uint KillOnJobClose = 0x2000;
        var job = CreateJobObjectW(0, 0);
        if (job.IsInvalid)
            throw Error(nameof(CreateJobObjectW));

        var limits = new ExtendedLimitInformation();
        limits.Basic.LimitFlags = KillOnJobClose;
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, in limits,
                                     (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
        {
            var error = Error(nameof(SetInformationJobObject));
            job.Dispose();
            throw error;
        }
        return job;
    }

    internal static unsafe SafeProcessHandle Spawn(
        ConsoleHandle console, SafeFileHandle job, string executable, StringBuilder command, string directory)
    {
        const nuint PseudoConsoleAttribute = 0x00020016;
        const nuint JobListAttribute = 0x0002000D;
        const uint ExtendedStartupInfoPresent = 0x00080000;
        const uint UseStdHandles = 0x100;

        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
        if (bytes == 0)
            throw Error(nameof(InitializeProcThreadAttributeList));

        nint list = (nint)NativeMemory.Alloc(bytes);
        bool initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(list, 2, 0, ref bytes);
            if (!initialized)
                throw Error(nameof(InitializeProcThreadAttributeList));

            // HPCON is the attribute value itself. JOB_LIST points to an array of
            // handles and makes job membership atomic with process creation.
            nint jobValue = job.DangerousGetHandle();
            if (!UpdateProcThreadAttribute(list, 0, PseudoConsoleAttribute, console.DangerousGetHandle(),
                                           (nuint)IntPtr.Size, 0, 0) ||
                !UpdateProcThreadAttribute(list, 0, JobListAttribute, (nint)(&jobValue),
                                           (nuint)IntPtr.Size, 0, 0))
                throw Error(nameof(UpdateProcThreadAttribute));

            // Windows can duplicate redirected standard handles even when inheritance
            // is disabled. Explicit null handles let the pseudoconsole supply all three.
            var info = new StartupInfoEx
            {
                Size = (uint)sizeof(StartupInfoEx),
                AttributeList = list,
                Flags = UseStdHandles
            };
            // A bare executable name uses normal Windows executable lookup. No shell is inserted.
            string? application = Path.IsPathFullyQualified(executable) ? executable : null;
            if (!CreateProcessW(application, command, 0, 0, false, ExtendedStartupInfoPresent,
                                0, directory, ref info, out var process))
                throw Error(nameof(CreateProcessW));

            CloseHandle(process.Thread);
            return new SafeProcessHandle(process.Process, ownsHandle: true);
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(list);
            NativeMemory.Free((void*)list);
            GC.KeepAlive(console);
            GC.KeepAlive(job);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write,
                                           nint attributes, uint size);

    [DllImport("kernel32.dll")]
    internal static extern int CreatePseudoConsole(Coord size, SafeFileHandle input,
                                                  SafeFileHandle output, uint flags, out ConsoleHandle console);

    [DllImport("kernel32.dll")]
    internal static extern int ResizePseudoConsole(ConsoleHandle console, Coord size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(nint console);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass,
                                                       in ExtendedLimitInformation info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count,
                                                                 uint flags, ref nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute,
                                                         nint value, nuint size, nint previous, nint returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string? application, StringBuilder command, nint processAttributes,
                                              nint threadAttributes, bool inheritHandles, uint flags,
                                              nint environment, string directory, ref StartupInfoEx startup,
                                              out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);
}
