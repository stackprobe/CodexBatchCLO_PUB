using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;
using HLTStudio.Modules;

namespace HLTStudio.Modules
{
	public static class CodexServiceUtility
	{
		public static void Execute(string prompt, string workingDir, Func<string, string, string> routine)
		{
			prompt = (prompt ?? "").Trim();

			if (prompt == "")
				throw new Exception("Bad prompt");

			ProcMain.WriteLog("投入するプロンプト：{");
			ProcMain.WriteLog(prompt);
			ProcMain.WriteLog("}");

			if (string.IsNullOrEmpty(workingDir))
				throw new Exception("Bad workingDir");

			ProcMain.WriteLog("作業ディレクトリ：" + workingDir);

			if (!Directory.Exists(workingDir))
				throw new Exception("no workingDir");

			if (routine == null)
				throw new Exception("Bad routine");

			string result = routine(prompt, workingDir);

			result = (result ?? "").Trim();

			ProcMain.WriteLog("実行結果：{");
			ProcMain.WriteLog(result);
			ProcMain.WriteLog("}");
		}
	}
}
