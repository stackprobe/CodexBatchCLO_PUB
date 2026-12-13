using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HLTStudio.JsSandbox
{
	internal static class Program
	{
		internal const string InputFile = "Experiment.js";
		internal const string ResponseFile = "Response.json";
		internal const int MaxSourceBytes = 4 * 1024 * 1024;
		private const string WorkFolder = ".JsSandbox";
		private const string RunMarker = ".JsSandboxRun";
		private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

		[STAThread]
		private static int Main(string[] args)
		{
			if (args.Length == 5 && args[0] == "--worker")
			{
				long deadline;
				int limit;
				if (!long.TryParse(args[3], out deadline) || !int.TryParse(args[4], out limit))
					return 2;
				return BrowserHost.Run(args[1], args[2], deadline, limit);
			}

			if (args.Length < 2)
			{
				Console.Error.WriteLine("JsSandbox.exe Experiment.js Result.json [--timeout-seconds N] [--memory-mib N] [--max-output-bytes N]");
				return 2;
			}

			try
			{
				string input = Path.GetFullPath(args[0]);
				string output = Path.GetFullPath(args[1]);
				if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("入力と出力には別のファイルを指定してください。");

				var timer = Stopwatch.StartNew();
				Outcome outcome;
				int maxOutputBytes = 1024 * 1024;
				try
				{
					int timeoutSeconds = ReadOption(args, "--timeout-seconds", 60, 2, 3600);
					int memoryMiB = ReadOption(args, "--memory-mib", 1024, 128, 8192);
					maxOutputBytes = ReadOption(args, "--max-output-bytes", maxOutputBytes, 1024, 16 * 1024 * 1024);
					outcome = Execute(input, output, timeoutSeconds, memoryMiB, maxOutputBytes);
				}
				catch (ArgumentException ex)
				{
					outcome = Outcome.Failure("invalid-input", ex.Message);
				}
				catch (Exception ex)
				{
					outcome = Outcome.Failure("security-error", ex.Message);
				}

				outcome.ElapsedMilliseconds = timer.ElapsedMilliseconds;
				string payload = Serializer(maxOutputBytes * 4).Serialize(outcome);
				if (Utf8.GetByteCount(payload) > maxOutputBytes)
				{
					outcome = Outcome.Failure("output-limit", "JSON が出力サイズ上限を超えました。");
					outcome.ElapsedMilliseconds = timer.ElapsedMilliseconds;
					payload = Serializer(maxOutputBytes * 4).Serialize(outcome);
				}
				WriteResult(output, payload);
				return outcome.ExitCode;
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine(ex.Message);
				return 2;
			}
		}

		private static int ReadOption(string[] args, string option, int fallback, int min, int max)
		{
			int value = fallback;
			bool found = false;
			for (int index = 2; index < args.Length; index += 2)
			{
				string name = args[index];
				if ((name != "--timeout-seconds" && name != "--memory-mib" && name != "--max-output-bytes") ||
					index + 1 >= args.Length)
					throw new ArgumentException("オプションが正しくありません。 " + name);
				if (name != option)
					continue;
				if (found || !int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < min || max < value)
					throw new ArgumentException("オプションの値が正しくありません。 " + name);
				found = true;
			}
			return value;
		}

		private static Outcome Execute(string input, string output, int timeoutSeconds, int memoryMiB, int maxOutputBytes)
		{
			string directory = Path.GetDirectoryName(output);
			if (!Directory.Exists(directory))
				throw new ArgumentException("出力先ディレクトリが存在しません。");
			if (!File.Exists(input))
				throw new ArgumentException("JavaScript ファイルが見つかりません。");

			using (var mutex = new Mutex(false, @"Global\HLTStudio.JsSandbox"))
			{
				try
				{
					if (!mutex.WaitOne(0))
						return Outcome.Failure("busy", "別の実験が実行中です。");
				}
				catch (AbandonedMutexException)
				{
					// 直前の監督プロセスが異常終了した。残った作業領域を片付ける。
				}

				try
				{
					string root = Path.Combine(directory, WorkFolder);
					Directory.CreateDirectory(root);
					EnsureLocalDirectory(root);
					RemoveAbandonedRuns(root);
					string name = Guid.NewGuid().ToString("N");
					string instance = Path.Combine(root, name);
					Directory.CreateDirectory(instance);
					File.WriteAllText(Path.Combine(instance, RunMarker), name, Utf8);
					try
					{
						string script;
						using (var stream = File.OpenRead(input))
						{
							if (stream.Length > MaxSourceBytes)
								throw new ArgumentException("JavaScript ファイルが入力サイズ上限を超えました。");
							using (var reader = new StreamReader(stream, Utf8, true))
								script = reader.ReadToEnd();
						}
						File.WriteAllText(Path.Combine(instance, InputFile), script, Utf8);
						return RunWorker(instance, name, timeoutSeconds, memoryMiB, maxOutputBytes);
					}
					finally
					{
						RemoveRun(instance);
					}
				}
				finally
				{
					mutex.ReleaseMutex();
				}
			}
		}

		private static Outcome RunWorker(string instance, string name, int timeoutSeconds, int memoryMiB, int maxOutputBytes)
		{
			string jobName = @"Local\HLTStudio.JsSandbox." + name;
			long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * timeoutSeconds;
			string exe = Assembly.GetExecutingAssembly().Location;
			string arguments = "--worker \"" + instance + "\" \"" + jobName + "\" " +
				deadline.ToString(CultureInfo.InvariantCulture) + " " + maxOutputBytes.ToString(CultureInfo.InvariantCulture);

			using (var job = new ProcessJob(jobName, (ulong)memoryMiB * 1024 * 1024))
			{
				job.Start(exe, arguments, instance);
				while (!job.Wait(50))
				{
					if (job.MemoryLimitReached())
						return Outcome.Failure("memory-limit", "関連プロセスのメモリ上限に達しました。");
					if (Stopwatch.GetTimestamp() >= deadline)
						return Outcome.Failure("timeout", "外部監視の実行時間上限に達しました。");
				}
				if (job.MemoryLimitReached())
					return Outcome.Failure("memory-limit", "関連プロセスのメモリ上限に達しました。");

				string path = Path.Combine(instance, ResponseFile);
				if (!File.Exists(path))
					return Outcome.Failure("security-error", "監督下の WebView2 プロセスから実行結果を取得できませんでした。");
				if (new FileInfo(path).Length > maxOutputBytes)
					return Outcome.Failure("output-limit", "JSON が出力サイズ上限を超えました。");
				var outcome = Serializer(maxOutputBytes * 4).Deserialize<Outcome>(File.ReadAllText(path, Utf8));
				if (outcome == null || outcome.ExitCode != job.ExitCode)
					return Outcome.Failure("security-error", "実行状態と終了コードが一致しません。");
				return outcome;
			}
		}

		internal static JavaScriptSerializer Serializer(int maxLength)
		{
			return new JavaScriptSerializer { MaxJsonLength = maxLength, RecursionLimit = 64 };
		}

		internal static void WriteResult(string path, string payload)
		{
			string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try
			{
				File.WriteAllText(temp, payload, Utf8);
				if (File.Exists(path))
					File.Replace(temp, path, null);
				else
					File.Move(temp, path);
			}
			finally
			{
				File.Delete(temp);
			}
		}

		private static void EnsureLocalDirectory(string directory)
		{
			if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
				throw new IOException("作業フォルダに再解析ポイントは使用できません。");
		}

		private static void RemoveAbandonedRuns(string root)
		{
			foreach (string path in Directory.EnumerateDirectories(root))
			{
				string name = Path.GetFileName(path);
				if (Regex.IsMatch(name, @"\A[0-9a-f]{32}\z") &&
					(File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
					File.Exists(Path.Combine(path, RunMarker)) &&
					File.ReadAllText(Path.Combine(path, RunMarker), Utf8) == name)
					RemoveRun(path);
			}
		}

		private static void RemoveRun(string directory)
		{
			EnsureLocalDirectory(directory);
			for (int attempt = 0; ; attempt++)
			{
				try
				{
					Directory.Delete(directory, true);
					return;
				}
				catch (IOException) when (attempt < 10)
				{
					Thread.Sleep(100);
				}
				catch (UnauthorizedAccessException) when (attempt < 10)
				{
					Thread.Sleep(100);
				}
			}
		}
	}
}
