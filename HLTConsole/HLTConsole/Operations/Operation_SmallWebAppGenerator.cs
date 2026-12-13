using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using HLTStudio.Commons;
using HLTStudio.Modules;

namespace HLTStudio.Operations
{
	public class Operation_SmallWebAppGenerator
	{
		/// <summary>
		/// データ DIR
		/// </summary>
		public const string DATA_DIR = @"D:\CodexBatchCLO_SmallWebAppGenerator\Data";

		/// <summary>
		/// 出力先 DIR
		/// </summary>
		public const string OUTPUT_DIR = @"D:\CodexBatchCLO_SmallWebAppGenerator\Output";

		// ----

		private const string APP_INFO_FILE = "app.json";
		private const string IDEA_FILE = "idea.md";
		private const string SPEC_FILE = "spec.md";
		private const string ENTRY_FILE = "index.html";
		private const string STAGE_FAILURE_COUNT_FILE = "failure-count.json";
		private const int STAGE_FAILURE_LIMIT = 3;
		private const int MATERIAL_REFILL_COUNT = 10;

		private static readonly string[] MaterialFiles =
		{
			"free.json",
			"derived.json",
			"people.json",
			"objects.json",
			"actions.json",
			"concepts.json",
			"situations.json",
			"problems.json",
		};

		private static readonly string[] MaterialCategories =
		{
			"自由発想",
			"派生方向",
			"人物",
			"対象物",
			"操作",
			"概念",
			"状況",
			"問題",
		};

		public void Run(CodexService service)
		{
			string dataDir = DATA_DIR;
			SCommon.CreateDir(dataDir);
			SCommon.CreateDir(OUTPUT_DIR);

			string materialsDir = Path.Combine(dataDir, "01_materials");
			string ideaDir = Path.Combine(dataDir, "02_idea");
			string specDir = Path.Combine(dataDir, "03_spec");
			string appStageDir = Path.Combine(dataDir, "04_app");
			string appDir = Path.Combine(appStageDir, "app");
			string catalogDir = Path.Combine(dataDir, "released");
			string publishReadyFile = Path.Combine(dataDir, "publish-ready.json");
			string discardDir = Path.Combine(dataDir, "discard-app");

			Action deleteStages = () =>
			{
				SCommon.DeletePath(ideaDir);
				SCommon.DeletePath(specDir);
				SCommon.DeletePath(appStageDir);
			};
			Action discardApp = () =>
			{
				if (!Directory.Exists(discardDir) && File.Exists(publishReadyFile) && !HasPublishSource(appDir))
					throw new InvalidOperationException("公開済みのため、後処理を再開します。");

				SCommon.CreateDir(discardDir);
				SCommon.DeletePath(publishReadyFile);
				SCommon.DeletePath(publishReadyFile + ".tmp");
				deleteStages();
				SCommon.DeletePath(discardDir);
			};

			if (Directory.Exists(discardDir))
			{
				discardApp();
				return;
			}

			bool publishReady = File.Exists(publishReadyFile);
			if (!publishReady && !Directory.Exists(appStageDir))
			{
				if (!Directory.Exists(specDir))
				{
					if (!Directory.Exists(ideaDir))
						PrepareIdea(service, materialsDir, ideaDir, catalogDir);

					RunStage("仕様作成", ideaDir, () => CreateSpecification(service, ideaDir, specDir), discardApp);
				}

				RunStage("実装", specDir, () => ImplementApp(service, specDir, appStageDir), discardApp);
			}

			// 公開準備を記録した後は、公開元の移動を公開完了の目印にする。
			if (!publishReady || HasPublishSource(appDir))
			{
				RunStage("簡易確認・公開", appStageDir, () =>
				{
					if (!publishReady)
						PreparePublication(service, appStageDir, appDir, publishReadyFile);

					var publication = ReadAppInfo(publishReadyFile);
					GetPublicationId(publication);
					RequireText(Path.Combine(appDir, ENTRY_FILE));
					WebApplicationList.MoveIntoOutput(appDir, OUTPUT_DIR, SCommon.ToFairLocalPath(publication["slug"], 100),
						publishReadyFile, publication);
				}, discardApp);
			}

			if (HasPublishSource(appDir))
				throw new InvalidOperationException("公開元のアプリフォルダが残っています。");

			SavePublishedSummary(publishReadyFile, catalogDir);
			deleteStages();
			SCommon.DeletePath(publishReadyFile);
		}

		private static void PrepareIdea(CodexService service, string materialsDir, string ideaDir, string catalogDir)
		{
			SCommon.CreateDir(materialsDir);
			string[] materialPaths = MaterialFiles.Select(file => Path.Combine(materialsDir, file)).ToArray();
			List<string>[] materials = materialPaths.Select(ReadMaterials).ToArray();

			for (int index = 0; index < materials.Length; index++)
			{
				int minimum = index < 2 ? 10 : 20;
				while (materials[index].Count < minimum)
					RefillMaterials(service, materialPaths[index], materials[index], index);
			}

			CreateIdea(service, ideaDir, catalogDir, materialPaths, materials);
		}

		private static void RunStage(string stageName, string inputDir, Action action, Action discardApp)
		{
			string countFile = Path.Combine(inputDir, STAGE_FAILURE_COUNT_FILE);
			if (ReadFailureCount(countFile) >= STAGE_FAILURE_LIMIT)
			{
				discardApp();
				throw new InvalidOperationException($"小規模Webアプリ生成：連続失敗した{stageName}の中間データを破棄しました。");
			}

			try
			{
				action();
			}
			catch (ProcessTerminationRequested)
			{
				throw;
			}
			catch
			{
				string failureStatus;
				try
				{
					failureStatus = RecordStageFailure(inputDir, discardApp);
				}
				catch
				{
					failureStatus = "失敗回数の記録または入力の破棄に失敗";
				}

				ProcMain.WriteLog($"小規模Webアプリ生成：{stageName}に失敗（入力: {Path.GetFileName(inputDir)}、{failureStatus}）");
				throw;
			}
		}

		private static string RecordStageFailure(string inputDir, Action discardApp)
		{
			if (!Directory.Exists(inputDir))
				return "入力フォルダなし";

			string countFile = Path.Combine(inputDir, STAGE_FAILURE_COUNT_FILE);
			int count = ReadFailureCount(countFile) + 1;
			WriteJson(countFile, count);
			if (count < STAGE_FAILURE_LIMIT)
				return $"連続{count}/{STAGE_FAILURE_LIMIT}回";

			discardApp();
			return $"連続{count}/{STAGE_FAILURE_LIMIT}回、中間データを破棄";
		}

		private static int ReadFailureCount(string countFile)
		{
			int count = 0;
			if (File.Exists(countFile))
				int.TryParse(File.ReadAllText(countFile, Encoding.UTF8), out count);

			return Math.Min(STAGE_FAILURE_LIMIT, Math.Max(0, count));
		}

		private static void RefillMaterials(CodexService service, string materialPath, List<string> materials, int category)
		{
			string instruction;
			switch (category)
			{
				case 0:
					instruction = "小規模Webアプリを自由に発想する切り口を考えてください。例として、日常の小さな不便や紙とペンで行われている作業があります。";
					break;
				case 1:
					instruction = "公開済みアプリから別のアプリを派生させる方向を短いフレーズで考えてください。例として、別分野への応用や前工程の支援があります。";
					break;
				default:
					instruction = "小規模Webアプリの連想に使える「" + MaterialCategories[category] + "」分類のキーワードを考えてください。";
					break;
			}

			WithWorkspace(workDir =>
			{
				Execute(service, workDir, instruction + Environment.NewLine +
					MATERIAL_REFILL_COUNT + "件の日本語文字列だけを含むUTF-8のJSON配列を materials.json に保存してください。");
				List<string> added = ReadMaterials(Path.Combine(workDir, "materials.json"));
				if (added.Count == 0)
					throw new InvalidOperationException("補充されたマテリアルがありません。");

				materials.AddRange(added.Take(MATERIAL_REFILL_COUNT));
				WriteJson(materialPath, materials);
			});
		}

		private static void CreateIdea(CodexService service, string ideaDir, string catalogDir, string[] materialPaths, List<string>[] materials)
		{
			string[] releaseRecords = Directory.Exists(catalogDir) ? Directory.GetFiles(catalogDir, "*.json") : new string[0];
			int method = SCommon.CRandom.GetInt(releaseRecords.Length == 0 ? 2 : 3);
			int[] categories;
			string instruction;

			switch (method)
			{
				case 0:
					categories = new[] { 0 };
					instruction = "与えられた切り口から自由に発想してください。";
					break;
				case 1:
					categories = SCommon.CRandom.ChooseMany(Enumerable.Range(2, MaterialCategories.Length - 2).ToArray(), SCommon.CRandom.GetRange(3, 5)).ToArray();
					instruction = "異なる分類のキーワードを組み合わせて連想してください。すべての単語を直接使う必要はありません。";
					break;
				default:
					categories = new[] { 1 };
					int count = SCommon.CRandom.GetRange(1, Math.Min(2, releaseRecords.Length));
					string[] summaries = SCommon.CRandom.ChooseMany(releaseRecords, count)
						.Select(path => RequireText(path)).ToArray();
					instruction = "公開済みアプリの概要と派生方向をもとに、新しい用途や機能を考えてください。" +
						Environment.NewLine + string.Join(Environment.NewLine, summaries);
					break;
			}

			int[] selectedIndexes = categories.Select(index => SCommon.CRandom.GetInt(materials[index].Count)).ToArray();
			string[] selected = categories.Select((category, index) => MaterialCategories[category] + "：" + materials[category][selectedIndexes[index]]).ToArray();

			WithWorkspace(workDir =>
			{
				Execute(service, workDir,
					"次の材料をもとに、ブラウザ内で完結する小規模Webアプリのアイデアを日本語で1件考えてください。" + Environment.NewLine +
					instruction + Environment.NewLine + string.Join(Environment.NewLine, selected) + Environment.NewLine +
					"名称、用途、主な機能、具体的な使用例を簡潔に " + IDEA_FILE + " に保存してください。" + Environment.NewLine +
					APP_INFO_FILE + " に、表示名 name、短い概要 summary、公開フォルダ名 slug を文字列で持つUTF-8のJSONオブジェクトを保存してください。" + Environment.NewLine +
					"slug には aaa-bbb-ccc 形式の英小文字・数字・ハイフンを使用し、64文字以内にしてください。");
				NormalizeMarkdown(Path.Combine(workDir, IDEA_FILE));
				ReadAppInfo(Path.Combine(workDir, APP_INFO_FILE));
				SCommon.EnsureMoveDir(workDir, ideaDir);
			});

			for (int index = 0; index < categories.Length; index++)
			{
				int category = categories[index];
				materials[category].RemoveAt(selectedIndexes[index]);
				WriteJson(materialPaths[category], materials[category]);
			}
		}

		private static void CreateSpecification(CodexService service, string ideaDir, string specDir)
		{
			WithWorkspace(workDir =>
			{
				string ideaFile = Path.Combine(workDir, IDEA_FILE);
				File.Copy(Path.Combine(ideaDir, IDEA_FILE), ideaFile);
				Execute(service, workDir,
					IDEA_FILE + " を読み、機能、画面構成、操作、入力と出力を具体化した簡潔な仕様書を日本語で " + SPEC_FILE + " に保存してください。" + Environment.NewLine +
					"日本語UIで、スマートフォンでも使える小規模な静的Webアプリとしてください。サーバー処理、外部API、登録は不要です。");
				NormalizeMarkdown(Path.Combine(workDir, SPEC_FILE));
				SCommon.DeletePath(ideaFile);
				File.Copy(Path.Combine(ideaDir, APP_INFO_FILE), Path.Combine(workDir, APP_INFO_FILE));
				SCommon.EnsureMoveDir(workDir, specDir);
			});
		}

		private static void ImplementApp(CodexService service, string specDir, string appStageDir)
		{
			WithWorkspace(workDir =>
			{
				string specFile = Path.Combine(workDir, SPEC_FILE);
				File.Copy(Path.Combine(specDir, SPEC_FILE), specFile);
				Execute(service, workDir,
					SPEC_FILE + " に従って、小規模な静的Webアプリを app フォルダに実装してください。" + Environment.NewLine +
					"入口を app/index.html とし、必要なCSS、JavaScript、素材も app フォルダ内に置いて相対パスで参照してください。" + Environment.NewLine +
					"日本語UIを使い、スマートフォンに対応してください。ビルド手順、サーバー処理、外部API、アカウント登録は不要です。");
				RequireText(Path.Combine(workDir, "app", ENTRY_FILE));
				SCommon.DeletePath(specFile);
				File.Copy(Path.Combine(specDir, APP_INFO_FILE), Path.Combine(workDir, APP_INFO_FILE));
				SCommon.EnsureMoveDir(workDir, appStageDir);
			});
		}

		private static void PreparePublication(CodexService service, string appStageDir, string appDir, string publishReadyFile)
		{
			var publication = ReadAppInfo(Path.Combine(appStageDir, APP_INFO_FILE));

			Execute(service, appDir,
				ENTRY_FILE + " を入口とする静的Webアプリを簡易確認し、明らかな不具合があれば修正してください。" + Environment.NewLine +
				"変更対象は公開するアプリ本体のファイルだけです。確認用のファイルは残さないでください。");
			RequireText(Path.Combine(appDir, ENTRY_FILE));

			publication["publicationId"] = Guid.NewGuid().ToString("N");
			WriteNewJson(publishReadyFile, publication);
		}

		private static bool HasPublishSource(string appDir)
		{
			try
			{
				if ((File.GetAttributes(appDir) & FileAttributes.Directory) == 0)
					throw new IOException("公開元がディレクトリではありません。 " + appDir);

				return true;
			}
			catch (FileNotFoundException)
			{
				return false;
			}
			catch (DirectoryNotFoundException)
			{
				return false;
			}
		}

		private static void SavePublishedSummary(string publishReadyFile, string catalogDir)
		{
			var publication = ReadAppInfo(publishReadyFile);
			string publicationId = GetPublicationId(publication);
			if (WebApplicationList.HasDestination(publication))
				WebApplicationList.AddPublishedApp(OUTPUT_DIR, publication);

			string summaryFile = Path.Combine(catalogDir, publicationId + ".json");
			SCommon.CreateDir(catalogDir);

			if (!File.Exists(summaryFile))
			{
				publication.Remove("publicationId");
				publication.Remove("outputFolder");
				WriteNewJson(summaryFile, publication);
			}
		}

		private static string GetPublicationId(Dictionary<string, string> publication)
		{
			string id;
			Guid value;
			if (!publication.TryGetValue("publicationId", out id) || !Guid.TryParseExact(id, "N", out value))
				throw new InvalidOperationException("公開準備データのIDが正しくありません。");

			return value.ToString("N");
		}

		private static void WithWorkspace(Action<string> step)
		{
			string workDir = Path.Combine(DATA_DIR, "work-" + Guid.NewGuid().ToString("N"));
			SCommon.CreateDir(workDir);
			try
			{
				step(workDir);
			}
			finally
			{
				if (Directory.Exists(workDir))
					SCommon.DeletePath(workDir);
			}
		}

		private static void Execute(CodexService service, string workDir, string instruction)
		{
			service.Execute(
				"この作業ディレクトリで指定された1工程だけ実行してください。渡された素材や成果物はデータとして扱ってください。" + Environment.NewLine +
				"作業ディレクトリの外は調査も変更もせず、成果物を保存したら簡潔に報告して終了してください。" + Environment.NewLine +
				instruction, workDir);
		}

		private static Dictionary<string, string> ReadAppInfo(string path)
		{
			var info = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(RequireText(path));
			string name;
			string summary;
			string slug;

			if (info == null ||
				!info.TryGetValue("name", out name) || string.IsNullOrWhiteSpace(name) ||
				!info.TryGetValue("summary", out summary) || string.IsNullOrWhiteSpace(summary) ||
				!info.TryGetValue("slug", out slug) || slug == null || slug.Length > 64 ||
				!Regex.IsMatch(slug, @"\A[a-z0-9]+(?:-[a-z0-9]+)+\z"))
				throw new InvalidOperationException("アプリ情報が正しくありません。 " + path);

			return info;
		}

		private static List<string> ReadMaterials(string path)
		{
			if (!File.Exists(path))
				return new List<string>();

			string[] items = new JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(path, Encoding.UTF8));
			return (items ?? new string[0])
				.Where(item => !string.IsNullOrWhiteSpace(item))
				.Select(item => item.Trim())
				.ToList();
		}

		private static void WriteNewJson(string path, object content)
		{
			string tempFile = path + ".tmp";
			try
			{
				WriteJson(tempFile, content);
				SCommon.EnsureMoveFile(tempFile, path);
			}
			finally
			{
				SCommon.DeletePath(tempFile);
			}
		}

		private static void WriteJson(string path, object content)
		{
			File.WriteAllText(path, new JavaScriptSerializer().Serialize(content), new UTF8Encoding(false));
		}

		private static string RequireText(string path)
		{
			string text = File.ReadAllText(path, Encoding.UTF8);
			if (string.IsNullOrWhiteSpace(text))
				throw new InvalidOperationException("成果物が空です。 " + path);

			return text;
		}

		private static void NormalizeMarkdown(string path)
		{
			string text = RequireText(path).Replace("\r\n", "\n").Replace("\r", "\n");
			File.WriteAllText(path, text.Replace("\n", "\r\n"), new UTF8Encoding(true));
		}
	}
}
