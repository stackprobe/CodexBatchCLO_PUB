# CodexBatchCLO 開発メモ

2026-12-11 にコミット `da83b8d` のソースを確認しました。作業時の基本方針は [AGENTS.md](AGENTS.md) を参照してください。

## 構成と運用

- `HLTConsole/HLTConsole.sln` は .NET Framework 4.8／x86 の C# コンソールアプリです。以下のソースパスは `HLTConsole/HLTConsole/` 基準です。
- `Program.cs` が常駐ループを実行します。Release 版は引数なしで常駐します。Debug 版の通常起動は開発用の一時停止に入ります。
- `Modules/CodexService.cs` と `Modules/CodexRunner.cs` は、プロンプトごとに `codex app-server` で利用枠を照会し、条件を満たしたら `codex exec --json` を新しいセッションで実行します。1 回の依頼は 1 工程で、工程間はファイルで引き継ぎます。
- 利用枠が不足した場合や取得に失敗した場合は、同じ工程で 5 分待って再取得します。その他のタスク失敗時は `Program.cs` 側で 5 分待ってから次の試行に進みます。
- `/S` は名前付き停止イベントを通知します。`Modules/CodexLoopKeeper.cs` は利用枠確認ループに入る直前と 5 分の待機中に停止を検知します。実行中の CLI は即時中断されず、正常に終われば工程の成果物を確定します。利用枠照会中に通知した場合も、照会結果によって次の停止確認まで処理が進むことがあります。
- `Logger.cs` は `D:\CodexBatchCLO_Log\CodexBatchCLO.log` に出力し、30,000,000 バイトを上限としてバックアップを 2 世代保持します。

## 生成、公開、再開

- `OperationServer.cs` で有効なタスクは `Operations/Operation_SmallWebAppGenerator.cs` のみです。素材補充、アイデア作成、仕様作成、実装、簡易確認、公開の順に進みます。生成物は日本語 UI でスマートフォン対応の静的 Web アプリです。入口は `index.html` です。
- 作業データは `D:\CodexBatchCLO_SmallWebAppGenerator\Data` に置きます。`01_materials` の自由発想と派生方向は各 10 件、キーワードの 6 分類は各 20 件を下回ると補充します。1 回の依頼で 1 分類に最大 10 件を追加し、アイデア作成後は選ばれた素材を消費します。派生発想は公開済みの概要があるときに選択できます。
- `02_idea`、`03_spec`、`04_app` を公開まで保持し、再起動時は最も進んだ保存済み工程の次から再開します。
- 簡易確認後に `publish-ready.json` を確定し、`04_app/app` を同じ D ドライブ上の `D:\CodexBatchCLO_SmallWebAppGenerator\Output` へ移動します。準備記録があり公開元が残っていれば移動を試み、公開元が移動済みなら `released/<公開ID>.json` の概要保存と後片付けを再開します。公開IDは準備時に確定し、準備記録は後片付けの最後に削除します。出力先のフォルダ名が重複する場合は `-2`、`-3` の順で回避します。
- 仕様作成、実装、簡易確認・公開は、同じ工程で 3 回失敗するとそのアプリの中間データを破棄します。入力フォルダの `failure-count.json` に回数を保存し、`discard-app` を目印に中断した破棄処理を再開します。停止要求は失敗回数から除外し、素材、公開済みの概要、公開済みアプリは保持します。

## テストビルド

[AGENTS_HowToTestBuild.md](HLTConsole/AGENTS_HowToTestBuild.md) に従い、`HLTConsole` ディレクトリで `TestBuild.bat` を実行します。前のチャットでは `335e931` の Debug／x86 ビルドが成功し、実行テストは省略しています。`da83b8d` はソース確認までです。

## 関連箇所を変更するときの確認事項

- 公開方式をコピーや外部同期に変更する場合は、公開元が移動済みかどうかで完了を判定している再開処理も見直します。同じ公開IDで再試行した場合の二重公開と概要の重複を確認します。
- 以前の静的レビューでは、多重起動による中間データの競合、強制終了時に残る `work-*` の自動回収、素材 JSON の上書き中断、Codex CLI のセッション履歴の蓄積が確認事項として残っています。
- 12 時間以上の利用枠は `CodexLoopKeeper.cs` の暫定設定で実質的に待機判定から外れています。Release 版にも初期化時の例外でメッセージボックスを表示する経路があります。
