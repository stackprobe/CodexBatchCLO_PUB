using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace HLTStudio.Operations
{
	public partial class Operation_TidelightWriter
	{
		private void CheckSnapshot()
		{
			string file = this.Active("baseline.json");
			if (!File.Exists(file))
				return;

			var baseline = ReadJson<Dictionary<string, string>>(file);
			if (!baseline.TryGetValue(ManifestPath, out string manifestHash) || string.IsNullOrWhiteSpace(manifestHash) ||
				!File.Exists(RepoFile(this.StageDir, ManifestPath)))
				throw new InvalidDataException("作業コピーまたは基準ファイルを読み込めません。 " + file);
		}

		private void PrepareSnapshot()
		{
			string baseline = this.Active("baseline.json");
			if (File.Exists(baseline))
				return;

			Directory.CreateDirectory(this.StageDir);
			var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string path in this.RunGit("ls-files -z --cached --others --exclude-standard", 60)
				.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				ThrowIfStopped();
				string source = RepoFile(this.RepoDir, path);
				if (!File.Exists(source))
					continue;
				string target = RepoFile(this.StageDir, path);
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Copy(source, target, true);
				files.Add(path, HashFile(target));
			}
			WriteJson(baseline, files);
		}

		private const string ImageSourcesPath = "assets-source/images/";
		private const string ImageExporter = "tools/export-images.py";

		private bool UsesImageSources => File.Exists(RepoFile(this.RepoDir, ImageExporter));
		private static string ImageSourcePath(Asset asset) =>
			ImageSourcesPath + Path.ChangeExtension(asset.Destination.Substring(ImagesPath.Length), ".png");

		private Dictionary<string, string> PrepareImages(Asset[] assets, Progress progress, Dictionary<string, string> baseline)
		{
			var approved = new Dictionary<string, string>(StringComparer.Ordinal);
			var available = assets.Where(asset => progress.Images[asset.Destination].Status == "ready" ||
				progress.Images[asset.Destination].Status == "placeholder").ToArray();
			if (!this.UsesImageSources)
				return available.ToDictionary(asset => asset.Destination, asset => HashFile(this.ImageFile(asset)));
			if (available.Length == 0)
				return approved;

			if (!baseline.TryGetValue(ImageExporter, out string exporterHash) ||
				HashFile(RepoFile(this.StageDir, ImageExporter)) != exporterHash)
				throw new InvalidDataException("画像出力スクリプトが作業中に変更されました。");

			foreach (Asset asset in available)
			{
				string path = ImageSourcePath(asset);
				string target = RepoFile(this.StageDir, path);
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Copy(this.ImageFile(asset), target, true);
				approved.Add(path, HashFile(target));
			}

			RunCommand("py.exe", "-3 -X utf8 tools/export-images.py", this.StageDir, 120);
			foreach (Asset asset in available)
			{
				string image = RepoFile(this.StageDir, asset.Destination);
				if (!ValidImage(image, asset, false))
					throw new InvalidDataException("規格に合う実行用画像を出力できませんでした。 " + asset.Destination);
				approved.Add(asset.Destination, HashFile(image));
			}
			return approved;
		}

		private List<Change> CollectChanges(Job job, Dictionary<string, string> original, Dictionary<string, string> approvedImages)
		{
			// Git のパスと Windows の実ファイルの比較では大文字・小文字を区別しない。
			var baseline = new Dictionary<string, string>(original, StringComparer.OrdinalIgnoreCase);
			foreach (string path in baseline.Keys)
				if (!File.Exists(RepoFile(this.StageDir, path)))
					throw new InvalidDataException("作業コピー内の既存ファイルが削除されました。 " + path);

			var changes = new List<Change>();
			var stagedStory = new Story(this.StageDir);
			string[] partFiles = job.Migration ? job.Migrations.Select(item => stagedStory.PartFile(item.Part)).ToArray()
				: new[] { stagedStory.PartFile(job.Target) };

			if (this.UsesImageSources && approvedImages.Any(image =>
				image.Value == null || HashFile(RepoFile(this.StageDir, image.Key)) != image.Value))
				throw new InvalidDataException("生成した画像が作業コピーから移動または変更されました。");

			foreach (string path in EnumerateStageFiles(this.StageDir))
			{
				baseline.TryGetValue(path, out string before);
				string after = HashFile(RepoFile(this.StageDir, path));
				if (before == after)
					continue;

				if (path.StartsWith(ImagesPath, StringComparison.Ordinal) || path.StartsWith(ImageSourcesPath, StringComparison.Ordinal))
				{
					if (before != null || !approvedImages.TryGetValue(path, out string expected) || expected != after)
						throw new InvalidDataException("未承認、変更済み、または生成記録のない画像です。 " + path);
				}
				else if (!IsStoryChange(path, partFiles, stagedStory.Characters, job.Migration))
					throw new InvalidDataException("対象外のファイルが変更されました。 " + path);

				changes.Add(new Change { Path = path, Before = before, After = after });
			}

			if (!changes.Any(change => change.Path == PartsNotesPath) || !changes.Any(change => change.Path == ManifestPath))
				throw new InvalidDataException("マニフェストとパート一覧の更新が必要です。");

			// 初回移行では公開パートの登録を変えず、先に planned の行き先を登録する。
			// 通常回では実体と画像を揃えた後で、最後に published へ切り替える。
			return changes.OrderBy(change => change.Path == ManifestPath ? (job.Migration ? 0 : 3) :
				change.Path.StartsWith(ImagesPath, StringComparison.Ordinal) ? 1 : 2).ToList();
		}

		private static bool IsStoryChange(string path, string[] partFiles, string[] characters, bool migration)
		{
			if (path == ManifestPath || path == PartsNotesPath || partFiles.Contains(path))
				return true;
			if (migration)
				return false;
			if (path == BackgroundsPath || characters.Any(id => path == CharactersPath + id + ".js"))
				return true;
			return Regex.IsMatch(path, @"\Adocs/story/(?:[a-z][a-z0-9-]*\.md|characters/[a-z][a-z0-9_]*\.md|README\.md)\z");
		}

		private static IEnumerable<string> EnumerateStageFiles(string root)
		{
			var directories = new Stack<string>();
			directories.Push(root);
			while (directories.Count != 0)
			{
				foreach (string file in Directory.EnumerateFileSystemEntries(directories.Pop()))
				{
					FileAttributes attributes = File.GetAttributes(file);
					if ((attributes & FileAttributes.ReparsePoint) != 0)
						throw new InvalidDataException("作業コピーにリンクを作成できません。 " + file);
					if ((attributes & FileAttributes.Directory) != 0)
						directories.Push(file);
					else
						yield return file.Substring(root.Length + 1).Replace('\\', '/');
				}
			}
		}

		private static string RepoFile(string root, string path)
		{
			if (string.IsNullOrWhiteSpace(path) || path.Contains("\\") ||
				path.Split('/').Any(part => part.Length == 0 || part == "." || part == ".." ||
					part.EndsWith(".") || part.EndsWith(" ") || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
					part.Equals(".git", StringComparison.OrdinalIgnoreCase)))
				throw new InvalidDataException("リポジトリ相対パスが不正です。 " + path);

			string full = root;
			foreach (string part in path.Split('/'))
			{
				full = Path.Combine(full, part);
				if ((File.Exists(full) || Directory.Exists(full)) &&
					(File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
					throw new InvalidDataException("リンクを経由するパスは使えません。 " + path);
			}
			return full;
		}

		private string RunGit(string arguments, int timeoutSeconds) =>
			RunCommand("git.exe", arguments, this.RepoDir, timeoutSeconds);
	}
}
