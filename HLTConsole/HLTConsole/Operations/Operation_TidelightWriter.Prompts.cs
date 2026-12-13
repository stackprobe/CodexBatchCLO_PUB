using System.Linq;

namespace HLTStudio.Operations
{
	public partial class Operation_TidelightWriter
	{
		private string CommonPrompt(Job job)
		{
			string target = job.Migration ? string.Join("、", job.Migrations.Select(item => item.Part)) : job.Target;
			return $@"作品の完全自動執筆の工程です。対象は {target} です。作品名は作業コピーの DocRoot/data/world.js を参照してください。
作品ルート（入力元、読み取り専用）: {this.RepoDir}
作品の作業コピー: {this.StageDir}
作業条件と固定された ID: {this.Active("job.json")}
作業コピーの AGENTS.md、docs/development.md、docs/story/README.md、world.md、initial-story.md、parts.md、関連する characters/*.md を参照してください。
既存世界と人物の固定設定、対象経路の事実を尊重し、未設定部分は自由に創作してください。
人間への質問・確認待ち、品質を理由にした工程のやり直し、指定された移行以外での既存公開本文や ID の改稿を行わないでください。
指定された工程のみを実施し、次工程、Git 操作、元の作品ルートへの書き込みは行わないでください。作業コピーからの反映と Git は C# が担当します。
文章・JSON の成果物は UTF-8 で保存し、一時ファイルから指定の成果物名に移して完成を示してください。
最終エンディングは追加せず、意味が異なる二択で次のパートへ接続してください。";
		}

		private string CandidatePrompt(Job job) => $@"候補生成の工程です。成果物: {this.Active("candidates.md")}
job.json の Route と ParentChoice を手がかりに、開始から対象までの祖先を確認してください。長い経路は先祖の要約と直近の原文を中心に読みます。
時間、場所、人物の知識、所持品、約束、伏線と未解決事項を短く整理し、別経路でしか起きていないことを混ぜないでください。対象までに合流がある場合は、どの経路から来ても成立する内容にしてください。
同じ条件から内容の異なる展開候補を3案、末尾の二択とともに作ってください。方向性は「{job.Direction}」、ランダムワードは {string.Join("、", job.Words)} です。
連想の刺激として自由に使い、全部の語を本文へ入れる必要はありません。伏線がなければ新しい疑問や過去を掘り下げても構いません。
{CharacterPolicy(job)}
作業コピーの内容変更や画像生成は行わず、candidates.md だけを保存してください。";

		private string PlotPrompt(Job job) => $@"候補比較と詳細プロットの工程です。
入力: {this.Active("candidates.md")}
成果物: {this.Active("plot.md")}
面白さ、独創性、直前までの経路との接続、人物らしさ、今後の広がり、二択の魅力を見て3案から最も有望な1案を選んでください。
候補の再生成は行わず、採用案の会話・地の文・演出・見せ場・伏線・意味のある二択を場面順に具体化してください。
親の選択肢、ランダムワード、方向性、人物追加の条件は job.json の値を使ってください。{CharacterPolicy(job)}
作業コピーの内容変更や画像生成は行わず、plot.md だけを保存してください。";

		private string ManuscriptPrompt(Job job) => $@"本文と素材を設計する工程です。
入力: {this.Active("candidates.md")}、{this.Active("plot.md")}
成果物: {this.Active("manuscript.md")}、{this.Active("assets.json")}
対象 {job.Target} の二択までを日本語で執筆してください。可視本文1,000～3,000文字は目安で、場面に合う自然な長さを優先します。
既存作の視点と語り口を参考にし、台詞・地の文・登退場・背景を区別します。名前付きの話者が話すときは、その本人の立ち絵を場面に出してください。
二択の行動や目的が後の展開に影響するようにし、それぞれの行き先を {string.Join(" と ", job.Next)} に対応させてください。
{CharacterPolicy(job)}
素材の規格は作業コピーの docs/story/assets.md と image-prompts.md を参照してください。自然に使える既存背景、既存人物本人の立ち絵、既存の表情は積極的に使います。
assets.json は JSON 配列（不要なら []）です。各項目のキーは Kind（background、portrait、expression のいずれか）、Id、Destination、Use、Prompt、Width、Height、References、CharacterId、Character です。
Destination は重複しない DocRoot/images/ 配下のファイルパスです。背景は JPEG で 800×1422、立ち絵は透過 PNG で高さ 1024 とし、縦横比を保つため幅が任意なら Width を 0 にします。
References は参照する既存素材の作品ルート相対パスの配列（不要なら []）。CharacterId と Character は立ち絵・表情の人物 ID と設定で、背景は null にします。
新規人物が登場する場合は、その人専用の通常立ち絵を必ず Kind=portrait で1枚指定してください。表情を足す場合は同一人物の通常立ち絵の寸法・配置に揃えてください。
既存素材のパスへの上書き、作業コピーの内容変更、画像生成は行わず、成果物2点のみ保存してください。
{(this.UsesImageSources ? "背景の Destination の拡張子は .jpg にし、対応する編集用 PNG が assets-source/images/ に存在しない名前を選んでください。" : "")}";

		private string ImagePrompt(Asset asset, ImageProgress image)
		{
			string retry = image.Attempts == 1 ? "" : $@"
前回までの技術的な失敗: {image.Error}
今回の試行は {image.Attempts} 回目です。前回と異なる言い回しに組み直し、用途・容姿・画風は維持して、下記の取り扱いに従ってください。
{RetryInstructions[image.Attempts - 2]}";
			return $@"画像生成の工程です。成果物: {this.ImageFile(asset)}
{asset.Kind}「{asset.Id}」の画像を、内蔵の画像生成ツールで今回1枚だけ生成してください。複数案やコラージュは生成しないでください。
用途: {asset.Use}
人物設定: {asset.Character}
参照する既存素材（作品の作業コピーからの相対パス）: {string.Join("、", asset.References)}
生成指示: {asset.Prompt}
出力寸法: 幅 {(asset.Width == 0 ? "元の縦横比に従う" : asset.Width.ToString())}、高さ {asset.Height} px。
{(this.UsesImageSources ? "この工程の出力はすべて編集用 PNG です。背景は完全に不透明な RGB、立ち絵・表情は背景透過 RGBA にしてください。" : "背景は JPEG、立ち絵・表情は背景透過 PNG です。")}既存の画風と人物の容姿に合わせてください。表情差分は通常絵と同じキャンバス寸法・人物位置に揃えます。
当該1枚のリサイズ・透過・形式変換のみ同じ工程で実施して構いません。出力フォルダを作り、処理済みの1枚を指定の絶対パスに保存してください。
画像生成が利用できない、保存できない、規格を満たせない場合は、その理由をテキストで返して終了してください。代用品の作成は C# が担当します。
作品の作業コピーは変更しないでください。{retry}";
		}

		private string MigrationPrompt(Job job)
		{
			string destinations = string.Join("\r\n", job.Migrations.Select(item => $"{item.Part} → {string.Join("、", item.Next)}"));
			return $@"公開済みの旧結末を一度だけ継続できる形に移行する工程です。成果物: {this.StageDir} 内の更新、完了マーカー {this.Active("integration-ready.txt")}
{destinations}
指定された各パートの末尾 end を、同じ id と完全に同じ text、speaker=null の dialogue に変更してください。結末名を含む既存 text を一字も変えず残します。
次に新しい id を持つ choice を追加し、その経路から自然に続く二択を考えて上記の対応先に接続してください。既存の他のステップと項目は維持します。
作業コピーのマニフェストに各対応先を planned として登録し、データファイルは作成しません。docs/story/parts.md の概要・接続と一覧を更新し、結末が物語の節目になったことと未執筆の行き先を記録してください。
上記以外のファイルやゲームコードを変更しないでください。画像生成は行いません。構造を確認し、更新が完了してから完了マーカーに ready と記録してください。
前回の構造エラーがある場合: {this.Active("integration-error.txt")}。検証コマンドは完了後に C# が実行します。";
		}

		private string IntegrationPrompt(Asset[] assets, Progress progress)
		{
			string results = string.Join("\r\n", assets.Select(asset =>
				$"{asset.Destination}: {progress.Images[asset.Destination].Status}" +
				(this.UsesImageSources ? "" : $" / 入力 {this.ImageFile(asset)}")));
			string imageInstructions = this.UsesImageSources
				? "ready または placeholder の画像は作業コピーに配置済みです。必要な画像を登録し、編集用 PNG と実行用画像を変更しないでください。"
				: "必要な画像は下記の ready または placeholder の入力から、指定先へ内容を変えずにコピーして登録してください。";
			return $@"実行データ反映の工程です。
入力: {this.Active("manuscript.md")}、{this.Active("assets.json")}、{this.Active("progress.json")}
成果物: {this.StageDir} 内の実行データと執筆資料、完了マーカー {this.Active("integration-ready.txt")}
job.json の対象を新規パート JS にしてください。マニフェストの対象1件を published、指定された異なる2件を planned として登録し、2件の本文ファイルは作りません。
パート末尾はこの2件を行き先とする choice 1つにします。新しい end や他の経路への合流は禁止です。
{imageInstructions}placeholder はその新規人物専用の仮立ち絵です。使用した仮画像は docs/story/assets.md に置き換え対象としてファイル名と人物 ID を記録します。
unavailable の画像は登録しません。背景や表情に不足がある場合は、その場面・同一人物に合う既存素材または演出を使用してください。別人の立ち絵による代替は禁止です。
{results}
名前付き人物の登場では本人の立ち絵を表示してください。同時に表示する人物は2人までとし、立ち絵の位置を重ねません。新規人物は job.json が許可したときだけ最大1人で、名前・設定資料・一覧・実行用人物定義・専用の通常立ち絵を揃えます。
既存背景の定義と既存人物の設定は維持し、表情を足す場合も既存定義を残してください。新規素材を使う場合は画像の制作記録を更新してください。
docs/story/parts.md に題名・接続元・経路上の重要な変化と二択を追記し、必要なら固定設定の資料も追記してください。既存の公開パートやゲームコードは変更しません。
必要なファイルを揃えた後にマニフェストを更新し、構造を確認したら完了マーカーに ready と記録してください。前回の構造エラーがある場合: {this.Active("integration-error.txt")}
画像生成は行わず、検証コマンドは完了後に C# が実行します。";
		}

		private static string CharacterPolicy(Job job) => job.AllowNewCharacter
			? "既存人物で自然に進められるならそうし、新規の名前付き人物は必要な場合のみ最大1人です。役割・性格・動機・口調・関係を設定します。"
			: "新規の名前付き人物は追加しないでください。一時的な無名の人物は使用できますが、恒常的な登場人物は既存人物から選んでください。";

		private static readonly string[] RetryInstructions =
		{
			"生成ツールには人物の特徴と画面構成を短く明確に伝え、出力形式やリサイズの指定は後処理に分離します。",
			"資料の人物の特徴を外見・姿勢・衣装の順に箇条書きで伝え、1人を描くことと余白・背景透過を明示します。",
			"参照資料に沿う最小限の指示で1人の立ち絵を生成し、ファイルの存在・寸法・透過を保存後に確認します。",
		};
	}
}
