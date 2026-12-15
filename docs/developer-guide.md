# FileTransfer2 開発者ガイド

コードを読む・直す・機能を足す人向けの説明です。

| ドキュメント | 内容 |
|---|---|
| [設計ガイド](design.md) | **何を守るのか**（性質 K1〜K5・R1・R2・F1・F2）と、**どう守るか**（実装のパターン）、守れていることの確かめ方。**先に読んでください** |
| このガイド | コードの場所、処理の流れ、機能の足し方、ビルドとテスト、コーディングの決まり |
| [利用者ガイド](user-guide.md) | 使い方 |

## 1. コーディングの決まり

設計の思想（シンプルさ、戻せることを優先、早く失敗する、標準を優先、など）は [設計ガイド 1章](design.md#1-設計の思想) を見てください。ここでは、コードの書き方の決まりだけを書きます。

- **メソッドとプロパティには、private のものも含めて `/// <summary>` で説明を書く**。何をするかを1〜2行で書き、分かりにくいものには例を付ける。イベント処理には、どのボタンや操作のときに呼ばれるかを書く。
- **条件分岐は if / else を基本にする**。行数を短くするよりも、他の人が理解するまでの時間を短くすることを優先する。
  - 三項演算子（`条件 ? A : B`）は、それで簡潔になるとき（見た目の値を2つから選ぶだけ、など）にだけ使う。長くなるときは、条件・真・偽の3行に分ける。
  - `??` や `?.` は使わず、null のときの扱いは if で書く。null になりうる理由もコメントに書く（例：「ドライブ直下などで親フォルダがないとき」）。

```csharp
// よい例：決まりは if で書く
if (profileName == "")
{
    // 「未選択」は一覧を空にする
    LoadRows(new List<TransferTask>());
}
else
{
    LoadRows(TaskFile.Load(GetProfilePath(profileName)));
}

// よい例：見た目の値を2つから選ぶだけなら、三項演算子でよい
cell.Style.BackColor = enabled ? Color.White : Color.LightGray;

// よい例：長くなるときは3行に分ける
combo.DisplayStyle = enabled
    ? DataGridViewComboBoxDisplayStyle.DropDownButton
    : DataGridViewComboBoxDisplayStyle.Nothing;
```
- これまでの判断の経緯は、プロジェクト直下の `REVIEW.md` に記録してある。

## 2. フォルダ構成

```
FileTransfer2\                 アプリ本体（.NET Framework 4.8 / WinForms）
  Program.cs                   起動。設定の読み込みと、作業フォルダの作成
  SingleInstance.cs            同じ設定ファイルで、アプリを2つ起動させない（Mutex）
  AppConfig.cs                 設定ファイルの読み込み（ConfigException）
  AutoRunner.cs                自動処理（Plan フォルダの計画ファイルを実行し、Done・Error へ移す）
  SettingsSection.cs           settings.config の項目の宣言（.NET 標準の設定セクション）
  Messages.cs                  文言（messages.json）の型
  MainForm.cs / MainForm.Designer.cs 画面（タブ・中止・ログ・自動処理・取り消しの履歴・すべて確定）
  LeftFiles.cs                 取り消しで本番から外れたファイルを見つけ、残す・消す
  LeftFilesDialog.cs           取り消しで本番から外れたファイルを、残すか消すかを聞く画面
  PlanEditor.cs / .Designer.cs 計画の編集と実行の部品（一覧・プロファイル・実行ボタン）。2つのタブで1つずつ使う
  PlanRunner.cs                実行役（計画を上から順に実行する。アプリに1つ）
  FileTransferEngine.cs        1行分のファイル操作（コピー・移動・削除・配置・バックアップ・取り消し・確定）
  TransferTask.cs              1行分のデータ、計画の種類（PlanKind）、入力チェック、TSV との変換
  TaskFile.cs                  TSV ファイルの読み書き
  RestorePlan.cs               取り消し用の計画を作る（実行の前）・並べる・分ける（取り消し待ち・外れたファイルの扱い待ち・完了）・確定の行を作る
  DurableFile.cs               ディスクまで書き切って書く・移す（記録の書き込み、コピーの書き切り、別のドライブへの移動）
  LogFiles.cs                  古いログの削除
  settings.config / messages.json / forbidden_paths.txt / deploy_keep.txt
                               設定ファイル（ビルドすると exe の横にコピーされる）
UT\                            テスト（xUnit）
  Helpers\AppDriver.cs         画面操作をまとめたクラス（UI テスト用）
  Helpers\TempConfigFiles.cs   テスト用の設定ファイル一式を一時フォルダに作る
  Helpers\DiskFullFileSystem.cs 決めたところで失敗を起こす偽物のファイルシステム（容量不足・書き込みの失敗のテスト用）
  Helpers\CrashingFileSystem.cs k 回目のファイル操作で落ちる偽物のファイルシステム（落ちる場所を全部試すテスト用）
docs\                          ドキュメント（design.md：設計ガイド、developer-guide.md：このガイド、user-guide.md：利用者ガイド）
REVIEW.md                      レビューの指摘と判断、変更の記録
```

## 3. クラスの役割と関係

```
Program ──読み込む──▶ AppConfig ──持つ──▶ Messages（文言）
   ├─確かめる─▶ SingleInstance（同じ設定ファイルで2つ目なら、ここで終わる）
   │
   └─作る─▶ MainForm（画面：タブ・中止・ログ・自動処理・取り消す・すべて確定）
              ├─ PlanRunner（実行役。1つだけ）─▶ FileTransferEngine.ProcessRow（1行ずつ）
              ├─ PlanEditor「ファイル操作」（PlanKind.FileOperation：コピー・移動・削除）
              ├─ PlanEditor「リリース」  （PlanKind.Release：配置・バックアップ）
              │     ├─ 一覧の行 ⇄ TransferTask（ReadTask / LoadRows）
              │     ├─ プロファイル ⇄ TaskFile（TSV。種類ごとに別のフォルダ）
              │     └─ 実行 ─▶ PlanRunner.RunAsync
              ├─ 自動処理（タイマー）─▶ AutoRunner ─▶ TaskFile.Load ─▶ PlanRunner.RunAsync
              ├─ リリースの実行の前 ─▶ RestorePlan.CreateBeforeRun（これから実行する行から、取り消し用の計画を作る ─▶ TaskFile.Save）
              ├─ 取り消しの履歴 ◀─ RestorePlan.Classify（取り消し待ち・外れたファイルの扱い待ち・完了に分ける）
              ├─ 取り消す ─▶ PlanRunner.RunAsync（PlanKind.Restore）
              │     └─ 終わったら ─▶ LeftFiles.Find（本番から外れたファイルの置き場所を集める）
              │                        ─▶ LeftFilesDialog（残すか消すかを聞く）
              │                        ─▶ LeftFiles.Keep / Delete
              └─ すべて確定 ─▶ PlanRunner.RunAsync（PlanKind.Finalize）
```

- **外れたファイルは、作る側と扱う側が分かれている。** 取り消しの中で、本番から外れたファイル（リリースの後に増えた・変わったもの）を置き場所（`〇〇.left_日時`）へ写すのは `FileTransferEngine`。それを見つけて、利用者に聞いて、残す（`LeftFilesDir` へ移す）か消すのが `LeftFiles` と `LeftFilesDialog`。間は置き場所の名前（`LeftFiles.FolderMark`・`ListSuffix`）だけでつながっているので、アプリが落ちても、次に起動したときにまた聞ける。

- **計画の種類（`PlanKind`）**ごとに、使える処理種別（`TransferTask.ActionsFor`）とプロファイルの置き場所が決まる。種類が違う処理種別の行は、`Validate` で入力エラーになる（画面のプルダウンでも選べない）。混ぜると戻せない計画ができるため（[設計ガイド 4-9](design.md#4-9-混ぜられない作りにする種類でタブを分ける)）。
- **実行役（`PlanRunner`）はアプリに1つ**。どのタブ・自動処理からの実行も、ここを通る。実行中に頼まれた実行は始めない（`RunResult.NotStarted`）。画面の部品は持たず、`RunningChanged`・`ProgressChanged` のイベントで知らせ、各部品はそれを見て操作できなくなる。

| クラス | 役割 | 画面に依存するか |
|---|---|---|
| `FileTransferEngine` | ファイル操作。何か変えたか（「変更なし」か）を返し、失敗したら例外を投げる | しない（`IFileSystem` を受け取るので、テストで偽物に差し替えられる） |
| `TransferTask` | 1行分のデータ。計画の種類ごとの処理種別（`ActionsFor`）、入力チェック（`Validate`）と TSV 変換 | しない |
| `PlanRunner` | 実行の流れ（上から順に、失敗・中止で止める、1度に1つ） | しない（画面にはイベントで知らせる） |
| `TaskFile` / `RestorePlan` / `LogFiles` | ファイルの読み書き、計画の生成と分け方、ログの整理 | しない |
| `DurableFile` | ディスクまで書き切って書く・移す（[設計ガイド 4-3](design.md#4-3-書き切ってから消す)） | しない（`IFileSystem` を受け取る） |
| `LeftFiles` | 取り消しで本番から外れたファイルを見つけ、残す・消す | しない（`IFileSystem` を受け取る） |
| `LeftFilesDialog` | 外れたファイルを一覧で見せ、残すか消すかを聞く | する |
| `SingleInstance` | 同じ設定ファイルで2つ起動させない（記録の書き手を1人にする。[設計ガイド 2-1](design.md#2-1-記録の性質すべての記録が満たす) の K1） | しない |
| `AutoRunner` | 自動処理（計画ファイルの実行と、Done・Error への移動） | しない（`IFileSystem` を受け取る。タイマーとチェックは `MainForm`） |
| `AppConfig` / `Messages` | 設定と文言 | しない |
| `PlanEditor` | 一覧の編集、プロファイル、実行ボタン | する |
| `MainForm` | タブ・中止・ログ・自動処理・取り消す | する |

画面に依存しない部分は、ユニットテストで直接確かめられる。

## 4. 処理の流れ

### 起動

```
Program.Main
  ├ AppConfig.Load        messages.json → settings.config → forbidden_paths.txt → deploy_keep.txt
  │   （文言を先に読むのは、設定ファイルの誤りを知らせる文言も messages.json にあるため）
  ├ AppConfig.CreateFolders
  │   （どこかで失敗したら ConfigException →「設定エラー」を表示して終了）
  ├ SingleInstance.TryAcquire  同じ設定ファイルでほかに起動していたら「すでに起動しています」を表示して終了
  ├ log4net の設定      settings.config の <log4net> を読む。出力先は LogDir
  └ MainForm
      ├ PlanRunner を作る
      ├ PlanEditor.Setup（ファイル操作・リリース）  列・文言・プロファイルの一覧
      ├ 自動処理の準備、古いログの削除、取り消し用の計画の一覧
      ├ DefaultProfile を「ファイル操作」タブに読み込む
      └ 画面が出たら、外れたファイルの扱いが決まっていない計画があれば聞く（前回、答える前に落ちていた場合）
```

### 実行（一括・個別・自動処理・取り消すで共通）

```
PlanEditor.btnExecuteAll_Click / ExecuteRowAsync、AutoRunner.RunPendingAsync（自動処理）/ btnRestore_Click（取り消す）/ btnFinalize_Click（すべて確定）
  ├ PlanRunner.RunAsync(計画, 計画の種類, 1件目の行番号, 状態を受け取る処理, 行の結果を入れる一覧)
  │   ├ 実行中なら何もしない（NotStarted）。始めたら RunningChanged で知らせる
  │   ├ 開始ログ・実行者
  │   └ 1件ずつ（「中止」が押されていたら、残りを「未実行」にして止める）
  │       └ RunTaskAsync → RowOutcome
  │           ├ TransferTask.Validate        入力エラー（計画の種類に合わない処理種別を含む）なら InputError
  │           └ Task.Run(engine.ProcessRow(行, 行番号))  何か変えたら Changed（完了）、何もしなかったら Unchanged（変更なし）、例外なら Failed
  │       → InputError / Failed なら、残りを「未実行」にして止める
  ├ リリースのタブだけ：実行の前に PlanEditor.BeforeRun → MainForm.SaveRestorePlanBeforeRun
  │     これから実行する行のうち、今バックアップがない行から RestorePlansDir\プロファイル名_日時.tsv を作る
  │     保存できなければ実行しない。実行の後（PlanEditor.Executed）、取り消すものがなければ消し、「取り消す」の一覧を作り直す
  ├ AutoRunner（自動処理だけ）
  │     計画ファイルを名前順に、〇〇.tsv.running に名前を変えてから実行し、終わったら Done・Error へ移す。失敗したら、後の計画は実行せずに止める
  └ 取り消す（btnRestore_Click）が成功したら
        RefreshRestoreHistory（履歴を作り直す）→ AskLeftFiles
          LeftFiles.Find → LeftFilesDialog（残す・消す）→ LeftFiles.Keep / Delete
```

- 違いは「計画の種類」と「行の状態をどこに出すか（出さないか）」だけで、`RunAsync` に渡す値（`kind`・`setStatus`）で切り替えている。
- 取り消し用の計画は、実行の**前**に作る（どこで落ちても取り消せるように。[設計ガイド 4-2](design.md#4-2-先に記録する)）。

### プロファイルの選択

```
cmbProfiles_SelectedIndexChanged
  ├ プログラムが選択を変えた（_isSelectingByCode）→ 何もしない
  ├ 未保存の変更あり → 選択を元に戻し、確認の帯（pnlUnsaved）を出す
  └ それ以外 → LoadProfile
```

`SelectedIndexChanged` は、プログラムが `SelectedIndex` を変えたときにも起きる。そのため、コードから選択を変えるときは、必ず `SelectProfileInCombo` を通す（`_isSelectingByCode` を立てる）。

## 5. 文言と設定のルール

- **画面やログの文言はすべて `messages.json`** に置き、`_msg.グループ.名前` で参照する（打ち間違いはビルドエラーになる）。
  - 設定エラーの文言も `messages.json` の `Config` に置く。
  - 例外：`messages.json` 自体が読めないときは、文言が使えないので、.NET や Newtonsoft.Json のエラー文をそのまま出す（コードに日本語の文言は書かない）。
- `{0}` などの埋め込みは `Messages.Format` を使う（番号を間違えても落ちない）。
- `messages.json` は、項目の抜け・知らないキー・書式の誤りがあると起動しない。処理種別やモードごとの文言（`Actions`、`Modes`、`SourceHints`、`DestHints`）は、enum の値がすべてそろっているかも確認する。
- `settings.config` は .NET 標準の設定ファイル（`System.Configuration`）で読む。項目は `SettingsSection` に属性で宣言し、**チェックは .NET に任せる**（自前のチェック処理は書かない）。
  - すべて必須（`IsRequired = true`）。値を空にしてよい項目（`DefaultProfile`）も、項目そのものは必須（書き忘れと「使わない」を区別するため）。
  - 誤りは最初の1つだけが報告される（.NET の仕様）。
  - `IntegerValidator` などのチェックは既定値にもかかるため、チェックを付けた項目には、チェックを通る形だけの `DefaultValue` を書く（必須なので実際には使われない）。
  - 値の誤りは、プロパティを読んだときに例外になることがある。そのため `AppConfig.LoadSettings` では、値の取り出しまでを try の中で行う。
- ログファイルは log4net で書く。書式や出力のしかたは `settings.config` の `<log4net>`、出力先のフォルダは `LogDir`（`%property{LogDir}` で渡す）。
  - `deploy_history.log` は log4net を使わない。配置の記録（データ）なので、`FileTransferEngine` が `IFileSystem` で書く（ユニットテストで偽物のファイルシステムに差し替えられるように）。
  - 古いログの削除（`LogFiles.DeleteOld`）は自前。log4net の日付ごとのファイルは、日数での自動削除ができないため。

## 5-1. 書き方のルール

- **switch は選択肢を全部書く。** `default` で「残り全部」を受けない（enum に値を足したとき、黙って間違った動きになるため。C# は書き漏らしを警告しない）。`default` は、起こりえないときの例外だけにする。
- **例外は、対処できるものだけを捕まえる。** ファイルの読み書きなら `IOException`・`UnauthorizedAccessException`（`PathTooLongException` は `IOException` の仲間）。`catch (Exception)` は境目だけにする（1行の実行を失敗にする `PlanRunner`）。それ以外の予期しない例外（プログラムの誤り）は、`Program.cs` の全体の受け皿がログに残す。
- **既定値に頼る引数は、名前を付けて書く。** 例：`Directory.Delete(path, recursive: false)`、`File.Copy(from, to, overwrite: true)`。`Directory.CreateDirectory` には指定できるものがない（途中のフォルダも作り、すでにあってもエラーにしない）。.NET Framework の `File.Move` と `Directory.Move` には上書きの引数がなく、移す先があればエラーになる。
- **コメントは話題ごとに分ける。** `<summary>` には「何をするか」を1〜2行。手順・理由・例は `<remarks>` に【手順】【理由】のような見出しを付けて書く（`<list>`・`<code>` を使う）。

## 6. 機能を足すとき

### 処理種別を1つ足す場合のチェックリスト

1. `FileTransferEngine.cs` の `TransferAction`（必要なら `TransferMode`）に値を足す
2. `TransferTask.ActionsFor`（どの種類の計画で使うか。プルダウンの並び）と `ModesFor` に足す。入力チェックが必要なら `Validate` も
3. `messages.json` の `Actions`・`Modes`・`SourceHints`・`DestHints` に文言を足す（足し忘れると起動時にエラーで分かる）
4. `FileTransferEngine.ProcessRow` に処理を足す
5. 画面で使わないセルがあれば、`PlanEditor.UpdateRowState`（リリースは `UpdateReleaseRowState`）で灰色にする。リリースのタブは列が役割の名前（新しい版・対象・バックアップ先）なので、TSV の転送元・転送先との付け替え（`ReadTask`・`LoadRows`）と、空のときの知らせ（`TransferTask.EmptyMessage`）も足す
6. 元に戻せる処理ならリリース（`RestorePlan` にも足す）、戻せないならファイル操作に入れる。**1つの種類の計画に、戻せる処理と戻せない処理を混ぜない**
7. テストを書く（ファイル操作は `MockFileSystem`、画面は `AppDriver`）。失敗したときに戻せるかも、`DiskFullFileSystem` で失敗を起こして確かめる

### ファイル操作を足す・直すときの決まり

- **フォルダの中をたどるときは、必ず `FileTransferEngine.Walk` を通す**。`Directory.GetFiles(..., SearchOption.AllDirectories)` などは使わない（.NET Framework はリンクの先までたどり、対象の外を消してしまうため。[設計ガイド 4-7](design.md#4-7-安全網は入らないで作る触らない場所リンク)）
- **触らない場所は `IsAvoided` で避ける**。エラーにはしない
- **パスをそろえるときは `FileTransferEngine.ToFullPath` を使う**（解釈を1か所にするため）
- **状態を変える処理を足したら、状態の表（[設計ガイド 3章](design.md#3-状態)）を更新し、印を書く順番を確かめる**
- **記録を書くときは `DurableFile.WriteAllText` / `WriteAllLines` を使う**（`File.WriteAllText` は使わない。途中で切れた・中身が 0 の記録を残さないため）。リリースの操作でコピーしたファイルは、名前の変更・印・元の削除の前に `DurableFile.Flush` で書き切る。人が読むだけのもの（ログ・配置の履歴）には使わない
- **リリースの操作を直したら、`CrashPointTests` に足す**（落ちる場所を全部試し、もう一度で収まり、何も残らないことを確かめる。[設計ガイド 5-1](design.md#5-1-落ちる場所を全部試す)）

### 設定項目を1つ足す場合

1. `SettingsSection` にプロパティを足す（`[ConfigurationProperty(..., IsRequired = true)]` と、必要ならチェックの属性）
2. `AppConfig` にプロパティを足し、`LoadSettings` で `SettingsSection` から写す
3. `FileTransfer2\settings.config` の `<fileTransfer>` に足し、下のコメントに説明を書く
4. `UT\Helpers\TempConfigFiles.cs` の `ValidSettings` に足す（足さないとテストが設定エラーになる）

## 7. ビルドとテスト

```bash
"/c/Program Files/Microsoft Visual Studio/18/Community/MSBuild/Current/Bin/MSBuild.exe" FileTransfer2.sln -t:Build -p:Configuration=Debug
```

```bash
./packages/xunit.runner.console.2.9.3/tools/net472/xunit.console.exe UT/bin/Debug/UT.dll -noshadow -notrait "Category=Performance"
```

- 性能テスト（`PerformanceTests`）は、数百 MB を書いて10分ほどかかるので、ふだんは `-notrait` で外す。流すときは `-trait "Category=Performance"`。リリースの操作の書き方（コピー・書き切り）を変えたときに流し、かかった時間を前と比べる（合否は「元に戻るか」だけで、時間では決めない）。

- Visual Studio のテスト エクスプローラーからも実行できる。
- **UI テストはキーボードもマウスも使わない**ので、実行中もほかの作業はできる。ただし、**テストが開くアプリの画面には触らない**こと（クリックすると編集中のセルが確定されるなど、テストの操作と食い違って失敗することがある）。
- テストは一時フォルダで動き、終わると消える（本番の Profiles や AutoRun は使わない）。

### カバレッジ（テストでどこまで通ったか）

プロジェクト直下の `RunCoverage.bat` をダブルクリックする。ビルド → テストを実行しながら計測（OpenCover）→ HTML のレポート作成（ReportGenerator）の順に行い、終わるとブラウザで `CoverageReport\index.html` が開く。

- `RunCoverage.bat /noopen` とすると、ブラウザを開かない。
- テストが失敗すると、メッセージを出して終了コード 1 で止まる（レポートは作らない）。
- UI テストで起動したアプリの中で動いたコード（画面の処理）も、`-mergebyhash` で合算して計測している。
- Visual Studio が自動で作る `Properties`（Resources。使っていない）は計測しない。
- bat は **UTF-8（BOM なし）・CRLF** で保存する。BOM を付けたり、最初の `chcp 65001` を消したりすると、日本語の Windows で表示が文字化けする。
- `coverage.xml` と `CoverageReport\` は git の管理外（`.gitignore`）。

| テストファイル | 内容 |
|---|---|
| `FileTransferEngineTests` / `DeployTests` / `BackupRestoreTests` / `AvoidTests` | ファイル操作（`MockFileSystem` で、実際のファイルは触らない）。`AvoidTests` は触らない場所 |
| `DiskFullTests` | 配置・バックアップ・取り消しの途中で容量不足や書き込みの失敗が起きても、再実行か取り消しで元に戻ること |
| `CrashPointTests` | 配置・バックアップ・取り消し・外れたファイルの「残す」・確定・別のドライブへの移動の、どこで落ちても、もう一度で収まり、何も残らないこと（k 回目で落とす、を全部試す） |
| `DurableFileTests` | 書き切って書く・移すこと（書きかけが残っても、正式な名前のファイルは前のまま） |
| `PerformanceTests` | 本物のディスクで、大きさの違うファイルを2回リリースして取り消し、時間を測る。3分間繰り返すものもある。**ふだんは流さない**（数百 MB を書く。下を参照） |
| `RealFileSystemTests` | 本物のファイルでしか確かめられないもの（ジャンクションの先を消さない、使用中の印） |
| `TransferTaskTests` / `RestorePlanTests` / `AppConfigTests` / `LogFilesTests` | データ・計画（種類ごとの処理種別を含む）・設定・ログ |
| `UiTests` / `E2ETests` / `StartupTests` / `StopTests` | アプリを起動して画面から操作する（`StopTests` は「中止」と進み具合。タブの分け方・取り消すは `UiTests` と `E2ETests`） |

## 8. UI テスト（AppDriver）の書き方とハマりどころ

テストには「何を確かめたいか」だけを書き、画面の操作は `AppDriver` に任せる。

```csharp
_app.SetRow(0, TransferAction.Copy, src, WorkPath(@"out\"));
_app.ExecuteAll();
Assert.Equal(_app.Msg.Status.Done, _app.GetStatus(0));
```

一覧・プロファイル・実行ボタンは、2つのタブに同じ名前（`dgvTasks` など）で1つずつある。`AppDriver` は `UseTab` で選んだタブの部品（`editorFileOperation` / `editorRelease`）の中だけを探す（最初は「ファイル操作」）。

```csharp
_app.UseTab(PlanKind.Release);
_app.SetRow(0, TransferAction.Deploy, release, target);   // 新しい版・対象に入る
_app.SetRow(1, TransferAction.Backup, data, backupRoot);  // 対象・バックアップ先に入る
_app.Restore();                                           // いちばん新しいリリースを取り消す
Assert.Equal(_app.Msg.Status.UndoFinished, _app.GetHistoryStatus(0));
```

リリースのタブは列の名前が違う（新しい版・対象・バックアップ先）。`SetRow` は、ファイル操作と同じ「転送元・転送先」の引数で受け取り、行の種類に合わせて列に入れる（TSV に保存される形と同じ並び）。取り消しの履歴は `HistoryRowCount`・`GetHistoryText`・`GetHistoryStatus` で読む。

`AppDriver` に操作を足すときは、次の点に気をつける（実際にハマった点）。

| 症状・場面 | 原因 | 対処 |
|---|---|---|
| ボタンを押した後、10秒止まって `COMException: 操作がタイムアウト` | FlaUI の `Invoke()` は、押した結果ダイアログが開くと、閉じるまで戻らない | `AppDriver` の `Invoke`（ウィンドウを持つボタンには `BM_CLICK` を投げるだけ）を使う |
| 一覧の新しい行に `SetValue` しても、行が確定しない | WinForms の DataGridView は、値を入れただけでは新しい行として確定しない | セルの既定の動作（`DoDefaultAction`）で編集状態にしてから、出てきた入力欄に値を入れる（`SetText`） |
| コンボの項目が見つからない、選択中の項目が取れない | .NET Framework の WinForms のコンボは、開いている間しか項目が見えず、選択中の項目は Value でしか取れない | 「開く → 項目を選ぶ → 閉じる」を自分で行う（`LoadProfile`） |
| 自分で組み立てた `WM_COMMAND` が無視される | WinForms はコントロール ID にハンドルの値を使い、16ビットに収まらない。そのまま合成すると上位16ビット（通知の種類）を壊す | ID を `& 0xFFFF` で切り詰める（`SelectComboItemWithNotification` のコメント参照。今は学習用で未使用） |
| ツールチップ（`ToolTipText`）を確かめたい | UI Automation から読めない | 自動テストにせず、画面で目視確認する |
| 行が多いと、行数が1つ多く数えられ、列の位置もずれる | 一覧が画面に入りきらないとスクロールバーが出て、それも一覧の子要素として先頭に入ってくる | スクロールバーを除いてから行を数える（`GetGridRows`）。なお、画面の外の行も要素としては全部あるので、スクロールしなくても読み書き・ボタン操作ができる（100行で確認済み） |
| ログが長くなると「実行が終わりませんでした」で失敗する | 画面のログ欄（TextBox）を UI Automation で読むと、4,096文字で切れる | ログはログファイルから読む（`AppDriver.Log`）。画面のログ欄を確かめたいときだけ `ScreenLog` を使う |
| ラベルが「画面に見つかりません」になる | `AutoSize` のラベルは、文字が空のとき幅が 0 になり、UI Automation から見えなくなる | 文字が空になることがあるラベルは、`AutoSize` を外して大きさを決めておく（`lblProgress`） |
| 「2回続けて押しても1回だけ実行される」のテストが、2回実行されて失敗する | 実行がすぐ終わると、2回目のクリックが届く前に1回目が終わり、正しく2回目が実行される | 行の間の待ち時間（`RowDelayMs`）を長くして、2回目のクリックが必ず実行中に届くようにする（`StopTests`） |
| 同じ名前の部品が2つあり、違うタブのものを操作してしまう | UI Automation の AutomationId は WinForms のコントロールの Name で、部品（UserControl）を2つ置くと中身の名前が重なる | 部品の Name（`editorRelease` など）で探してから、その中を探す（`GetInEditor`）。表示していないタブの中身は、UI Automation からは見えない |
| 空のセルの文字が `"(Null)"` になる | DataGridView は、空のセルを UI Automation に「(Null)」という文字で返す | `GetCellText` で `""` にしている |
| テスト中にたまに失敗する | テストが開いたアプリの画面を人が触った（クリックで編集中のセルが確定されるなど） | テスト中は、開いたアプリの画面に触らない |

画面が UI Automation からどう見えているか分からないときは、`DumpTree` で書き出す。

```csharp
File.WriteAllText(@"C:\temp\tree.txt", _app.DumpTree());               // 画面全体
File.WriteAllText(@"C:\temp\combo.txt", _app.DumpTree("cmbProfiles")); // 一部だけ
```

画面を触りながら調べるなら、Windows SDK の Inspect.exe（`C:\Program Files (x86)\Windows Kits\10\bin\<版>\x64\inspect.exe`）も使える。
