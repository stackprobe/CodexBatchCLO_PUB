using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;

namespace HLTStudio
{
	public static class Logger
	{
		private static string LOG_FILE_MAIN => Path.Combine(Consts.LOG_DIR, Consts.LOG_FILE_NAME);
		private static string LOG_FILE_BACKUP_001 => LOG_FILE_MAIN + "~001.log";
		private static string LOG_FILE_BACKUP_002 => LOG_FILE_MAIN + "~002.log";

		public static void Initialize()
		{
			SCommon.CreateDir(Consts.LOG_DIR);

			object syncRoot = new object();
			bool rotating = false;
			int newlineBytes = Encoding.UTF8.GetByteCount(Environment.NewLine);
			int preambleBytes = Encoding.UTF8.GetPreamble().Length;

			ProcMain.WriteLog = message =>
			{
				try
				{
					string line = $"[{SimpleDateTime.Now}] {message}";
					long entryBytes = (long)Encoding.UTF8.GetByteCount(line) + newlineBytes;

					if (entryBytes + preambleBytes > Consts.LOG_FILE_SIZE_MAX)
					{
						line = $"[{SimpleDateTime.Now}] 1件のログ出力がサイズ上限を超えたため省略しました。";
						entryBytes = Encoding.UTF8.GetByteCount(line) + newlineBytes;
					}

					Console.WriteLine(line);

					lock (syncRoot)
					{
						// ローテーション中に共通ファイル操作が出すログはコンソールへ出力済み。
						if (rotating)
							return;

						var logFile = new FileInfo(LOG_FILE_MAIN);
						if (logFile.Exists && logFile.Length + entryBytes > Consts.LOG_FILE_SIZE_MAX)
						{
							rotating = true;
							try
							{
								RotateLogs();
							}
							finally
							{
								rotating = false;
							}
						}

						using (var writer = SCommon.OpenFile_m.OpenTextFileForAppend(LOG_FILE_MAIN, Encoding.UTF8))
						{
							writer.WriteLine(line);
						}
					}
				}
				catch
				{ }
			};
		}

		private static void RotateLogs()
		{
			SCommon.DeletePath(LOG_FILE_BACKUP_002);

			if (File.Exists(LOG_FILE_BACKUP_001))
				SCommon.EnsureMoveFile(LOG_FILE_BACKUP_001, LOG_FILE_BACKUP_002);

			SCommon.EnsureMoveFile(LOG_FILE_MAIN, LOG_FILE_BACKUP_001);
		}
	}
}
