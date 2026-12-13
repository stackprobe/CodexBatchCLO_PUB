using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace HLTStudio.Modules
{
	internal static class CodexRunner
	{
		private const int PromptTimeoutMilliseconds = 30 * 60 * 1000;
		private const int RateLimitsTimeoutMilliseconds = 60 * 1000;
		private static readonly Encoding Utf8 = new UTF8Encoding(false);

		public static Dictionary<string, object> ReadRateLimits()
		{
			return Run(FindExecutable(), "app-server", Consts.CODEX_DEFAULT_WORKING_DIR, RateLimitsTimeoutMilliseconds,
				process =>
				{
					var serializer = CreateSerializer();
					using (var input = new StreamWriter(process.StandardInput.BaseStream, Utf8) { AutoFlush = true })
					{
						input.WriteLine(serializer.Serialize(new
						{
							id = 1,
							method = "initialize",
							@params = new { clientInfo = new { name = "codex-batch-clo", version = "1.0" } },
						}));
						ReadResponse(process.StandardOutput, serializer, 1);

						input.WriteLine(serializer.Serialize(new { method = "initialized" }));
						input.WriteLine(serializer.Serialize(new { id = 2, method = "account/rateLimits/read" }));
						return ReadResponse(process.StandardOutput, serializer, 2);
					}
				});
		}

		public static string Execute(string executable, string prompt, string workingDir, ref string sessionId)
		{
			// 起動時のディレクトリを、再開時にも作業ルートとして明示する。
			const string options = "--cd . --json --skip-git-repo-check -c sandbox_mode=workspace-write";
			string arguments = sessionId == null
				? "exec " + options + " -"
				: "exec " + options + " resume " + sessionId + " -";

			var events = new Events();
			string expectedSessionId = sessionId;

			try
			{
				return Run(executable, arguments, Path.GetFullPath(workingDir), PromptTimeoutMilliseconds, process =>
				{
					Task stdin = Task.Run(() =>
					{
						using (Stream input = process.StandardInput.BaseStream)
						{
							byte[] bytes = Utf8.GetBytes(prompt);
							input.Write(bytes, 0, bytes.Length);
						}
					});

					ReadEvents(process.StandardOutput, events);
					stdin.GetAwaiter().GetResult();

					if (!events.Completed)
						throw new InvalidOperationException("Codex の完了イベントを確認できませんでした。 " + events.Error);
					if (events.SessionId == null)
						throw new InvalidOperationException("Codex のセッション ID を確認できませんでした。");
					if (expectedSessionId != null && expectedSessionId != events.SessionId)
						throw new InvalidOperationException("Codex のセッション ID が再開時に変わりました。");

					return string.Join(Environment.NewLine, events.Messages);
				});
			}
			finally
			{
				// ターンが失敗しても、開始済みのスレッドを次回の実行で再開できるようにする。
				if (sessionId == null)
					sessionId = events.SessionId;
			}
		}

		private static T Run<T>(string executable, string arguments, string workingDir, int timeoutMilliseconds, Func<Process, T> routine)
		{
			var startInfo = new ProcessStartInfo
			{
				FileName = executable,
				Arguments = arguments,
				WorkingDirectory = workingDir,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Utf8,
				StandardErrorEncoding = Utf8,
			};

			using (Process process = Process.Start(startInfo))
			{
				var elapsed = Stopwatch.StartNew();
				try
				{
					Task<string> stderr = process.StandardError.ReadToEndAsync();
					Task<T> stdout = Task.Run(() => routine(process));
					WaitFor(stdout, elapsed, timeoutMilliseconds);

					if (!process.WaitForExit(RemainingMilliseconds(elapsed, timeoutMilliseconds)))
						throw new TimeoutException("Codex の実行がタイムアウトしました。");

					WaitFor(stderr, elapsed, timeoutMilliseconds);
					if (process.ExitCode != 0)
						throw new InvalidOperationException("Codex が異常終了しました。終了コード " + process.ExitCode +
							Environment.NewLine + stderr.GetAwaiter().GetResult().Trim(), stdout.Exception?.GetBaseException());

					return stdout.GetAwaiter().GetResult();
				}
				finally
				{
					try
					{
						if (!process.HasExited)
							process.Kill();
					}
					catch (InvalidOperationException)
					{
						// 終了確認の直後にプロセスが終了することがある。
					}
				}
			}
		}

		public static string FindExecutable()
		{
			string architecture = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
				Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
			bool arm64 = string.Equals(architecture, "ARM64", StringComparison.OrdinalIgnoreCase);

			var directories = new List<string>((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
			string applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

			// 起動元の PATH に npm のユーザー用ディレクトリがない場合にも対応する。
			if (!string.IsNullOrEmpty(applicationData))
				directories.Add(Path.Combine(applicationData, "npm"));

			string platformPackage = arm64 ? "codex-win32-arm64" : "codex-win32-x64";
			string vendorDirectory = arm64 ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
			string vendorPath = Path.Combine("vendor", vendorDirectory, "bin", "codex.exe");

			foreach (string entry in directories)
			{
				string directory = entry.Trim().Trim('"');
				if (!Path.IsPathRooted(directory))
					continue;

				string executable = Path.Combine(directory, "codex.exe");
				if (File.Exists(executable))
					return executable;

				// npm の .cmd を経由せず、Windows 用の実行ファイルを直接起動する。
				string package = Path.Combine(directory, @"node_modules\@openai\codex");
				string installed = Path.Combine(package, @"node_modules\@openai", platformPackage, vendorPath);
				if (File.Exists(installed))
					return installed;

				installed = Path.Combine(directory, @"node_modules\@openai", platformPackage, vendorPath);
				if (File.Exists(installed))
					return installed;

				installed = Path.Combine(package, vendorPath);
				if (File.Exists(installed))
					return installed;
			}

			throw new FileNotFoundException("PATH とユーザー用の npm フォルダから Codex CLI を見つけられませんでした。Codex CLI のインストール先を PATH に追加してください。", "codex.exe");
		}

		private static void WaitFor(Task task, Stopwatch elapsed, int timeoutMilliseconds)
		{
			if (Task.WaitAny(new[] { task }, RemainingMilliseconds(elapsed, timeoutMilliseconds)) < 0)
				throw new TimeoutException("Codex の実行がタイムアウトしました。");
		}

		private static int RemainingMilliseconds(Stopwatch elapsed, int timeoutMilliseconds)
		{
			return (int)Math.Max(0, timeoutMilliseconds - elapsed.ElapsedMilliseconds);
		}

		private static JavaScriptSerializer CreateSerializer()
		{
			return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
		}

		private static Dictionary<string, object> ReadResponse(TextReader output, JavaScriptSerializer serializer, int id)
		{
			string line;
			while ((line = output.ReadLine()) != null)
			{
				if (string.IsNullOrWhiteSpace(line))
					continue;

				var data = serializer.Deserialize<Dictionary<string, object>>(line);
				if (!Equals(GetValue(data, "id"), id) || GetValue(data, "method") != null)
					continue;

				var error = GetValue(data, "error") as Dictionary<string, object>;
				if (error != null)
					throw new InvalidOperationException("Codex App Server がエラーを返しました。 " + GetValue(error, "message"));

				var result = GetValue(data, "result") as Dictionary<string, object>;
				if (result != null)
					return result;

				throw new InvalidOperationException("Codex App Server の応答に result がありません。");
			}
			throw new InvalidOperationException("Codex App Server の応答を確認できませんでした。");
		}

		private static void ReadEvents(TextReader output, Events events)
		{
			var serializer = CreateSerializer();
			string line;

			while ((line = output.ReadLine()) != null)
			{
				if (string.IsNullOrWhiteSpace(line))
					continue;

				var data = serializer.Deserialize<Dictionary<string, object>>(line);
				switch (GetValue(data, "type") as string)
				{
					case "thread.started":
						Guid id;
						if (!Guid.TryParse(GetValue(data, "thread_id") as string, out id))
							throw new InvalidOperationException("Codex のセッション ID が正しくありません。");

						events.SessionId = id.ToString("D");
						break;

					case "turn.completed":
						events.Completed = true;
						break;

					case "turn.failed":
						var error = GetValue(data, "error") as Dictionary<string, object>;
						throw new InvalidOperationException("Codex のターンが失敗しました。 " +
							(GetValue(error, "message") as string ?? events.Error));

					case "error":
						events.Error = GetValue(data, "message") as string;
						break;

					case "item.completed":
						var item = GetValue(data, "item") as Dictionary<string, object>;
						var message = GetValue(item, "text") as string;
						if (Equals(GetValue(item, "type"), "agent_message") && message != null)
							events.Messages.Add(message);
						break;
				}
			}
		}

		internal static object GetValue(Dictionary<string, object> data, string key)
		{
			object value;
			return data != null && data.TryGetValue(key, out value) ? value : null;
		}

		private sealed class Events
		{
			public volatile string SessionId;
			public bool Completed;
			public string Error;
			public readonly List<string> Messages = new List<string>();
		}
	}
}
