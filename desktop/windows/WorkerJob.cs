using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ProxyPortManager
{
    // Windows 10+: attach the job at process creation. There is no separate
    // assignment step that could leave an orphan if the host dies during launch.
    internal sealed class WorkerJob : IDisposable
    {
        const uint KillOnJobClose = 0x2000;
        const uint ExtendedStartup = 0x80000, UnicodeEnvironment = 0x400;
#if M4
        // No console allocation for the native core. CREATE_NO_WINDOW still
        // creates a hidden Windows console host for console-subsystem programs.
        const uint ConsoleMode = 0x00000008; // DETACHED_PROCESS, still job-owned
#else
        const uint ConsoleMode = 0x08000000; // CREATE_NO_WINDOW
#endif
        const int JobListAttribute = 0x0002000D; // PROC_THREAD_ATTRIBUTE_JOB_LIST
        const int ExtendedLimitInformation = 9;
        readonly SafeFileHandle job;
        public int ProcessId { get; private set; }

        public WorkerJob(string root, string pipe)
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception();
            try
            {
                var limits = new ExtendedLimits();
                limits.Basic.Flags = KillOnJobClose;
                if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf(limits)))
                    throw new Win32Exception();
                Launch(root, pipe);
            }
            catch { Dispose(); throw; }
        }

        void Launch(string root, string pipe)
        {
#if M4
            string exe = root;
            root = Path.GetDirectoryName(exe);
            var command = new StringBuilder("\"" + exe + "\" " + pipe);
#else
            string exe = Path.Combine(root, "runtime", "node.exe");
            var command = new StringBuilder("\"" + exe + "\" \"app\\worker.mjs\" " + pipe);
#endif
            var startup = new StartupInfoEx();
            startup.Size = Marshal.SizeOf(startup);
            // Avoid inheriting NODE_OPTIONS, proxy settings or credentials from a development shell.
            var environment = new StringBuilder();
            foreach (string key in new[] { "APPDATA", "LOCALAPPDATA", "ProgramFiles", "SystemRoot", "TEMP", "TMP", "USERPROFILE", "WINDIR" })
            {
                string value = Environment.GetEnvironmentVariable(key);
                if (!String.IsNullOrEmpty(value)) environment.Append(key + "=" + value + "\0");
            }
            IntPtr block = Marshal.StringToHGlobalUni(environment.Append('\0').ToString());
            IntPtr handles = Marshal.AllocHGlobal(IntPtr.Size);
            bool initialized = false;
            try
            {
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                if (size == IntPtr.Zero) throw new Win32Exception();
                startup.Attributes = Marshal.AllocHGlobal(size);
                initialized = InitializeProcThreadAttributeList(startup.Attributes, 1, 0, ref size);
                if (!initialized) throw new Win32Exception();
                Marshal.WriteIntPtr(handles, job.DangerousGetHandle());
                if (!UpdateProcThreadAttribute(startup.Attributes, 0, new IntPtr(JobListAttribute), handles,
                    new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
                ProcessInfo worker;
                if (!CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, false,
                    ExtendedStartup | ConsoleMode | UnicodeEnvironment, block, root, ref startup, out worker))
                    throw new Win32Exception();
                ProcessId = worker.ProcessId;
                CloseHandle(worker.Thread);
                CloseHandle(worker.Process);
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(startup.Attributes);
                Marshal.FreeHGlobal(startup.Attributes);
                Marshal.FreeHGlobal(handles);
                Marshal.FreeHGlobal(block);
                GC.KeepAlive(job);
            }
        }

        public void Dispose() { job.Dispose(); }

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct StartupInfoEx
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
            public short Show, ReservedSize;
            public IntPtr ReservedData, StdIn, StdOut, StdErr;
            public IntPtr Attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits limits, int length);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string app, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
            bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInfo result);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value,
            IntPtr size, IntPtr previous, IntPtr returnSize);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    }
}
