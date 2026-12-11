using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LiberCode.Core.Terminal;

// ConPTY pipes are synchronous. The session pumps output separately from the
// writer and closes the read pipe before ClosePseudoConsole on older Windows.
internal sealed class WindowsConPtyTransport : ITerminalPtyTransport
{
    private readonly object _gate = new();
    private readonly FileStream _input;
    private readonly Process _process;
    private readonly SafeFileHandle _job;
    private IntPtr _console;
    private int _disposed;

    public Stream Output { get; }
    public Task<int?> Completion { get; }

    internal static bool IsAvailable => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);

    internal static ProcessStartInfo LocalShell(string directory, string? configuredShell = null)
    {
        var preferred = configuredShell?.Trim();
        var executable = preferred is not null && !preferred.Any(char.IsControl) &&
            Path.IsPathFullyQualified(preferred) && Path.GetExtension(preferred).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(preferred) ? preferred : Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory };
        if (Path.GetFileName(executable).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add("/D"); // do not run registry AutoRun commands
        return start;
    }

    internal static ITerminalPtyTransport Start(ProcessStartInfo start, int columns, int rows)
    {
        if (!IsAvailable) throw new PlatformNotSupportedException("Windows ConPTY is unavailable.");
        if (!Path.IsPathFullyQualified(start.FileName) || !File.Exists(start.FileName) ||
            !Path.IsPathFullyQualified(start.WorkingDirectory) || !Directory.Exists(start.WorkingDirectory) ||
            start.Arguments.Length != 0)
            throw new ArgumentException("The ConPTY launch path is unavailable.");
        return new WindowsConPtyTransport(start, columns, rows);
    }

    private WindowsConPtyTransport(ProcessStartInfo start, int columns, int rows)
    {
        if (!CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0)) throw LastError();
        using (inputRead)
        {
            SafeFileHandle? outputRead = null;
            SafeFileHandle? job = null;
            FileStream? input = null, output = null;
            Process? process = null;
            IntPtr console = IntPtr.Zero, attribute = IntPtr.Zero, args = IntPtr.Zero, env = IntPtr.Zero;
            var attributesInitialized = false;
            try
            {
                if (!CreatePipe(out outputRead, out var outputWrite, IntPtr.Zero, 0)) throw LastError();
                using (outputWrite)
                {
                    ThrowHResult(CreatePseudoConsole(Dimensions(columns, rows), inputRead, outputWrite, 0, out console));
                }
                inputRead.Dispose();

                job = CreateJobObject(IntPtr.Zero, null);
                if (job.IsInvalid) throw LastError();
                var rules = new ExtendedJobLimits();
                rules.Basic.LimitFlags = 0x2000; // kill only this console's process tree on close
                if (!SetInformationJobObject(job, 9, ref rules, (uint)Marshal.SizeOf<ExtendedJobLimits>()))
                    throw LastError();

                IntPtr bytes = IntPtr.Zero;
                _ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref bytes);
                if (bytes == IntPtr.Zero) throw LastError();
                attribute = Marshal.AllocHGlobal(bytes);
                if (!InitializeProcThreadAttributeList(attribute, 1, 0, ref bytes)) throw LastError();
                attributesInitialized = true;
                if (!UpdateProcThreadAttribute(attribute, 0, new IntPtr(0x00020016), console,
                    new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) throw LastError();

                args = Marshal.StringToHGlobalUni(BuildCommandLine(start.FileName, start.ArgumentList));
                env = Marshal.StringToHGlobalUni(string.Join('\0', start.Environment
                    .Where(pair => pair.Value is not null)
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => pair.Key + "=" + pair.Value)) + "\0");
                var info = new StartupInfoEx { Attributes = attribute };
                info.Startup.Size = Marshal.SizeOf<StartupInfoEx>();
                const uint flags = 0x00080000 | 0x00000400 | 0x00000004; // extended startup info, Unicode environment, suspended
                if (!CreateProcess(start.FileName, args, IntPtr.Zero, IntPtr.Zero, false, flags, env,
                    start.WorkingDirectory, ref info, out var created)) throw LastError();
                using var processHandle = new SafeFileHandle(created.Process, ownsHandle: true);
                using var threadHandle = new SafeFileHandle(created.Thread, ownsHandle: true);
                try
                {
                    if (!AssignProcessToJobObject(job, processHandle)) throw LastError();
                    // Open the Process wait handle while we still own the suspended child.
                    process = Process.GetProcessById(checked((int)created.ProcessId));
                    _ = process.SafeHandle;
                    input = new FileStream(inputWrite, FileAccess.Write, 4096, isAsync: false);
                    output = new FileStream(outputRead, FileAccess.Read, 4096, isAsync: false);
                    if (ResumeThread(threadHandle) == uint.MaxValue) throw LastError();
                }
                catch
                {
                    _ = TerminateProcess(processHandle, 1);
                    throw;
                }
                _console = console;
                _job = job;
                _process = process;
                _input = input;
                Output = output;
                Completion = ObserveExitAsync();
            }
            catch
            {
                job?.Dispose();
                input?.Dispose();
                output?.Dispose();
                process?.Dispose();
                inputWrite.Dispose();
                outputRead?.Dispose();
                if (console != IntPtr.Zero) ClosePseudoConsole(console);
                throw;
            }
            finally
            {
                if (attributesInitialized) DeleteProcThreadAttributeList(attribute);
                if (attribute != IntPtr.Zero) Marshal.FreeHGlobal(attribute);
                if (args != IntPtr.Zero) Marshal.FreeHGlobal(args);
                if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
            }
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        await _input.WriteAsync(bytes, token).ConfigureAwait(false);
        await _input.FlushAsync(token).ConfigureAwait(false);
    }

    public void Resize(int columns, int rows)
    {
        lock (_gate)
        {
            if (_console != IntPtr.Zero && Volatile.Read(ref _disposed) == 0)
                ThrowHResult(ResizePseudoConsole(_console, Dimensions(columns, rows)));
        }
    }

    private async Task<int?> ObserveExitAsync()
    {
        try
        {
            await _process.WaitForExitAsync().ConfigureAwait(false);
            var code = _process.ExitCode;
            _job.Dispose();
            CloseConsole();
            return Volatile.Read(ref _disposed) == 0 ? code : null;
        }
        catch (Exception error) when (Volatile.Read(ref _disposed) != 0 &&
            error is InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _job.Dispose();
        Output.Dispose();
        _input.Dispose();
        CloseConsole();
        _process.Dispose();
    }

    private void CloseConsole()
    {
        IntPtr console;
        lock (_gate)
        {
            console = _console;
            _console = IntPtr.Zero;
        }
        if (console != IntPtr.Zero) ClosePseudoConsole(console);
    }

    private static Coordinate Dimensions(int columns, int rows) =>
        new((short)Math.Clamp(columns, 1, short.MaxValue), (short)Math.Clamp(rows, 1, short.MaxValue));

    private static void ThrowHResult(int error)
    {
        if (error < 0) Marshal.ThrowExceptionForHR(error);
    }

    private static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());

    internal static string BuildCommandLine(string executable, IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Prepend(executable).Select(QuoteArgument));

    private static string QuoteArgument(string value)
    {
        if (value.Contains('\0')) throw new ArgumentException("Invalid terminal argument.");
        if (value.Length > 0 && !value.Any(ch => char.IsWhiteSpace(ch) || ch == '"')) return value;
        var text = new StringBuilder().Append('"');
        var slash = 0;
        foreach (var character in value)
        {
            if (character == '\\') { slash++; continue; }
            text.Append('\\', character == '"' ? slash * 2 + 1 : slash).Append(character);
            slash = 0;
        }
        return text.Append('\\', slash * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Coordinate(short x, short y)
    {
        public readonly short X = x;
        public readonly short Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedLength;
        public IntPtr Reserved2, StdIn, StdOut, StdErr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx { public StartupInfo Startup; public IntPtr Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicJobLimits
    {
        public long ProcessTime, JobTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedJobLimits
    {
        public BasicJobLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, uint size);
    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coordinate dimensions, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(IntPtr console, Coordinate dimensions);
    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value,
        IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcess(string executable, IntPtr commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref ExtendedJobLimits limit, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint code);
}
