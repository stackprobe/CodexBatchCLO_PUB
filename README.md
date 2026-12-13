# CodexBatchCLO

CodexBatchCLO は、OpenAI Codex CLI に制作工程を順番に依頼する Windows 用の常駐バッチです。アイデア出しから実装・執筆、成果物の確認までを自動で進めます。個人の制作環境向けに作られており、起動すると登録済みのタスクを順番を入れ替えながら繰り返します。

## 何ができるか

| タスク | 生成するもの |
| --- | --- |
| 小規模 Web アプリ | アイデアから仕様を起こし、スマートフォンでも使える日本語 UI の静的 Web アプリを作ります。 |
| 中規模 Web アプリ | 複数の機能を持つ静的 Web アプリを作ります。仕様を開発計画と個別タスクに分け、一つずつ実装します。 |
| 技術ブログ | アルゴリズムなどの疑問をテーマに、JavaScript で比較実験を行い、実測結果と考察を Markdown 記事にまとめます。 |
| Tidelight のシナリオ | 既存の分岐型ノベル「Tidelight」に、選択肢でつながる新しいシナリオと必要な画像を追加します。 |

Web アプリはタスクごとの `Output` フォルダに保存されます。各アプリの入口は `index.html` で、名前と説明は同じ出力フォルダの `application-list.js` にまとまります。

## はじめ方

1. Windows に .NET Framework 4.8 と Codex CLI を用意し、実行するユーザーで Codex にログインします。CLI は `PATH` から見つかるようにしてください。
2. 書き込み可能な `D:\` ドライブと、使うタスクの作業先を用意します。標準構成では4種類すべてが動くため、外部リポジトリが必要なタスクの設定と、対象を選ぶ方法を後半の「タスクと保存先」で確認してください。
3. 配布版の `CodexBatchCLO.exe`、またはソースからビルドした Release／x86 版の `HLTConsole.exe` を引数なしで起動します。

配布版の起動と停止のコマンドです。ソースからビルドした場合は、実行ファイル名を `HLTConsole.exe` に読み替えてください。

| 操作 | コマンド |
| --- | --- |
| 常駐を開始 | `CodexBatchCLO.exe` |
| 停止を要求 | `CodexBatchCLO.exe /S` |

同じ作業データを使うため、同時に起動するのは1インスタンスにしてください。`/S` を実行すると常駐プロセスに停止を通知します。処理中の Codex CLI はその場で打ち切られず、工程の保存を終えてから停止する場合があります。進み具合はコンソールと `D:\CodexBatchCLO_Log\CodexBatchCLO.log` で確認できます。

## 詳細

### タスクと保存先

各タスクの作業データや出力先は、実装内の定数で指定しています。有効なタスクは [OperationServer.cs](HLTConsole/HLTConsole/OperationServer.cs) に登録されています。実行対象や固定パスを変える場合は、対応する登録や定数を変更して再ビルドします。

| タスク | 作業データ | 成果物・反映先 |
| --- | --- | --- |
| 小規模 Web アプリ | `D:\CodexBatchCLO_SmallWebAppGenerator\Data` | `D:\CodexBatchCLO_SmallWebAppGenerator\Output` |
| 中規模 Web アプリ | `D:\CodexBatchCLO_MediumWebAppGenerator\Data` | `D:\CodexBatchCLO_MediumWebAppGenerator\Output` |
| 技術ブログ | `D:\CodexBatchCLO_TechnicalBlogGenerator\Data` | 既定では作業データ内の `05_記事`。公開を有効にすると `D:\Dev\CodexBatchCLO_TechnicalBlog\Output` に移動します。 |
| Tidelight のシナリオ | `D:\CodexBatchCLO_TidelightWriter\Data` | `D:\Dev\Tidelight4_Codex` の Git リポジトリ |

**小規模 Web アプリ**は、発想の素材を補充し、アイデア、仕様、実装、簡易確認の順に進みます。公開準備を記録してから完成フォルダを `Output` へ移し、アプリ一覧と公開済みの概要を更新します。仕様作成・実装・簡易確認と公開は、同じ工程で3回失敗すると、そのアプリの中間データを破棄します。

**中規模 Web アプリ**は、仕様から開発計画を立てて作業を分割し、完了したタスクを `Completed` に移します。全タスクが終わると、実装を保存した `Source` を公開準備フォルダにコピーし、主要機能のつながりやリンクを簡易確認してから `Output` に移します。

**技術ブログ**は、検証仕様と実験コードを作り、計測結果を確認してから分析・執筆します。実験にはリポジトリ内の [JsSandbox](JsSandbox/) プロジェクトを使います。実行には Microsoft Edge WebView2 Runtime と、ビルドに使う Visual Studio 2022 Community の MSBuild、WebView2 の SDK と x64 ローダーが必要です。

- 実行前に `D:\Dev\CodexBatchCLO_TechnicalBlog\Output` を用意します。記事を作業データに保存する場合も、このフォルダは必要です。
- 作業データ直下の `Settings.json` で、`SandboxProject` に手元の `JsSandbox.csproj` の絶対パスを指定できます。既定値は `C:\home\Dev\CodexBatchCLO\JsSandbox\JsSandbox.csproj` です。
- `PublishEnabled` の既定値は `false` です。`true` にすると、実測済みの記事をブログ側の Git リポジトリに移し、記事索引と README を更新してローカルにコミットします。公開を有効にする場合は Git とコミット作成者の設定も必要です。

**Tidelight のシナリオ**は、対象作品の Git リポジトリを所定のパスに置き、`main` ブランチを開いておく必要があります。候補、プロット、原稿、画像を作業コピーで準備し、分岐や既存データとの整合性を確認してから作品に反映し、ローカルにコミットします。対象作品に `tools/validate.mjs` がある場合は Node.js を使います。`tools/export-images.py` を使う構成で画像を生成・変換する場合は、Python 3 と Pillow も必要です。

ここでいう「公開」は、Web アプリのローカル出力フォルダへの配置や、記事・シナリオの別リポジトリへの反映です。Web サーバーへの配置やリモートへの push は別の作業です。

### Codex の呼び出しと処理の再開

1. 各工程の開始前に `codex app-server` でアカウントの利用枠を照会します。残量が所定の基準を下回る場合や照会に失敗した場合は、5分待って同じ工程の利用枠を再確認します。
2. 条件を満たしたら、工程ごとに作業フォルダを指定し、新しいセッションで `codex exec --json` を実行します。仕様書、実験結果、進捗など、次の工程に必要な情報はファイルで引き継ぎます。
3. タスクが例外で失敗した場合は、常駐ループが5分待って次の試行に進みます。再起動時は各タスクが保存済みの成果物や処理記録を確認し、残りの工程から進めます。

ログは1ファイルあたり最大30,000,000バイトで、ローテーション時にバックアップを2世代保持します。

### ビルドとソース構成

Visual Studio Community 2022 と .NET Framework 4.8 の開発環境を用意し、[HLTConsole.sln](HLTConsole/HLTConsole.sln) を開きます。常駐用の構成は **Release／x86** です。ビルド成果物は `HLTConsole/HLTConsole/bin/Release/HLTConsole.exe` に出力されます。開発用の **Debug／x86** は通常起動時に一時停止します。テストビルドは [テストビルド手順](HLTConsole/AGENTS_HowToTestBuild.md) を参照してください。

| 場所 | 役割 |
| --- | --- |
| [HLTConsole/HLTConsole](HLTConsole/HLTConsole/) | 常駐ループ、停止通知、ログ出力、タスク登録を持つ C# コンソールアプリ。 |
| [Modules](HLTConsole/HLTConsole/Modules/) | Codex CLI の起動、利用枠の照会、再試行の待機処理。 |
| [Operations](HLTConsole/HLTConsole/Operations/) | タスクごとのプロンプト、成果物の検証、保存と公開処理。 |
| [JsSandbox](JsSandbox/) | 技術ブログの実験用に、WebView2 の Worker で JavaScript を実行する別プロジェクト。時間・メモリ・出力サイズを制限し、結果を JSON に保存します。 |
| [Tests/JsSandbox](Tests/JsSandbox/) | 実験ランナーの正常動作や制限を確認する PowerShell テスト。 |
