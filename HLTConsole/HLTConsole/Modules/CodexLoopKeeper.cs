using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;

namespace HLTStudio.Modules
{
	public static class CodexLoopKeeper
	{
		public static void Run()
		{
			if (Common.EvStop.WaitOne(0))
				throw new ProcessTerminationRequested("プロセス終了イベントを受信しました。");

			for (; ; )
			{
				var quotaWindows = TryGet残りトークンセット();

				if (quotaWindows != null && IsOk残りトークン(quotaWindows))
					return;

				WaitBeforeRetry();
			}
		}

		private static CodexService.残りトークンセット_t TryGet残りトークンセット()
		{
			try
			{
				return new CodexService().Get残りトークンセット();
			}
			catch (Exception ex) when (!(ex is ProcessTerminationRequested))
			{
				ProcMain.WriteLog($"Codexの利用枠を取得できませんでした。({ex.GetType().Name})");
				return null;
			}
		}

		internal static void WaitBeforeRetry()
		{
			const int waitMinutes = 5;

			ProcMain.WriteLog($"{waitMinutes}分間待機します。");

			if (Common.EvStop.WaitOne(TimeSpan.FromMinutes(waitMinutes)))
				throw new ProcessTerminationRequested("プロセス終了イベントを受信しました。");

			ProcMain.WriteLog("再開します。");
		}

		private static bool IsOk残りトークン(CodexService.残りトークンセット_t quotaWindows)
		{
			foreach (var quotaWindow in quotaWindows.Array)
			{
				ProcMain.WriteLog("残りトークン量：{");
				ProcMain.WriteLog($"nt.使用済みパーセント: {quotaWindow.使用済みパーセント:F3}");
				ProcMain.WriteLog($"nt.使用可能パーセント: {quotaWindow.使用可能パーセント:F3}");
				ProcMain.WriteLog($"nt.利用制限の時間枠_H: {quotaWindow.利用制限の時間枠_H:F3}");
				ProcMain.WriteLog($"nt.リセットまでの時間_H: {quotaWindow.リセットまでの時間_H:F3}");
				ProcMain.WriteLog($"nt.前回リセットからの経過時間_H: {quotaWindow.前回リセットからの経過時間_H:F3}");
				ProcMain.WriteLog($"nt.リセットまでの時間_パーセント: {quotaWindow.リセットまでの時間_パーセント:F3}");
				ProcMain.WriteLog("}");
			}

			foreach (var quotaWindow in quotaWindows.Array)
			{
				var a = quotaWindow.使用可能パーセント / 100.0;
				var b = quotaWindow.リセットまでの時間_パーセント / 100.0;

				ProcMain.WriteLog($"a: {a:F5}");
				ProcMain.WriteLog($"b: {b:F5}");

				a = SCommon.ToRange(a, 0.0, 1.0); // 2bs
				b = SCommon.ToRange(b, 0.0, 1.0); // 2bs

				// 利用枠が12時間未満の場合、リセットが近づくにつれて必要な残量の割合を下げる。
				// 残り時間が枠の全長から80分になるまでは100%から80%へ、80分から20分までは80%から20%へ線形に下げる。
				// 残り20分未満は20%で固定する。
				if (quotaWindow.利用制限の時間枠_H < 12.0)
				{
					const double LOWER_THRESHOLD_MINUTES = 20.0;
					const double UPPER_THRESHOLD_MINUTES = 80.0;
					const double 時間枠の下限_MINUTE = 100.0; // rough limit
					double remainingMinutes = quotaWindow.リセットまでの時間_H * 60.0;
					double windowMinutes = quotaWindow.利用制限の時間枠_H * 60.0;

					windowMinutes = Math.Max(windowMinutes, 時間枠の下限_MINUTE);
					remainingMinutes = Math.Min(remainingMinutes, windowMinutes);

					if (remainingMinutes < LOWER_THRESHOLD_MINUTES)
						b = 0.2;
					else if (remainingMinutes <= UPPER_THRESHOLD_MINUTES)
						b = 0.2 + 0.6 * ((remainingMinutes - LOWER_THRESHOLD_MINUTES) / (UPPER_THRESHOLD_MINUTES - LOWER_THRESHOLD_MINUTES));
					else
						b = 0.8 + 0.2 * ((remainingMinutes - UPPER_THRESHOLD_MINUTES) / (windowMinutes - UPPER_THRESHOLD_MINUTES));
				}
				else
				{
					const double KEEP_RATE = 0.1;

					b *= 1.0 - KEEP_RATE;
					b += KEEP_RATE;

					//b = 0; // zantei zantei zantei zantei zantei
				}

				ProcMain.WriteLog($"a: {a:F5} (Modified)");
				ProcMain.WriteLog($"b: {b:F5} (Modified)");

				if (a - b < -SCommon.EPSIRLON) // ? Clearly a < b
				{
					ProcMain.WriteLog("残りトークン量が規定値を下回っています！");

					return false;
				}
			}
			return true;
		}
	}
}
