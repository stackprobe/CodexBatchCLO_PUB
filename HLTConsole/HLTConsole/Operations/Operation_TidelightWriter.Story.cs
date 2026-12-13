using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HLTStudio.Operations
{
	public partial class Operation_TidelightWriter
	{
		private const string ManifestPath = "DocRoot/data/manifest.js";
		private const string PartsNotesPath = "docs/story/parts.md";
		private const string PartsPath = "DocRoot/data/parts/";
		private const string CharactersPath = "DocRoot/data/characters/";
		private const string CharacterNotesPath = "docs/story/characters/";
		private const string BackgroundsPath = "DocRoot/data/backgrounds.js";
		private const string ImagesPath = "DocRoot/images/";
		private const int NewCharacterPercent = 15;

		private static readonly string[] Words = (
			"硝子 余白 地鳴り ほどく まぶしい ためらい 渡り鳥 螺旋 約束 泡 夕立 扉 恥じらい " +
			"眠る 遠い 地図 指紋 靴紐 沈黙 返す 苔 まねく 懐かしい 境界 忍耐 真鍮 " +
			"歪む 寝言 木漏れ日 さざ波 無邪気 旅支度 安堵 くぼみ 編む 種子 手数料 " +
			"凍る すばやい 後悔 渇き 水鏡 梯子 くすぐる 寛容 曇り 余熱 祭り 封筒 " +
			"欠ける 遺失物 あくび 潔い 視線 雨樋 軋む ぬかるみ 方角 ため息 潮目 " +
			"焦り 逆さま 持ち上げる 便箋 瞬き 天秤 ほろ苦い 温度 なだめる 影絵 " +
			"眠気 星屑 すすぐ 歯車 ひそか 早合点 筆跡 綿毛 取り違える 息吹 " +
			"嫉妬 這う 微かな 年輪 舟歌 跳ねる 自由 雪解け 残響 膝掛け 見送る"
		).Split(' ');

		private static readonly KeyValuePair<string, int>[] Directions =
		{
			new KeyValuePair<string, int>("日常的な出来事", 15),
			new KeyValuePair<string, int>("新たな事件・問題", 15),
			new KeyValuePair<string, int>("既存キャラクタの掘り下げ", 15),
			new KeyValuePair<string, int>("人間関係の変化", 15),
			new KeyValuePair<string, int>("冒険・探索", 10),
			new KeyValuePair<string, int>("過去の伏線の回収", 10),
			new KeyValuePair<string, int>("コメディ", 10),
			new KeyValuePair<string, int>("世界観の掘り下げ", 5),
			new KeyValuePair<string, int>("意外な展開", 5),
		};

		private static Job CreateMigration(Story story)
		{
			string[] endings = story.ReachableParts()
				.Where(part => part.LastStep != null && Field(part.LastStep, "type") == "end")
				.Select(part => part.Id)
				.OrderBy(id => id, StringComparer.Ordinal)
				.ToArray();
			if (endings.Length == 0)
				return null;

			string[] destinations = story.AllocateIds(endings.Length * 2);
			return new Job
			{
				Id = Guid.NewGuid().ToString("N"),
				StartedAt = DateTimeOffset.UtcNow.ToString("O"),
				Migration = true,
				Migrations = endings.Select((id, index) => new Migration
				{
					Part = id,
					Next = destinations.Skip(index * 2).Take(2).ToArray(),
				}).ToArray(),
			};
		}

		private static Job CreateStoryJob(Story story, Random random)
		{
			var reachable = story.ReachableParts().ToArray();
			var incoming = reachable.ToDictionary(part => part.Id, part => part.Link, StringComparer.Ordinal);
			string[] planned = reachable.Where(part => part.LastStep == null).Select(part => part.Id).ToArray();
			if (planned.Length == 0)
				throw new InvalidOperationException("開始パートから到達できる planned パートがありません。");
			string target = planned[random.Next(planned.Length)];

			var route = new List<RouteLink>();
			for (RouteLink link = incoming[target]; link != null; link = incoming[link.Part])
				route.Add(link);
			route.Reverse();

			var words = Words.ToList();
			var selected = new string[4];
			for (int i = 0; i < selected.Length; i++)
			{
				int index = random.Next(words.Count);
				selected[i] = words[index];
				words.RemoveAt(index);
			}

			int draw = random.Next(Directions.Sum(direction => direction.Value));
			string directionName = Directions.First(direction => (draw -= direction.Value) < 0).Key;
			return new Job
			{
				Id = Guid.NewGuid().ToString("N"),
				StartedAt = DateTimeOffset.UtcNow.ToString("O"),
				Target = target,
				Route = route.ToArray(),
				ParentChoice = route.Last(),
				Words = selected,
				Direction = directionName,
				AllowNewCharacter = random.Next(100) < NewCharacterPercent,
				Next = story.AllocateIds(2),
			};
		}

		private static void ValidateJob(Job job)
		{
			if (!Guid.TryParseExact(job.Id, "N", out _) || string.IsNullOrWhiteSpace(job.StartedAt))
				throw new InvalidDataException("job.json の識別子が不正です。");
			if (job.Migration)
			{
				if (job.Migrations == null || job.Migrations.Length == 0 ||
					job.Migrations.Any(item => !IsId(item.Part) || !TwoIds(item.Next)) ||
					job.Migrations.SelectMany(item => item.Next).Distinct().Count() != job.Migrations.Length * 2)
					throw new InvalidDataException("移行対象が不正です。");
			}
			else if (!IsId(job.Target) || !TwoIds(job.Next) || job.Route == null || job.Route.Length == 0 ||
				job.ParentChoice == null || job.ParentChoice.Next != job.Target ||
				job.Words == null || job.Words.Length != 4 || job.Words.Distinct().Count() != 4 ||
				!Directions.Any(direction => direction.Key == job.Direction))
				throw new InvalidDataException("執筆対象が不正です。");
		}

		private static bool TwoIds(string[] ids) => ids != null && ids.Length == 2 && ids.All(IsId) && ids[0] != ids[1];

		private Asset[] ReadAssets()
		{
			Asset[] assets = ReadJson<Asset[]>(this.Active("assets.json"));
			var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			bool usesImageSources = this.UsesImageSources;
			foreach (Asset asset in assets)
			{
				if (asset == null || !IsId(asset.Id) || string.IsNullOrWhiteSpace(asset.Use) ||
					string.IsNullOrWhiteSpace(asset.Prompt) || asset.References == null ||
					!Regex.IsMatch(asset.Destination ?? "", @"\ADocRoot/images/[a-zA-Z0-9_-]+\.(?:jpg|jpeg|png)\z") ||
					!files.Add(asset.Destination))
					throw new InvalidDataException("素材の ID・出力先・用途・プロンプトを確認してください。");

				bool background = asset.Kind == "background" && asset.Width == 800 && asset.Height == 1422 &&
					Regex.IsMatch(asset.Destination, @"\.jpe?g\z");
				bool portrait = (asset.Kind == "portrait" || asset.Kind == "expression") &&
					asset.Destination.EndsWith(".png", StringComparison.Ordinal) && asset.Height == 1024 &&
					asset.Width >= 0 && IsId(asset.CharacterId) && !string.IsNullOrWhiteSpace(asset.Character);
				if (usesImageSources)
				{
					string source = ImageSourcePath(asset);
					if ((background && !asset.Destination.EndsWith(".jpg", StringComparison.Ordinal)) ||
						!sources.Add(source) || File.Exists(RepoFile(this.RepoDir, source)))
						throw new InvalidDataException("編集用 PNG の保存先または実行用画像の拡張子が不正です。 " + asset.Destination);
				}
				if (!background && !portrait)
					throw new InvalidDataException("素材の種類または寸法が不正です。 " + asset.Id);
				if (File.Exists(RepoFile(this.RepoDir, asset.Destination)))
					throw new InvalidDataException("既存画像への上書きはできません。 " + asset.Destination);
			}
			return assets;
		}

		private static bool ValidImage(string file, Asset asset, bool sourcePng)
		{
			if (!File.Exists(file))
				return false;
			try
			{
				using (var image = Image.FromFile(file))
				{
					if ((asset.Width != 0 && image.Width != asset.Width) || image.Height != asset.Height)
						return false;
					if (sourcePng)
					{
						if (!image.RawFormat.Equals(ImageFormat.Png))
							return false;
						using (var bitmap = new Bitmap(image))
						{
							// 画像出力ツールは透明画素の有無で PNG と JPEG を選ぶ。
							for (int y = 0; y < bitmap.Height; y++)
								for (int x = 0; x < bitmap.Width; x++)
									if (bitmap.GetPixel(x, y).A < 255)
										return asset.Kind != "background";
						}
						return asset.Kind == "background";
					}
					if (asset.Kind == "background")
						return image.RawFormat.Equals(ImageFormat.Jpeg);
					return image.RawFormat.Equals(ImageFormat.Png) &&
						(((ImageFlags)image.Flags & (ImageFlags.HasAlpha | ImageFlags.HasTranslucent)) != 0 ||
							Image.IsAlphaPixelFormat(image.PixelFormat) ||
							image.Palette.Entries.Any(color => color.A < 255));
				}
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is OutOfMemoryException ||
				ex is System.Runtime.InteropServices.ExternalException)
			{
				return false;
			}
		}

		private void ValidateChanges(Job job, Asset[] assets, Progress progress)
		{
			Story before = new Story(this.RepoDir);
			Story after = new Story(this.StageDir);
			string[] newIds = job.Migration ? job.Migrations.SelectMany(item => item.Next).ToArray() : job.Next;
			if (before.Start != after.Start || after.Parts.Count != before.Parts.Count + newIds.Length)
				throw new InvalidDataException("マニフェストの開始パートまたは追加パート数が不正です。");
			foreach (var item in before.Parts)
			{
				if (!after.Parts.ContainsKey(item.Key) ||
					((job.Migration || item.Key != job.Target) && !Equivalent(item.Value, after.Parts[item.Key])))
					throw new InvalidDataException("既存のパート登録が変更されました。 " + item.Key);
			}
			foreach (string id in newIds)
			{
				if (before.Parts.ContainsKey(id) || after.Status(id) != "planned" ||
					AsMap(after.Parts[id]).ContainsKey("file") || File.Exists(RepoFile(this.StageDir, PartsPath + id + ".js")))
					throw new InvalidDataException("未執筆の行き先が不正です。 " + id);
			}

			string[] addedCharacters = after.Characters.Except(before.Characters).ToArray();
			if (before.Characters.Except(after.Characters).Any() || after.Characters.Distinct().Count() != after.Characters.Length ||
				addedCharacters.Length > (job.AllowNewCharacter ? 1 : 0))
				throw new InvalidDataException("人物追加の許可条件に違反しています。");
			foreach (string id in addedCharacters)
			{
				var character = ReadScenario(RepoFile(this.StageDir, CharactersPath + id + ".js"));
				var visual = AsMap(character["visual"]);
				string normal = Field(AsMap(visual["expressions"]), "normal");
				if (!assets.Any(asset => asset.Kind == "portrait" && asset.CharacterId == id &&
					asset.Destination == "DocRoot/" + normal &&
					(progress.Images[asset.Destination].Status == "ready" || progress.Images[asset.Destination].Status == "placeholder")))
					throw new InvalidDataException("新規人物には専用の立ち絵が必要です。 " + id);
				RequireText(RepoFile(this.StageDir, CharacterNotesPath + id + ".md"));
			}
			this.ValidateCatalogAdditions(after, addedCharacters);

			if (job.Migration)
			{
				foreach (Migration item in job.Migrations)
				{
					var original = before.Part(item.Part);
					var migrated = after.Part(item.Part);
					var steps = before.Steps(item.Part);
					var newSteps = after.Steps(item.Part);
					if (newSteps.Length != steps.Length + 1 ||
						!Equivalent(WithoutKey(original, "steps"), WithoutKey(migrated, "steps")) ||
						!steps.Take(steps.Length - 1).Zip(newSteps, Equivalent).All(equal => equal))
						throw new InvalidDataException("既存の本文または演出が変更されました。 " + item.Part);
					var oldEnd = steps.Last();
					var narration = newSteps[newSteps.Length - 2];
					if (Field(narration, "id") != Field(oldEnd, "id") || Field(narration, "type") != "dialogue" ||
						!narration.ContainsKey("speaker") || narration["speaker"] != null ||
						Field(narration, "text") != Field(oldEnd, "text"))
						throw new InvalidDataException("旧結末の文章とステップ ID を維持してください。 " + item.Part);
					ValidateEnding(newSteps, item.Next);
				}
			}
			else
			{
				if (before.Status(job.Target) != "planned" || after.Status(job.Target) != "published" ||
					after.PartFile(job.Target) != PartsPath + job.Target + ".js")
					throw new InvalidDataException("執筆対象の公開登録が不正です。 " + job.Target);
				var steps = after.Steps(job.Target);
				ValidateEnding(steps, job.Next);
				ValidatePortraits(steps);
			}
		}

		private void ValidateCatalogAdditions(Story after, string[] addedCharacters)
		{
			var oldBackgrounds = AsMap(ReadScenario(RepoFile(this.RepoDir, BackgroundsPath))["backgrounds"]);
			var newBackgrounds = AsMap(ReadScenario(RepoFile(this.StageDir, BackgroundsPath))["backgrounds"]);
			RequirePreserved(oldBackgrounds, newBackgrounds, "既存の背景定義");
			foreach (string id in after.Characters.Except(addedCharacters))
			{
				string file = CharactersPath + id + ".js";
				var oldCharacter = ReadScenario(RepoFile(this.RepoDir, file));
				var newCharacter = ReadScenario(RepoFile(this.StageDir, file));
				var oldVisual = AsMap(oldCharacter["visual"]);
				var newVisual = AsMap(newCharacter["visual"]);
				if (!Equivalent(WithoutKey(oldCharacter, "visual"), WithoutKey(newCharacter, "visual")) ||
					!Equivalent(WithoutKey(oldVisual, "expressions"), WithoutKey(newVisual, "expressions")))
					throw new InvalidDataException("既存人物の定義が変更されました。 " + id);
				RequirePreserved(AsMap(oldVisual["expressions"]), AsMap(newVisual["expressions"]), "既存人物の立ち絵 " + id);
			}
		}

		private static void RequirePreserved(Dictionary<string, object> before, Dictionary<string, object> after, string message)
		{
			if (before.Any(item => !after.ContainsKey(item.Key) || !Equivalent(item.Value, after[item.Key])))
				throw new InvalidDataException(message + "が変更されました。");
		}

		private static void ValidatePortraits(Dictionary<string, object>[] steps)
		{
			var visible = new Dictionary<string, string>();
			foreach (var step in steps)
			{
				string type = Field(step, "type");
				if (type == "character.show")
				{
					string character = Field(step, "character");
					string position = Field(step, "position");
					if (visible.Any(item => item.Key != character && item.Value == position))
						throw new InvalidDataException("同じ位置に複数の立ち絵があります。 " + Field(step, "id"));
					visible[character] = position;
					if (visible.Count > 2)
						throw new InvalidDataException("同時に表示する立ち絵は2人までです。 " + Field(step, "id"));
				}
				if (type == "character.hide")
					visible.Remove(Field(step, "character"));
				string speaker = Field(step, "speaker");
				if (type == "dialogue" && speaker != null && !visible.ContainsKey(speaker))
					throw new InvalidDataException("話者本人の立ち絵が表示されていません。 " + Field(step, "id") + " / " + speaker);
			}
		}

		private static void ValidateEnding(Dictionary<string, object>[] steps, string[] next)
		{
			var last = steps.Last();
			var choices = Options(last);
			if (steps.Count(step => Field(step, "type") == "choice") != 1 ||
				steps.Any(step => Field(step, "type") == "end") || choices.Length != 2 ||
				choices.Select(option => (Field(option, "text") ?? "").Trim()).Where(text => text.Length != 0).Distinct().Count() != 2 ||
				!new HashSet<string>(next).SetEquals(choices.Select(option => Field(option, "next"))))
				throw new InvalidDataException("パートの最後は指定された二択にしてください。");
		}

		private static Dictionary<string, object>[] Options(Dictionary<string, object> step)
		{
			return Field(step, "type") == "choice" ? Rows(step["options"]) : new Dictionary<string, object>[0];
		}

		private static Dictionary<string, object>[] Rows(object value) => ((System.Collections.IEnumerable)value)
			.Cast<object>().Select(AsMap).ToArray();
		private static Dictionary<string, object> AsMap(object value) => (Dictionary<string, object>)value;
		private static string Field(Dictionary<string, object> map, string key) => map.TryGetValue(key, out object value) ? value as string : null;
		private static bool IsId(string value) => value != null && Regex.IsMatch(value, @"\A[a-z][a-z0-9_]*\z");
		private static Dictionary<string, object> WithoutKey(Dictionary<string, object> map, string key) =>
			map.Where(pair => pair.Key != key).ToDictionary(pair => pair.Key, pair => pair.Value);

		private static bool Equivalent(object left, object right)
		{
			if (left is Dictionary<string, object> leftMap && right is Dictionary<string, object> rightMap)
				return leftMap.Count == rightMap.Count &&
					leftMap.All(pair => rightMap.TryGetValue(pair.Key, out object value) && Equivalent(pair.Value, value));
			if (left is System.Collections.IList leftList && right is System.Collections.IList rightList)
				return leftList.Count == rightList.Count && leftList.Cast<object>().Zip(rightList.Cast<object>(), Equivalent).All(equal => equal);
			return Equals(left, right);
		}

		private static Dictionary<string, object> ReadScenario(string file)
		{
			const string prefix = "StoryWalkScenario.register(";
			string source = File.ReadAllText(file, Utf8).Trim();
			if (!source.StartsWith(prefix, StringComparison.Ordinal) || !source.EndsWith(");", StringComparison.Ordinal))
				throw new InvalidDataException("シナリオデータの形式が不正です。 " + file);
			return Serializer().Deserialize<Dictionary<string, object>>(source.Substring(prefix.Length, source.Length - prefix.Length - 2));
		}

		private static string HashFile(string file)
		{
			if (!File.Exists(file))
				return null;
			using (var hash = SHA256.Create())
			using (var stream = File.OpenRead(file))
				return Convert.ToBase64String(hash.ComputeHash(stream));
		}

		private sealed class Story
		{
			private readonly string Root;
			public readonly Dictionary<string, object> Parts;
			public readonly string Start;
			public readonly string[] Characters;

			public Story(string root)
			{
				this.Root = root;
				var manifest = ReadScenario(RepoFile(root, ManifestPath));
				this.Parts = AsMap(manifest["parts"]);
				this.Start = Field(manifest, "startPart");
				this.Characters = ((System.Collections.IEnumerable)manifest["characters"]).Cast<string>().ToArray();
			}

			public string Status(string part)
			{
				if (this.Parts.TryGetValue(part, out object entry))
				{
					string status = Field(AsMap(entry), "status");
					if (status == "planned" || status == "published")
						return status;
				}
				throw new InvalidDataException("パート登録が不正です。 " + part);
			}

			public string PartFile(string part) => "DocRoot/data/" + Field(AsMap(this.Parts[part]), "file");
			public Dictionary<string, object> Part(string part) => ReadScenario(RepoFile(this.Root, this.PartFile(part)));
			public Dictionary<string, object>[] Steps(string part) => Rows(this.Part(part)["steps"]);

			public IEnumerable<(string Id, RouteLink Link, Dictionary<string, object> LastStep)> ReachableParts()
			{
				var seen = new HashSet<string>(StringComparer.Ordinal) { this.Start };
				var queue = new Queue<(string Id, RouteLink Link)>();
				queue.Enqueue((this.Start, null));
				while (queue.Count != 0)
				{
					var part = queue.Dequeue();
					var last = this.Status(part.Id) == "published" ? this.Steps(part.Id).Last() : null;
					yield return (part.Id, part.Link, last);

					if (last == null)
						continue;
					foreach (var choice in Options(last))
					{
						string next = Field(choice, "next");
						if (seen.Add(next))
							queue.Enqueue((next, new RouteLink { Part = part.Id, Next = next, Choice = Field(choice, "text") }));
					}
				}
			}

			public string[] AllocateIds(int count)
			{
				var existing = new HashSet<string>(this.Parts.Keys, StringComparer.OrdinalIgnoreCase);
				foreach (string path in Directory.EnumerateFiles(RepoFile(this.Root, PartsPath.TrimEnd('/')), "*.js"))
					existing.Add(Path.GetFileNameWithoutExtension(path));

				const string prefix = "part_";
				int last = 0;
				foreach (string id in existing)
					if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
						int.TryParse(id.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int partNumber))
						last = Math.Max(last, partNumber);

				return Enumerable.Range(1, count).Select(offset =>
					prefix + checked(last + offset).ToString("D3", CultureInfo.InvariantCulture)).ToArray();
			}
		}

		private sealed class Job
		{
			public string Id { get; set; }
			public string StartedAt { get; set; }
			public bool Migration { get; set; }
			public Migration[] Migrations { get; set; }
			public string Target { get; set; }
			public RouteLink[] Route { get; set; }
			public RouteLink ParentChoice { get; set; }
			public string[] Words { get; set; }
			public string Direction { get; set; }
			public bool AllowNewCharacter { get; set; }
			public string[] Next { get; set; }
		}

		private sealed class Migration
		{
			public string Part { get; set; }
			public string[] Next { get; set; }
		}

		private sealed class RouteLink
		{
			public string Part { get; set; }
			public string Next { get; set; }
			public string Choice { get; set; }
		}

		private sealed class Asset
		{
			public string Kind { get; set; }
			public string Id { get; set; }
			public string Destination { get; set; }
			public string Use { get; set; }
			public string Prompt { get; set; }
			public int Width { get; set; }
			public int Height { get; set; }
			public string[] References { get; set; }
			public string CharacterId { get; set; }
			public string Character { get; set; }
		}
	}
}
