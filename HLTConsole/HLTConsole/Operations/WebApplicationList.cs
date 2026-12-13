using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using HLTStudio.Commons;

namespace HLTStudio.Operations
{
	internal static class WebApplicationList
	{
		private const string LIST_FILE = "application-list.js";
		private const string LIST_PREFIX = "window.applicationList = ";
		private const string OUTPUT_FOLDER = "outputFolder";

		public static bool HasDestination(Dictionary<string, string> publication)
		{
			return publication.ContainsKey(OUTPUT_FOLDER);
		}

		public static void MoveIntoOutput(string appDir, string outputDir, string folderName,
			string publicationFile, Dictionary<string, string> publication)
		{
			string baseDir = Path.Combine(outputDir, folderName);
			string destination = baseDir;
			for (int number = 2; SCommon.IsExistsPath(destination); number++)
				destination = baseDir + "-" + number;

			// 移動後に停止しても、確定した公開先を使って一覧の更新を再開できる。
			publication[OUTPUT_FOLDER] = Path.GetFileName(destination);
			SaveText(publicationFile, new JavaScriptSerializer().Serialize(publication));

			ProcMain.WriteLog("Webアプリ公開先 " + destination);
			SCommon.EnsureMoveDir(appDir, destination);
		}

		public static void AddPublishedApp(string outputDir, Dictionary<string, string> publication)
		{
			string folder = publication[OUTPUT_FOLDER];
			if (!SCommon.IsFairLocalPath(folder, -1) || folder == "." || folder == ".." ||
				!File.Exists(Path.Combine(outputDir, folder, "index.html")))
				throw new InvalidOperationException("一覧に登録するアプリの公開先が正しくありません。 " + folder);

			string path = Uri.EscapeDataString(folder) + "/index.html";
			string listFile = Path.Combine(outputDir, LIST_FILE);
			var serializer = new JavaScriptSerializer();
			var entries = new List<Dictionary<string, string>>();
			if (File.Exists(listFile))
			{
				string script = File.ReadAllText(listFile, Encoding.UTF8).Trim();
				if (!script.StartsWith(LIST_PREFIX, StringComparison.Ordinal) || !script.EndsWith(";", StringComparison.Ordinal))
					throw new InvalidDataException("アプリ一覧の書式が正しくありません。 " + listFile);
				entries = serializer.Deserialize<List<Dictionary<string, string>>>(
					script.Substring(LIST_PREFIX.Length, script.Length - LIST_PREFIX.Length - 1));
			}

			entries.RemoveAll(entry => string.Equals(entry["path"], path, StringComparison.OrdinalIgnoreCase));
			entries.Add(new Dictionary<string, string>
			{
				["path"] = path,
				["name"] = publication["name"].Trim(),
				["description"] = publication["summary"].Trim(),
			});
			string rows = string.Join(",\r\n", entries.OrderBy(entry => entry["path"], StringComparer.Ordinal)
				.Select(entry => "\t" + serializer.Serialize(entry)));
			SaveText(listFile, LIST_PREFIX + "[\r\n" + rows + "\r\n];\r\n");
		}

		private static void SaveText(string path, string text)
		{
			string temp = path + ".tmp";
			try
			{
				File.WriteAllText(temp, text, new UTF8Encoding(false));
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
	}
}
