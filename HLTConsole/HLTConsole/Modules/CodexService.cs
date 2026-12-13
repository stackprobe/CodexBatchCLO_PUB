using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;

namespace HLTStudio.Modules
{
	public class CodexService
	{
		public class 残りトークンセット_t
		{
			/// <summary>
			/// 残りトークン量のセット。取得できた利用枠を時間枠の短い順に格納する。
			/// </summary>
			public 残りトークン量_t[] Array;
		}

		public class 残りトークン量_t
		{
			/// <summary>
			/// 使用済みパーセント(0～100)
			/// </summary>
			public double 使用済みパーセント;

			/// <summary>
			/// 使用可能パーセント(0～100)
			/// </summary>
			public double 使用可能パーセント => 100.0 - this.使用済みパーセント;

			/// <summary>
			/// 利用制限の時間枠(単位：時間)
			/// 2026.12.3 現在、5時間と7日間の枠がある。
			/// </summary>
			public double 利用制限の時間枠_H;

			/// <summary>
			/// 次にリセットされるまでの時間(単位：時間)
			/// </summary>
			public double リセットまでの時間_H;

			/// <summary>
			/// 前回のリセットからの経過時間(単位：時間)
			/// </summary>
			public double 前回リセットからの経過時間_H => this.利用制限の時間枠_H - this.リセットまでの時間_H;

			/// <summary>
			/// 次にリセットされるまでの時間(0～100)
			/// </summary>
			public double リセットまでの時間_パーセント => this.リセットまでの時間_H * 100.0 / this.利用制限の時間枠_H;
		}

		/// <summary>
		/// 残りトークンセットを取得する。
		/// 実行に失敗したら例外を投げること。
		/// </summary>
		/// <returns>残りトークンセット</returns>
		public 残りトークンセット_t Get残りトークンセット()
		{
			var result = CodexRunner.ReadRateLimits();
			var limitsById = CodexRunner.GetValue(result, "rateLimitsByLimitId") as Dictionary<string, object>;
			var limits = CodexRunner.GetValue(limitsById, "codex") as Dictionary<string, object> ??
				CodexRunner.GetValue(result, "rateLimits") as Dictionary<string, object>;
			DateTimeOffset now = DateTimeOffset.UtcNow;
			var windows = new[] { ReadWindow(limits, "primary", now), ReadWindow(limits, "secondary", now) }
				.Where(window => window != null)
				.OrderBy(window => window.利用制限の時間枠_H)
				.ToArray();
			if (windows.Length == 0)
				throw new InvalidOperationException("Codex の利用枠を取得できませんでした。");

			return new 残りトークンセット_t { Array = windows };
		}

		private static 残りトークン量_t ReadWindow(Dictionary<string, object> limits, string name, DateTimeOffset now)
		{
			object value = CodexRunner.GetValue(limits, name);
			if (value == null)
				return null;

			var window = value as Dictionary<string, object>;
			var used = CodexRunner.GetValue(window, "usedPercent");
			var minutes = CodexRunner.GetValue(window, "windowDurationMins");
			var resetsAt = CodexRunner.GetValue(window, "resetsAt");

			if (!(used is int || used is long || used is decimal || used is double) ||
				!(minutes is int) || !(resetsAt is int || resetsAt is long))
				throw new InvalidOperationException("Codex の利用枠を取得できませんでした。 " + name);

			double usedPercent = Convert.ToDouble(used);
			double hours = (int)minutes / 60.0;
			if (double.IsNaN(usedPercent) || usedPercent < 0.0 || 100.0 < usedPercent || hours <= 0.0)
				throw new InvalidOperationException("Codex の利用枠の値が正しくありません。 " + name);

			double remainingHours = (DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(resetsAt)) - now).TotalHours;
			return new 残りトークン量_t
			{
				使用済みパーセント = usedPercent,
				利用制限の時間枠_H = hours,
				リセットまでの時間_H = Math.Max(0.0, Math.Min(hours, remainingHours)),
			};
		}

		public void Execute(string prompt, string workingDir = Consts.CODEX_DEFAULT_WORKING_DIR)
		{
			CodexLoopKeeper.Run();

			CodexServiceUtility.Execute(prompt, workingDir, this.P_Execute);
		}

		/// <summary>
		/// 単発でプロンプト処理を実行する。
		/// 実行に失敗したら例外を投げること。
		/// </summary>
		/// <param name="prompt">プロンプト・指示</param>
		/// <param name="workingDir">作業ルート</param>
		/// <returns>実行結果(Codexの出力)</returns>
		private string P_Execute(string prompt, string workingDir)
		{
			string sessionId = null;
			return CodexRunner.Execute(CodexRunner.FindExecutable(), prompt, workingDir, ref sessionId);
		}

#if false // 不使用

		/// <summary>
		/// チャットのセッション
		/// </summary>
		public class Session : IDisposable
		{
			private readonly string Executable;
			private readonly object SyncRoot = new object();
			private string SessionId;
			private bool Disposed;

			/// <summary>
			/// チャットの実行環境を準備する。Codex のスレッドは最初のプロンプトで開始する。
			/// 実行に失敗したら例外を投げること。
			/// </summary>
			public Session()
			{
				this.Executable = CodexRunner.FindExecutable();
			}

			public void Execute(string prompt, string workingDir = Consts.CODEX_DEFAULT_WORKING_DIR)
			{
				CodexServiceUtility.Execute(prompt, workingDir, this.SP_Execute);
			}

			/// <summary>
			/// このチャット内でプロンプト処理を実行する。
			/// 実行に失敗したら例外を投げること。
			/// </summary>
			/// <param name="prompt">プロンプト・指示</param>
			/// <param name="workingDir">作業ルート</param>
			/// <returns>実行結果(Codexの出力)</returns>
			private string SP_Execute(string prompt, string workingDir)
			{
				lock (this.SyncRoot)
				{
					if (this.Disposed)
						throw new ObjectDisposedException(nameof(Session));

					return CodexRunner.Execute(this.Executable, prompt, workingDir, ref this.SessionId);
				}
			}

			/// <summary>
			/// チャットのセッションを終了する。
			/// 例外を投げてはならない。
			/// </summary>
			public void Dispose()
			{
				lock (this.SyncRoot)
				{
					this.Disposed = true;
					this.SessionId = null;
				}
			}
		}
#endif
	}
}
