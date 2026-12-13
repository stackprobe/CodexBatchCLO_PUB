using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using HLTStudio.Commons;
using HLTStudio.Modules;

namespace HLTStudio
{
	class Program
	{
		static void Main(string[] args)
		{
			ProcMain.CUIMain(new Program().Main2);
		}

		private void Main2(ArgsReader ar)
		{
			if (ProcMain.DEBUG)
			{
				Main3();
			}
			else
			{
				Main4(ar);
			}
			SCommon.OpenOutputDirIfCreated();
		}

		private void Main3()
		{
#if DEBUG
			// -- choose one --

			//Main4(new ArgsReader(new string[] { }));
			//Main4(new ArgsReader(new string[] { }));
			//Main4(new ArgsReader(new string[] { }));

			// --
#endif
			SCommon.Pause();
		}

		private void Main4(ArgsReader ar)
		{
			try
			{
				Main5(ar);
			}
			catch (Exception ex)
			{
				ProcMain.WriteLog(ex);

				MessageBox.Show(ex.ToString(), $"{Path.GetFileNameWithoutExtension(ProcMain.SelfFile)} / エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
			}
		}

		private void Main5(ArgsReader ar)
		{
			using (Common.EvStop = SCommon.CreateHandle_m.CreateNamedEvent(Consts.EV_STOP_NAME))
			{
				if (ar.ArgIs("/S"))
				{
					Common.EvStop.Set();
					return;
				}
				ar.End();

				Logger.Initialize();

				try
				{
					ProcMain.WriteLog("CodexBatch-CLO.Go");

					SCommon.CreateDir(Consts.CODEX_DEFAULT_WORKING_DIR);

					for (; ; )
					{
						ProcMain.WriteLog($"CodexBatch-CLO.繰り返し処理開始");

						var operations = OperationServer.GetOperations();
						SCommon.CRandom.Shuffle(operations);
						foreach (var operation in operations)
						{
							try
							{
								ProcMain.WriteLog($"CodexBatch-CLO.オペレーション開始");

								CodexService service = new CodexService();

								operation(service);

								ProcMain.WriteLog($"CodexBatch-CLO.オペレーション終了");
							}
							catch (ProcessTerminationRequested)
							{
								throw;
							}
							catch (Exception ex)
							{
								ProcMain.WriteLog($"CodexBatch-CLO.オペレーション失敗");
								ProcMain.WriteLog(ex);
								CodexLoopKeeper.WaitBeforeRetry();
							}
						}

						ProcMain.WriteLog("CodexBatch-CLO.繰り返し処理終了");
					}
				}
				catch (Exception ex)
				{
					ProcMain.WriteLog("CodexBatch-CLO.中止またはエラー終了");
					ProcMain.WriteLog(ex);
				}
			}
		}
	}
}
