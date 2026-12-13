using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace HLTStudio
{
	public static class OperationUtility
	{
		private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

		internal static void CommitFiles(string directory, string message, Action<string> log, params string[] paths)
		{
			string pathspec = " -- " + string.Join(" ", paths.Select(path => "\"" + path + "\""));

			RunCommand("git.exe", "--literal-pathspecs add" + pathspec, directory, 60, log);

			// コミット後に後処理だけが失敗した場合は、コミットを作り直さない。
			if (RunCommand("git.exe", "--literal-pathspecs diff --cached --name-only -z" + pathspec, directory, 60, log).Length == 0)
				return;

			string output = RunCommand("git.exe", "--literal-pathspecs commit --only -m \"" + message + "\"" + pathspec, directory, 60, log);
			if (!string.IsNullOrWhiteSpace(output))
				log(output.TrimEnd());
		}

		private static void ThrowIfStopped()
		{
			if (Common.EvStop?.WaitOne(0) == true)
				throw new ProcessTerminationRequested("プロセス終了イベントを受信しました。");
		}

		internal static string RunCommand(string executable, string arguments, string directory, int timeoutSeconds, Action<string> log)
		{
			ThrowIfStopped();
			var startInfo = new ProcessStartInfo
			{
				FileName = executable,
				Arguments = arguments,
				WorkingDirectory = directory,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Utf8,
				StandardErrorEncoding = Utf8,
			};
			startInfo.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
			startInfo.EnvironmentVariables["GCM_INTERACTIVE"] = "Never";
			startInfo.EnvironmentVariables["GIT_ASKPASS"] = "";
			startInfo.EnvironmentVariables["SSH_ASKPASS_REQUIRE"] = "never";
			startInfo.EnvironmentVariables["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";

			string command = executable + " " + arguments;
			using (Process process = Process.Start(startInfo))
			{
				try
				{
					var elapsed = Stopwatch.StartNew();
					process.StandardInput.Close();
					Task<string> output = process.StandardOutput.ReadToEndAsync();
					Task<string> errors = process.StandardError.ReadToEndAsync();

					while (!process.WaitForExit(150) || !output.IsCompleted || !errors.IsCompleted)
					{
						ThrowIfStopped();
						int remaining = timeoutSeconds * 1000 - (int)elapsed.ElapsedMilliseconds;
						if (remaining <= 0)
							throw new TimeoutException(command + " が時間上限に達しました。");
						if (process.HasExited)
							System.Threading.Thread.Sleep(Math.Min(150, remaining));
					}

					string stdout = output.GetAwaiter().GetResult();
					string stderr = errors.GetAwaiter().GetResult();
					log(command + " 終了コード " + process.ExitCode);
					if (process.ExitCode != 0)
						throw new InvalidOperationException(command + " 終了コード " + process.ExitCode + Environment.NewLine +
							(stdout + Environment.NewLine + stderr).Trim());
					if (!string.IsNullOrWhiteSpace(stderr))
						log(stderr.TrimEnd());

					return stdout;
				}
				finally
				{
					if (!process.HasExited)
						StopProcessTree(process, directory, log);
				}
			}
		}

		private static void StopProcessTree(Process process, string directory, Action<string> log)
		{
			try
			{
				var startInfo = new ProcessStartInfo
				{
					FileName = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
					Arguments = "/PID " + process.Id + " /T /F",
					WorkingDirectory = directory,
					UseShellExecute = false,
					CreateNoWindow = true,
				};
				using (Process stop = Process.Start(startInfo))
					if (!stop.WaitForExit(5000))
						stop.Kill();
			}
			catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
			{
				log("子プロセスの終了処理: " + ex.Message);
			}

			try
			{
				if (!process.HasExited)
					process.Kill();
			}
			catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
			{
				log("プロセス終了処理: " + ex.Message);
			}
		}
	}
}
