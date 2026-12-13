using HLTStudio.Commons;
using HLTStudio.Modules;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace HLTStudio.Operations
{
	public partial class Operation_TidelightWriter
	{
		public const string DATA_DIR = @"D:\CodexBatchCLO_TidelightWriter\Data";
		public const string TIDELIGHT_REPO_DIR = @"D:\Dev\Tidelight4_Codex";

		private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
		private readonly string DataDir;
		private readonly string RepoDir;
		private readonly string ActiveDir;
		private string StageDir => Path.Combine(this.ActiveDir, "staged");

		public Operation_TidelightWriter() : this(DATA_DIR, TIDELIGHT_REPO_DIR)
		{
		}

		internal Operation_TidelightWriter(string dataDir, string repoDir)
		{
			this.DataDir = Path.GetFullPath(dataDir);
			this.RepoDir = Path.GetFullPath(repoDir);
			this.ActiveDir = Path.Combine(this.DataDir, "active");
		}

		public void Run(CodexService service)
		{
			this.Run(service.Execute);
		}

		internal void Run(Action<string, string> execute)
		{
			ThrowIfStopped();
			if (!Directory.Exists(this.RepoDir))
				throw new DirectoryNotFoundException(this.RepoDir);

			Directory.CreateDirectory(this.DataDir);
			using (File.Open(Path.Combine(this.DataDir, "writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
			{
				string root = this.RunGit("rev-parse --show-toplevel", 60).Trim();
				if (!string.Equals(Path.GetFullPath(root), this.RepoDir, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("作品リポジトリのルートが一致しません。 " + root);
				if (this.RunGit("symbolic-ref --short HEAD", 60).Trim() != "main")
					throw new InvalidOperationException("作品リポジトリの main ブランチを開いてください。");

				bool migration;
				if (this.Resume(execute, out migration) && !migration)
					return;

				Story story = new Story(this.RepoDir);
				Job job = CreateMigration(story);
				if (job != null)
				{
					this.StartJob(job);
					this.Resume(execute, out migration);
					story = new Story(this.RepoDir);
				}

				job = CreateStoryJob(story, new Random());
				this.StartJob(job);
				this.Resume(execute, out migration);
			}
		}

		private void StartJob(Job job)
		{
			Directory.CreateDirectory(this.ActiveDir);
			WriteJson(this.Active("job.json"), job);
			Log(job.Migration ? "初回移行を開始" : job.Target + " の執筆を開始");
		}

		private bool Resume(Action<string, string> execute, out bool migration)
		{
			migration = false;
			if (!Directory.Exists(this.ActiveDir))
				return false;

			// 反映開始後は job.json に依存せず、検証済みの反映計画から再開する。
			string publicationFile = this.Active("publication.json");
			if (File.Exists(publicationFile))
			{
				Publication publication = ReadJson<Publication>(publicationFile);
				migration = publication.Migration;
				this.Publish(publication);
				return true;
			}

			Job job;
			Progress progress;
			try
			{
				job = ReadJson<Job>(this.Active("job.json"));
				ValidateJob(job);
				progress = File.Exists(this.Active("progress.json"))
					? ReadJson<Progress>(this.Active("progress.json")) : new Progress();
				if (progress.Images == null || progress.Images.Values.Any(image => image == null ||
					image.Attempts < 0 || image.Attempts > 1 + RetryInstructions.Length))
					throw new InvalidDataException("画像の進捗値が不正です。");
				this.CheckSnapshot();
				this.CheckCompletedDrafts(job, progress);
			}
			catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is InvalidOperationException)
			{
				Log("作業データを退避: " + ex.Message);
				this.Archive("incomplete");
				return false;
			}

			migration = job.Migration;
			this.PrepareSnapshot();
			if (job.Migration)
				this.ApplyDraft(execute, job, progress, new Asset[0]);
			else
			{
				this.RunTextStage(execute, job, progress, 1, "candidates.md", this.CandidatePrompt(job));
				this.RunTextStage(execute, job, progress, 2, "plot.md", this.PlotPrompt(job));
				this.RunTextStage(execute, job, progress, 3, "manuscript.md", this.ManuscriptPrompt(job));

				Asset[] assets = this.ReadAssets();
				if (assets.Length != 0 && this.UsesImageSources)
					RunCommand("py.exe", "-3 -X utf8 -c \"from PIL import Image\"", this.StageDir, 30);
				this.GenerateImages(execute, job, progress, assets);
				this.ApplyDraft(execute, job, progress, assets);
			}
			return true;
		}

		private void RunTextStage(Action<string, string> execute, Job job, Progress progress, int stage, string file, string prompt)
		{
			if (progress.DraftStage >= stage)
				return;

			bool complete = HasText(this.Active(file)) && (stage != 3 || File.Exists(this.Active("assets.json")));
			if (!complete)
				this.Execute(execute, job, prompt);

			RequireText(this.Active(file));
			if (stage == 3)
			{
				try
				{
					this.ReadAssets();
				}
				catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is InvalidOperationException)
				{
					// 成功マーカーのない破損ファイルは退避し、次の Run でこの工程から再開する。
					MoveAside(this.Active("assets.json"));
					throw new InvalidDataException("素材リストを読めません。", ex);
				}
			}
			progress.DraftStage = stage;
			this.SaveProgress(progress);
		}

		private void CheckCompletedDrafts(Job job, Progress progress)
		{
			if (job.Migration)
				return;
			if (progress.DraftStage < 0 || 3 < progress.DraftStage)
				throw new InvalidDataException("執筆の進捗値が不正です。");

			string[] files = { "candidates.md", "plot.md", "manuscript.md" };
			foreach (string file in files.Take(progress.DraftStage))
				RequireText(this.Active(file));

			if (progress.DraftStage == 3)
				this.ReadAssets();
		}

		private void GenerateImages(Action<string, string> execute, Job job, Progress progress, Asset[] assets)
		{
			bool usesImageSources = this.UsesImageSources;
			foreach (Asset asset in assets)
			{
				string file = this.ImageFile(asset);
				Directory.CreateDirectory(Path.GetDirectoryName(file));
				if (!progress.Images.TryGetValue(asset.Destination, out ImageProgress image))
				{
					image = new ImageProgress();
					progress.Images.Add(asset.Destination, image);
				}

				if (ValidImage(file, asset, usesImageSources))
				{
					if (image.Status != "placeholder")
						image.Status = "ready";
					this.SaveProgress(progress);
					continue;
				}

				image.Status = "unavailable";
				int attempts = asset.Kind == "portrait" ? 1 + RetryInstructions.Length : 1;
				while (image.Attempts < attempts)
				{
					ThrowIfStopped();
					MoveAside(file);
					image.Attempts++;
					image.Status = "started";
					this.SaveProgress(progress);
					try
					{
						this.Execute(execute, job, this.ImagePrompt(asset, image));
						image.Error = "画像が保存されなかったか、形式・寸法・透過が規格外でした。";
					}
					catch (ProcessTerminationRequested)
					{
						// Execute の停止判定は、画像生成のセッションを起動する前に行われる。
						image.Attempts--;
						this.SaveProgress(progress);
						throw;
					}
					catch (Exception ex)
					{
						image.Error = ex.Message;
					}

					image.Status = ValidImage(file, asset, usesImageSources) ? "ready" : "unavailable";
					Log($"画像 {asset.Id} ({image.Attempts}/{attempts}) {image.Status}" +
						(image.Status == "ready" ? "" : " " + image.Error));
					this.SaveProgress(progress);
					if (image.Status == "ready")
						break;
				}

				if (image.Status != "ready" && asset.Kind == "portrait")
				{
					image.Status = "placeholder";
					this.SaveProgress(progress);
					CreatePlaceholder(file, asset);
					Log("仮立ち絵を作成 " + asset.Destination);
				}
			}
		}

		private static void CreatePlaceholder(string file, Asset asset)
		{
			int width = asset.Width == 0 ? 576 : asset.Width;
			using (var bitmap = new Bitmap(width, asset.Height, PixelFormat.Format32bppArgb))
			using (Graphics graphics = Graphics.FromImage(bitmap))
			using (var bytes = new MemoryStream())
			{
				graphics.Clear(Color.Transparent);
				int margin = Math.Min(width / 16, 36);
				graphics.FillRectangle(Brushes.MediumPurple, margin, 36, width - 2 * margin, asset.Height - 72);
				bitmap.Save(bytes, ImageFormat.Png);
				AtomicWrite(file, bytes.ToArray(), file + ".tmp");
			}
		}

		private void RecordPlaceholders(Asset[] assets, Progress progress)
		{
			string notesFile = RepoFile(this.StageDir, "docs/story/assets.md");
			string notes = File.ReadAllText(notesFile, Utf8);
			var entries = assets.Where(asset => progress.Images[asset.Destination].Status == "placeholder" &&
				File.Exists(RepoFile(this.StageDir, asset.Destination)) &&
				!notes.Split('\n').Any(line => line.Contains(asset.Destination) && line.Contains("仮立ち絵")))
				.Select(asset => "- 仮立ち絵（要差し替え） " + asset.Destination + " / " + asset.CharacterId).ToArray();
			if (entries.Length == 0)
				return;

			var encoding = new UTF8Encoding(true);
			string updated = notes.TrimEnd() + "\r\n\r\n" + string.Join("\r\n", entries) + "\r\n";
			updated = Regex.Replace(updated, @"\r?\n", "\r\n");
			AtomicWrite(notesFile, encoding.GetPreamble().Concat(encoding.GetBytes(updated)).ToArray(),
				this.Active("assets-notes.tmp"));
		}

		private void ApplyDraft(Action<string, string> execute, Job job, Progress progress, Asset[] assets)
		{
			string resultFile = this.Active("integration-ready.txt");
			string errorFile = this.Active("integration-error.txt");
			try
			{
				Dictionary<string, string> baseline = ReadJson<Dictionary<string, string>>(this.Active("baseline.json"));
				Dictionary<string, string> approvedImages = this.PrepareImages(assets, progress, baseline);
				if (!HasText(resultFile) || File.Exists(errorFile))
				{
					if (File.Exists(resultFile))
						File.Delete(resultFile);
					this.Execute(execute, job, job.Migration ? this.MigrationPrompt(job) : this.IntegrationPrompt(assets, progress));
					RequireText(resultFile);
				}

				this.ValidateChanges(job, assets, progress);
				if (!job.Migration && assets.Length != 0)
					this.RecordPlaceholders(assets, progress);
				List<Change> changes = this.CollectChanges(job, baseline, approvedImages);
				if (File.Exists(Path.Combine(this.StageDir, "tools", "validate.mjs")))
					RunCommand("node.exe", "tools/validate.mjs", this.StageDir, 60);
				else
					Log("tools/validate.mjs がないため C# 側の構造検証のみ実行");
				var publication = new Publication
				{
					Id = job.Id,
					Migration = job.Migration,
					Message = job.Migration ? "Migrate story endings to choices" : "Add story part " + job.Target,
					Changes = changes.ToArray(),
				};
				WriteJson(this.Active("publication.json"), publication);
			}
			catch (Exception ex) when (!(ex is ProcessTerminationRequested))
			{
				AtomicWrite(errorFile, Utf8.GetBytes(ex.Message), errorFile + ".tmp");
				Log("作品への反映を次回に持ち越します。 " + ex.Message);
				throw;
			}
			this.Publish(ReadJson<Publication>(this.Active("publication.json")));
		}

		private void Publish(Publication publication)
		{
			if (!Guid.TryParseExact(publication.Id, "N", out _) || publication.Changes == null ||
				publication.Changes.Length == 0 ||
				(publication.Migration ? publication.Changes.First() : publication.Changes.Last()).Path != ManifestPath ||
				!Regex.IsMatch(publication.Message ?? "", @"\A(?:Migrate story endings to choices|Add story part [a-z][a-z0-9_]*)\z"))
				throw new InvalidDataException("反映計画の形式が不正です。");

			// 反映計画の全ファイルを確認してから、計画に記録した順序で配置する。
			foreach (Change change in publication.Changes)
				this.GetPublicationContent(change);
			foreach (Change change in publication.Changes)
			{
				ThrowIfStopped();
				byte[] content = this.GetPublicationContent(change);
				if (content != null)
				{
					string target = RepoFile(this.RepoDir, change.Path);
					AtomicWrite(target, content, target + "." + publication.Id + ".tmp");
				}
			}

			OperationUtility.CommitFiles(this.RepoDir, publication.Message, Log, publication.Changes.Select(change => change.Path).ToArray());
			string archived = this.Archive(publication.Id);
			try
			{
				Directory.Delete(Path.Combine(archived, "staged"), true);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Log("作業コピーの削除に失敗 " + ex.Message);
			}
		}

		private byte[] GetPublicationContent(Change change)
		{
			string staged = RepoFile(this.StageDir, change.Path);
			byte[] content = File.Exists(staged) ? File.ReadAllBytes(staged) : null;
			if (content == null || HashBytes(content, 0) != change.After)
				throw new IOException("作業コピーの反映予定ファイルが変わりました。 " + change.Path);

			string target = RepoFile(this.RepoDir, change.Path);
			string before = change.Before;
			string after = change.After;
			string actual;
			if ((change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
				change.Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)) && File.Exists(target))
			{
				byte[] current = File.ReadAllBytes(target);
				actual = HashBytes(current, 0);
				byte[] bom = Encoding.UTF8.GetPreamble();
				if (current.Take(bom.Length).SequenceEqual(bom))
				{
					// 本文が基準と一致する BOM の追加は受け入れ、反映後にも BOM を残す。
					if (HashBytes(current, bom.Length) == before)
						before = actual;
					if (!content.Take(bom.Length).SequenceEqual(bom))
					{
						content = bom.Concat(content).ToArray();
						after = HashBytes(content, 0);
					}
				}
			}
			else
				actual = HashFile(target);

			if (actual == after)
				return null;
			if (actual == before)
				return content;
			throw new IOException("反映先のファイルが作業中に変わりました。 " + change.Path);
		}

		private static string HashBytes(byte[] bytes, int offset)
		{
			using (var hash = System.Security.Cryptography.SHA256.Create())
				return Convert.ToBase64String(hash.ComputeHash(bytes, offset, bytes.Length - offset));
		}

		private void Execute(Action<string, string> execute, Job job, string prompt)
		{
			ThrowIfStopped();
			execute(this.CommonPrompt(job) + Environment.NewLine + prompt, this.ActiveDir);
		}

		private string Active(string file) => Path.Combine(this.ActiveDir, file);
		private string ImageFile(Asset asset) =>
			this.Active(this.UsesImageSources ? ImageSourcePath(asset) : "images/" + asset.Destination.Substring(ImagesPath.Length));
		private void SaveProgress(Progress progress) => WriteJson(this.Active("progress.json"), progress);

		private string Archive(string id)
		{
			string history = Path.Combine(this.DataDir, "history");
			Directory.CreateDirectory(history);
			string target = Path.Combine(history, id);
			if (Directory.Exists(target) || id == "incomplete")
				target += "-" + Guid.NewGuid().ToString("N");
			Directory.Move(this.ActiveDir, target);
			Log("作業記録 " + target);
			return target;
		}

		private static void MoveAside(string file)
		{
			if (File.Exists(file))
				File.Move(file, file + ".invalid-" + Guid.NewGuid().ToString("N"));
		}

		private static string RunCommand(string executable, string arguments, string directory, int timeoutSeconds) =>
			OperationUtility.RunCommand(executable, arguments, directory, timeoutSeconds, Log);

		private static void ThrowIfStopped()
		{
			if (Common.EvStop.WaitOne(0))
				throw new ProcessTerminationRequested("プロセス終了イベントを受信しました。");
		}

		private static void Log(string message) => ProcMain.WriteLog("Tidelight 執筆: " + message);

		private static JavaScriptSerializer Serializer() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
		private static bool HasText(string file) => File.Exists(file) && !string.IsNullOrWhiteSpace(File.ReadAllText(file, Utf8));

		private static void RequireText(string file)
		{
			if (!HasText(file))
				throw new InvalidDataException("成果物がありません。 " + file);
		}

		private static T ReadJson<T>(string file) where T : class
		{
			return Serializer().Deserialize<T>(File.ReadAllText(file, Utf8)) ??
				throw new InvalidDataException("JSON の内容がありません。 " + file);
		}

		private static void WriteJson(string file, object value)
		{
			AtomicWrite(file, Utf8.GetBytes(Serializer().Serialize(value) + "\r\n"), file + ".tmp");
		}

		private static void AtomicWrite(string file, byte[] bytes, string temporary)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
			{
				stream.Write(bytes, 0, bytes.Length);
				stream.Flush(true);
			}
			if (File.Exists(file))
				File.Replace(temporary, file, null);
			else
				File.Move(temporary, file);
		}

		private sealed class Progress
		{
			public int DraftStage { get; set; }
			public Dictionary<string, ImageProgress> Images { get; set; } = new Dictionary<string, ImageProgress>();
		}

		private sealed class ImageProgress
		{
			public int Attempts { get; set; }
			public string Status { get; set; }
			public string Error { get; set; }
		}

		private sealed class Publication
		{
			public string Id { get; set; }
			public bool Migration { get; set; }
			public string Message { get; set; }
			public Change[] Changes { get; set; }
		}

		private sealed class Change
		{
			public string Path { get; set; }
			public string Before { get; set; }
			public string After { get; set; }
		}
	}
}
