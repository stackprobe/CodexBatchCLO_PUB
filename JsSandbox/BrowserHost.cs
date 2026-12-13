using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace HLTStudio.JsSandbox
{
	internal static class BrowserHost
	{
		private const string Origin = "http://js-sandbox.invalid/";
		private const string Entry = Origin + "index.html";
		private const string Harness = Origin + "Harness.js";
		private const string Worker = Origin + "Worker.js";
		private const string Experiment = Origin + Program.InputFile;
		private const string Policy = "default-src 'none'; connect-src 'none'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; ";
		private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

		internal static int Run(string instance, string jobName, long deadline, int limit)
		{
			Outcome outcome = Outcome.Failure("security-error", "WebView2 の監督プロセスが終了しました。");
			CoreWebView2Controller controller = null;
			try
			{
				using (var current = Process.GetCurrentProcess())
					ProcessJob.RequireMember(jobName, current.Handle);
				RequireUnmodifiedOptions();
				using (var window = new Form { ShowInTaskbar = false })
				{
					IntPtr windowHandle = window.Handle;
					Action<Outcome> finish = result =>
					{
						outcome = result;
						Application.ExitThread();
					};
					EventHandler start = null;
					start = async (sender, args) =>
					{
						Application.Idle -= start;
						try
						{
							string profile = Path.Combine(instance, "Profile");
							if (Directory.Exists(profile))
								throw new InvalidOperationException("新規の WebView2 プロファイルを確保できませんでした。");
							var options = new CoreWebView2EnvironmentOptions
							{
								ExclusiveUserDataFolderAccess = true,
								AllowSingleSignOnUsingOSPrimaryAccount = false,
								AreBrowserExtensionsEnabled = false,
								AdditionalBrowserArguments = "--disable-background-networking --disable-component-update --disable-sync --disable-features=MediaRouter --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\"",
							};
							CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, profile, options);
							controller = await environment.CreateCoreWebView2ControllerAsync(windowHandle);
							controller.IsVisible = false;
							if (!string.Equals(Path.GetFullPath(environment.UserDataFolder), profile, StringComparison.OrdinalIgnoreCase))
								throw new InvalidOperationException("専用 WebView2 プロファイルが使用されていません。");

							Configure(environment, controller.CoreWebView2, instance, jobName, deadline, limit, finish);
							controller.CoreWebView2.Navigate(Entry);
						}
						catch (Exception ex)
						{
							finish(Outcome.Failure("security-error", ex.Message));
						}
					};
					Application.Idle += start;
					Application.Run();
					controller?.Close();
				}
			}
			catch (Exception ex)
			{
				outcome = Outcome.Failure("security-error", ex.Message);
			}

			string payload = Program.Serializer(limit * 4).Serialize(outcome);
			if (Utf8.GetByteCount(payload) > limit)
			{
				outcome = Outcome.Failure("output-limit", "JSON が出力サイズ上限を超えました。");
				payload = Program.Serializer(limit * 4).Serialize(outcome);
			}
			Program.WriteResult(Path.Combine(instance, Program.ResponseFile), payload);
			return outcome.ExitCode;
		}

		private static void Configure(CoreWebView2Environment environment, CoreWebView2 view, string instance,
			string jobName, long deadline, int limit, Action<Outcome> finish)
		{
			RequireProcessTree(environment, view, jobName);
			view.Settings.AreHostObjectsAllowed = false;
			view.Settings.AreDevToolsEnabled = false;
			view.Settings.AreDefaultScriptDialogsEnabled = false;
			view.Settings.AreBrowserAcceleratorKeysEnabled = false;
			view.Settings.IsWebMessageEnabled = true;
			if (view.Settings.AreHostObjectsAllowed || view.Settings.AreDevToolsEnabled)
				throw new InvalidOperationException("WebView2 のホストアクセスを制限できませんでした。");

			view.PermissionRequested += (sender, args) =>
			{
				args.State = CoreWebView2PermissionState.Deny;
				args.Handled = true;
			};
			view.NewWindowRequested += (sender, args) => args.Handled = true;
			view.FrameNavigationStarting += (sender, args) => args.Cancel = true;
			view.DownloadStarting += (sender, args) => args.Cancel = true;
			view.LaunchingExternalUriScheme += (sender, args) => args.Cancel = true;
			view.BasicAuthenticationRequested += (sender, args) => args.Cancel = true;
			view.ClientCertificateRequested += (sender, args) => args.Handled = true;
			view.ServerCertificateErrorDetected += (sender, args) => args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
			bool initialNavigation = true;
			view.NavigationStarting += (sender, args) =>
			{
				args.Cancel = !initialNavigation || args.Uri != Entry;
				initialNavigation = false;
			};
			view.NavigationCompleted += (sender, args) =>
			{
				if (!args.IsSuccess)
					finish(Outcome.Failure("security-error", "専用ページを読み込めませんでした。 " + args.WebErrorStatus));
			};
			view.ProcessFailed += (sender, args) =>
				finish(Outcome.Failure("security-error", "WebView2 のプロセスで異常が発生しました。 " + args.ProcessFailedKind));

			view.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
			var resources = new Dictionary<string, Resource>
			{
				[Entry] = new Resource(ReadAsset("Harness.html"), "text/html", Policy + "script-src " + Harness + "; worker-src " + Worker),
				[Harness] = new Resource(ReadAsset("Harness.js"), "text/javascript", Policy),
				[Worker] = new Resource(ReadAsset("Worker.js"), "text/javascript", Policy + "script-src " + Experiment + "; worker-src 'none'"),
				[Experiment] = new Resource(File.ReadAllBytes(Path.Combine(instance, Program.InputFile)), "text/javascript", Policy),
			};
			view.WebResourceRequested += (sender, args) =>
			{
				Resource resource;
				if (args.Request.Method == "GET" && resources.TryGetValue(args.Request.Uri, out resource))
				{
					args.Response = environment.CreateWebResourceResponse(new MemoryStream(resource.Bytes, false), 200, "OK",
						"Content-Type: " + resource.ContentType + "; charset=utf-8\r\n" +
						"Content-Security-Policy: " + resource.Policy + "\r\n" +
						"Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n");
				}
				else
				{
					args.Response = environment.CreateWebResourceResponse(new MemoryStream(), 403, "Blocked", "Cache-Control: no-store\r\n");
				}
			};

			bool started = false;
			bool workerAllowed = false;
			view.WebMessageReceived += (sender, args) =>
			{
				try
				{
					if (args.Source != Entry)
						throw new InvalidOperationException("想定外のページからメッセージを受信しました。");

					string json = args.WebMessageAsJson;
					if (Utf8.GetByteCount(json) > limit)
					{
						finish(Outcome.Failure("output-limit", "JSON が出力サイズ上限を超えました。"));
						return;
					}

					var message = Program.Serializer(limit * 4).Deserialize<Outcome>(json);
					if (message == null)
						throw new InvalidOperationException("結果メッセージがありません。");
					RequireProcessTree(environment, view, jobName);
					if (!started && message.Status == "ready")
					{
						started = true;
						long remaining = (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency - 500;
						if (remaining <= 0)
						{
							finish(Outcome.Failure("timeout", "WebView2 の準備中に時間上限に達しました。"));
							return;
						}
						view.PostWebMessageAsJson(Program.Serializer(1024).Serialize(new { timeout = remaining, limit }));
						return;
					}
					if (started && !workerAllowed && message.Status == "worker-ready")
					{
						workerAllowed = true;
						view.PostWebMessageAsJson("true");
						return;
					}
					if (!started || (!workerAllowed && (message.Status == "ok" || message.Status == "javascript-error")) ||
						(message.Status != "ok" && message.Status != "javascript-error" &&
						message.Status != "timeout" && message.Status != "output-limit" && message.Status != "security-error"))
						throw new InvalidOperationException("結果の状態が正しくありません。");
					if (message.Status != "ok")
						message = Outcome.Failure(message.Status, message.Message);
					message.BrowserVersion = environment.BrowserVersionString;
					message.RuntimeVersion = Environment.Version.ToString();
					message.Architecture = Environment.Is64BitProcess ? "x64" : "x86";
					finish(message);
				}
				catch (Exception ex)
				{
					finish(Outcome.Failure("security-error", ex.Message));
				}
			};
		}

		private static void RequireProcessTree(CoreWebView2Environment environment, CoreWebView2 view, string jobName)
		{
			using (var browser = Process.GetProcessById(checked((int)view.BrowserProcessId)))
				ProcessJob.RequireMember(jobName, browser.Handle);
			foreach (CoreWebView2ProcessInfo info in environment.GetProcessInfos())
			{
				Process process;
				try
				{
					process = Process.GetProcessById(info.ProcessId);
				}
				catch (ArgumentException)
				{
					continue; // 取得した一覧のプロセスが既に終了している。
				}
				using (process)
					ProcessJob.RequireMember(jobName, process.Handle);
			}
		}

		private static void RequireUnmodifiedOptions()
		{
			foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
			{
				if (((string)entry.Key).StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("WebView2 の設定を上書きする環境変数が存在します。");
			}
			const string policy = @"SOFTWARE\Policies\Microsoft\Edge\WebView2";
			using (RegistryKey userPolicy = Registry.CurrentUser.OpenSubKey(policy))
			using (RegistryKey machinePolicy = Registry.LocalMachine.OpenSubKey(policy))
			{
				if (userPolicy != null || machinePolicy != null)
					throw new InvalidOperationException("WebView2 の設定を上書きできるポリシーが存在します。");
			}
		}

		private static byte[] ReadAsset(string name)
		{
			using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HLTStudio.JsSandbox." + name))
			using (var buffer = new MemoryStream())
			{
				if (stream == null)
					throw new InvalidOperationException("隔離ページのリソースがありません。 " + name);
				stream.CopyTo(buffer);
				return buffer.ToArray();
			}
		}

		private sealed class Resource
		{
			internal readonly byte[] Bytes;
			internal readonly string ContentType;
			internal readonly string Policy;

			internal Resource(byte[] bytes, string contentType, string policy)
			{
				Bytes = bytes;
				ContentType = contentType;
				Policy = policy;
			}
		}
	}
}
