using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace HLTStudio.JsSandbox
{
	internal sealed class ProcessJob : IDisposable
	{
		private const uint JobQuery = 0x0004;
		private const uint JobMemoryLimit = 0x0200;
		private const uint KillOnJobClose = 0x2000;
		private const uint WaitTimeout = 258;
		private const uint WaitObject = 0;
		private const int CompletionPortInformation = 7;
		private const int ExtendedLimitInformation = 9;
		private IntPtr job;
		private IntPtr completionPort;
		private IntPtr process;
		private bool memoryLimitReached;

		internal ProcessJob(string name, ulong memoryBytes)
		{
			try
			{
				job = CreateJobObject(IntPtr.Zero, name);
				if (job == IntPtr.Zero)
					throw LastError("専用 Job Object を作成できませんでした。");
				if (Marshal.GetLastWin32Error() == 183)
					throw new InvalidOperationException("Job Object 名が重複しました。");

				var limits = new ExtendedLimits { JobMemoryLimit = new UIntPtr(memoryBytes) };
				limits.Basic.LimitFlags = JobMemoryLimit | KillOnJobClose;
				if (!SetLimits(job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits))))
					throw LastError("Job Object のメモリ制限を設定できませんでした。");

				completionPort = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
				if (completionPort == IntPtr.Zero)
					throw LastError("Job Object の監視を開始できませんでした。");
				var association = new CompletionAssociation { Key = new IntPtr(1), Port = completionPort };
				if (!AssociatePort(job, CompletionPortInformation, ref association, (uint)Marshal.SizeOf(typeof(CompletionAssociation))))
					throw LastError("Job Object の監視を設定できませんでした。");
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		internal void Start(string executable, string arguments, string directory)
		{
			var command = new StringBuilder("\"" + executable + "\" " + arguments);
			var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
			ProcessInfo child;
			const uint suspended = 0x4;
			const uint noWindow = 0x08000000;
			if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, false,
				suspended | noWindow, IntPtr.Zero, directory, ref startup, out child))
				throw LastError("監督対象プロセスを起動できませんでした。");

			process = child.Process;
			try
			{
				if (!AssignProcessToJobObject(job, process))
					throw LastError("プロセスをメモリ制限付き Job Object に割り当てられませんでした。");
				if (ResumeThread(child.Thread) == uint.MaxValue)
					throw LastError("監督対象プロセスを開始できませんでした。");
			}
			catch
			{
				TerminateProcess(process, 2);
				throw;
			}
			finally
			{
				CloseHandle(child.Thread);
			}
		}

		internal bool Wait(uint milliseconds)
		{
			uint result = WaitForSingleObject(process, milliseconds);
			if (result == WaitObject)
				return true;
			if (result == WaitTimeout)
				return false;
			throw LastError("監督対象プロセスを監視できませんでした。");
		}

		internal int ExitCode
		{
			get
			{
				uint code;
				if (!GetExitCodeProcess(process, out code))
					throw LastError("終了コードを取得できませんでした。");
				return unchecked((int)code);
			}
		}

		internal bool MemoryLimitReached()
		{
			uint message;
			UIntPtr key;
			IntPtr value;
			while (GetQueuedCompletionStatus(completionPort, out message, out key, out value, 0))
			{
				if (message == 9 || message == 10)
					memoryLimitReached = true;
			}
			return memoryLimitReached;
		}

		internal static void RequireMember(string name, IntPtr processHandle)
		{
			IntPtr expectedJob = OpenJobObject(JobQuery, false, name);
			if (expectedJob == IntPtr.Zero)
				throw LastError("監督 Job Object を確認できませんでした。");
			try
			{
				bool member;
				var limits = new ExtendedLimits();
				uint returned;
				if (!QueryInformationJobObject(expectedJob, ExtendedLimitInformation, ref limits,
					(uint)Marshal.SizeOf(typeof(ExtendedLimits)), out returned) ||
					(limits.Basic.LimitFlags & (JobMemoryLimit | KillOnJobClose)) != (JobMemoryLimit | KillOnJobClose) ||
					limits.JobMemoryLimit == UIntPtr.Zero ||
					!IsProcessInJob(processHandle, expectedJob, out member) || !member)
					throw new InvalidOperationException("対象のプロセスがメモリ制限付き Job Object に属していません。");
			}
			finally
			{
				CloseHandle(expectedJob);
			}
		}

		public void Dispose()
		{
			if (job != IntPtr.Zero)
			{
				TerminateJobObject(job, 2);
				CloseHandle(job);
				job = IntPtr.Zero;
			}
			if (process != IntPtr.Zero)
			{
				WaitForSingleObject(process, 5000);
				CloseHandle(process);
				process = IntPtr.Zero;
			}
			if (completionPort != IntPtr.Zero)
			{
				CloseHandle(completionPort);
				completionPort = IntPtr.Zero;
			}
		}

		private static Win32Exception LastError(string message)
		{
			int code = Marshal.GetLastWin32Error();
			return new Win32Exception(code, message + " Win32: " + code);
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct BasicLimits
		{
			public long PerProcessUserTimeLimit;
			public long PerJobUserTimeLimit;
			public uint LimitFlags;
			public UIntPtr MinimumWorkingSetSize;
			public UIntPtr MaximumWorkingSetSize;
			public uint ActiveProcessLimit;
			public UIntPtr Affinity;
			public uint PriorityClass;
			public uint SchedulingClass;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct IOCounters
		{
			public ulong ReadOperationCount;
			public ulong WriteOperationCount;
			public ulong OtherOperationCount;
			public ulong ReadTransferCount;
			public ulong WriteTransferCount;
			public ulong OtherTransferCount;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct ExtendedLimits
		{
			public BasicLimits Basic;
			public IOCounters Counters;
			public UIntPtr ProcessMemoryLimit;
			public UIntPtr JobMemoryLimit;
			public UIntPtr PeakProcessMemoryUsed;
			public UIntPtr PeakJobMemoryUsed;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct CompletionAssociation
		{
			public IntPtr Key;
			public IntPtr Port;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct StartupInfo
		{
			public int Size;
			public IntPtr Reserved;
			public IntPtr Desktop;
			public IntPtr Title;
			public int X;
			public int Y;
			public int Width;
			public int Height;
			public int CharsX;
			public int CharsY;
			public int FillAttribute;
			public int Flags;
			public ushort ShowWindow;
			public ushort ReservedSize;
			public IntPtr ReservedPointer;
			public IntPtr StdInput;
			public IntPtr StdOutput;
			public IntPtr StdError;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct ProcessInfo
		{
			public IntPtr Process;
			public IntPtr Thread;
			public uint ProcessId;
			public uint ThreadId;
		}

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern IntPtr CreateJobObject(IntPtr securityAttributes, string name);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern IntPtr OpenJobObject(uint access, bool inheritHandle, string name);
		[DllImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
		private static extern bool SetLimits(IntPtr job, int type, ref ExtendedLimits limits, uint length);
		[DllImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
		private static extern bool AssociatePort(IntPtr job, int type, ref CompletionAssociation port, uint length);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool QueryInformationJobObject(IntPtr job, int type, ref ExtendedLimits limits, uint length, out uint returned);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern IntPtr CreateIoCompletionPort(IntPtr file, IntPtr existing, UIntPtr key, uint threads);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool GetQueuedCompletionStatus(IntPtr port, out uint message, out UIntPtr key, out IntPtr value, uint wait);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes,
			IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string directory,
			ref StartupInfo startup, out ProcessInfo process);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern uint ResumeThread(IntPtr thread);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool CloseHandle(IntPtr handle);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool TerminateProcess(IntPtr process, uint code);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool TerminateJobObject(IntPtr job, uint code);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern uint WaitForSingleObject(IntPtr handle, uint wait);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
	}
}
