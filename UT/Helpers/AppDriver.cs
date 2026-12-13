using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// UI テストからアプリを操作するためのクラス。画面の操作はすべてここに集め、テスト側には書かない。
    ///
    /// ・キーボードやマウスは使わず、UI Automation で値の設定やボタンの実行をする
    ///   （テスト中もほかの作業はできる。ただし、テストが開くアプリの画面に触ると、テストの操作と食い違って失敗することがある）
    /// ・設定ファイル・プロファイル・自動処理・ログのフォルダは一時フォルダに作る（本番のフォルダを汚さない）
    /// ・列は見出しの文言で探し、文言は messages.json から取る（列の追加や文言の変更でテストが壊れない）
    /// ・待ち合わせは「条件がそろうまで待つ」で行い、決め打ちの Sleep はしない
    /// ・一覧・プロファイル・実行ボタンは、タブごとに同じ名前の部品がある。UseTab で選んだタブの部品を操作する（最初は「ファイル操作」）
    /// </summary>
    public class AppDriver : IDisposable
    {
        // テストの DLL（UT\bin\Debug）から見た、アプリの exe の場所
        private static readonly string AppPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\FileTransfer2\bin\Debug\FileTransfer2.exe"));
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private readonly TempConfigFiles _files;
        private readonly UIA3Automation _automation;
        private readonly Application _app;
        private readonly Window _window;
        private string _editorId = "editorFileOperation"; // 操作するタブの一覧の部品（PlanEditor）の名前
        private PlanKind _kind = PlanKind.FileOperation;   // 操作するタブの種類（リリースのタブは列の名前が違う）

        /// <summary>アプリが使っている設定（フォルダの場所や文言）</summary>
        public AppConfig Config { get; }
        /// <summary>アプリが使っている文言（列名やステータスなど、テストで比べる文字に使う）</summary>
        public Messages Msg => Config.Msg;
        /// <summary>テストで使うファイルを置くフォルダ（終了時に消える）</summary>
        public string WorkDir { get; }

        /// <param name="setup">アプリを起動する前に、設定を書き換えたりファイルを置いたりする処理（起動時の動きを確かめるテスト用）</param>
        public AppDriver(Action<TempConfigFiles, Dictionary<string, string>> setup = null)
        {
            _files = new TempConfigFiles();
            var settings = _files.ValidSettings();
            settings["AutoRunIntervalMs"] = "500"; // 自動処理のテストを早く終わらせる
            if (setup != null) setup(_files, settings);
            _files.WriteSettings(settings);
            Config = _files.LoadConfig();
            WorkDir = Path.Combine(_files.Dir, "Work");
            Directory.CreateDirectory(WorkDir);

            _automation = new UIA3Automation();
            _app = Application.Launch(AppPath, $"\"{_files.SettingsPath}\"");
            _window = _app.GetMainWindow(_automation, Timeout);
        }

        #region 画面全体

        /// <summary>画面のタイトル（開いているプロファイル名と未保存の印が出る）</summary>
        public string Title => _window.Title;
        /// <summary>
        /// ログの全文。画面のログ欄と同じ内容が、日付ごとのログファイルにすべて書かれているので、そこから読む。
        /// （画面のログ欄は UI Automation では約4,000文字で切れて読めなくなるため。ScreenLog を参照）
        /// </summary>
        public string Log => ReadLogFiles();

        /// <summary>
        /// 画面のログ欄の文字。UI Automation の制限で、約4,000文字を超えると途中までしか読めない。
        /// 画面に出ていることを確かめたいときだけ使い、ふだんは Log（ログファイルから読む）を使う。
        /// </summary>
        public string ScreenLog => GetById("txtLog").Patterns.Value.Pattern.Value.Value;
        /// <summary>「すべて実行」が押せるか（実行中は押せない）</summary>
        public bool IsExecuteAllEnabled => GetInEditor("btnExecuteAll").IsEnabled;

        /// <summary>
        /// タブを切り替え、これから操作する一覧をそのタブのものにする。
        /// </summary>
        public void UseTab(PlanKind kind)
        {
            string tabName = Msg.Ui.TabFileOperation;
            _editorId = "editorFileOperation";
            _kind = kind;
            if (kind == PlanKind.Release)
            {
                tabName = Msg.Ui.TabRelease;
                _editorId = "editorRelease";
            }
            var tab = Retry.WhileNull(() => _window.FindFirstDescendant(cf => cf.ByControlType(ControlType.TabItem).And(cf.ByName(tabName))), Timeout).Result;
            if (tab == null) throw new InvalidOperationException($"タブ「{tabName}」が見つかりません。");
            tab.Patterns.SelectionItem.Pattern.Select();
            WaitUntil(() => FindInEditor("dgvTasks") != null, $"タブ「{tabName}」に切り替わりませんでした。");
        }

        /// <summary>
        /// 「すべて実行」を押し、一括処理が終わるまで待つ。
        /// </summary>
        public void ExecuteAll()
        {
            int endCount = CountInLog(Msg.Run.RunEnd);
            Invoke(GetInEditor("btnExecuteAll"));
            WaitUntil(() => CountInLog(Msg.Run.RunEnd) > endCount, "実行が終わりませんでした。");
            // 実行が終わった後の片付け（取り消し用の計画の保存など）まで終わると、ボタンが押せるようになる
            WaitUntil(() => IsExecuteAllEnabled, "実行の後の片付けが終わりませんでした。");
        }

        /// <summary>
        /// 「すべて実行」を押すだけで、終わるのを待たない（実行中の画面や「中止」を確かめるとき）。
        /// 終わるのを待つときは WaitForRunEnd を使う。
        /// </summary>
        public void StartExecuteAll() => Invoke(GetInEditor("btnExecuteAll"));

        /// <summary>
        /// ログの「実行が終わりました」が count 回になるまで待つ（StartExecuteAll で始めた実行の終わりを待つ）。
        /// </summary>
        public void WaitForRunEnd(int count)
        {
            WaitUntil(() => CountInLog(Msg.Run.RunEnd) >= count, "実行が終わりませんでした。");
            WaitUntil(() => IsExecuteAllEnabled, "実行の後の片付けが終わりませんでした。");
        }

        /// <summary>「中止」を押す。</summary>
        public void Stop() => Invoke(GetById("btnStop"));
        /// <summary>「中止」が押せるか（実行中だけ押せる）</summary>
        public bool IsStopEnabled => GetById("btnStop").IsEnabled;
        /// <summary>進み具合の表示（「実行中：n / 全件」。実行していないときは空）</summary>
        public string Progress => GetById("lblProgress").Name;
        /// <summary>ログに text が何回出ているか</summary>
        public int CountLog(string text) => CountInLog(text);

        /// <summary>
        /// 「名前を付けて保存」で、指定したパスに保存する。
        /// </summary>
        public void SaveAs(string filePath)
        {
            Invoke(GetInEditor("btnSaveAs"));
            Window dialog = WaitForDialog();
            // ファイル名の入力欄（1001）と「保存」ボタン（1）は Windows 標準ダイアログの決まった ID
            dialog.FindFirstDescendant(cf => cf.ByAutomationId("1001")).Patterns.Value.Pattern.SetValue(filePath);
            Invoke(dialog.FindFirstDescendant(cf => cf.ByAutomationId("1").And(cf.ByControlType(ControlType.Button))));
            WaitUntil(() => _window.ModalWindows.Length == 0, "保存ダイアログが閉じませんでした。");
        }

        /// <summary>
        /// プロファイルをコンボで選ぶ（アプリは選んだらすぐ読み込む）。
        /// 未保存の変更があるときは、読み込まれずに確認の帯が出る（IsUnsavedBarVisible で確かめ、DiscardAndLoad / CancelLoad で答える）。
        /// </summary>
        public void LoadProfile(string name)
        {
            // 選んでもダイアログは出ないので、UI Automation の普通の操作で選んでよい。
            // ただし WinForms のコンボは、ドロップダウンを開いている間しか項目が見えず、
            // FlaUI の ComboBox.Select() では選べないため、「開く → 項目を選ぶ → 閉じる」を自分で行う。
            SelectComboItem(GetInEditor("cmbProfiles"), name);

            // 確認の帯が出るか、タイトルが選んだプロファイル名に変わるまで待つ
            string expectedTitle = Messages.Format(Msg.Ui.TitleFormat, name, "").TrimEnd();
            WaitUntil(() => IsUnsavedBarVisible || Title.StartsWith(expectedTitle), $"プロファイル「{name}」を読み込めませんでした。");
        }

        /// <summary>
        /// コンボの項目を選ぶ。WinForms のコンボは、ドロップダウンを開いている間しか項目が見えず、
        /// FlaUI の ComboBox.Select() では選べないため、「開く → 項目を選ぶ → 閉じる」を自分で行う。
        /// </summary>
        private void SelectComboItem(AutomationElement combo, string name)
        {
            combo.Patterns.ExpandCollapse.Pattern.Expand();
            var item = Retry.WhileNull(() => combo.FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem).And(cf.ByName(name))), Timeout).Result;
            if (item == null) throw new InvalidOperationException($"「{name}」が一覧にありません。");
            item.Patterns.SelectionItem.Pattern.Select();
            combo.Patterns.ExpandCollapse.Pattern.Collapse();
        }

        /// <summary>
        /// コンボの項目の名前を全部返す（ドロップダウンを開いて読み、閉じる）。
        /// </summary>
        private string[] ComboItems(AutomationElement combo)
        {
            combo.Patterns.ExpandCollapse.Pattern.Expand();
            string[] names = combo.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)).Select(item => item.Name).ToArray();
            combo.Patterns.ExpandCollapse.Pattern.Collapse();
            return names;
        }

        /// <summary>今のタブのプロファイルのコンボにある名前（先頭は「未選択」）</summary>
        public string[] ProfileNames => ComboItems(GetInEditor("cmbProfiles"));

        /// <summary>未保存の確認の帯が出ているか（隠れているときは画面の要素として見つからない）</summary>
        public bool IsUnsavedBarVisible => FindInEditor("lblUnsaved") != null;

        /// <summary>未保存の確認の帯の文言</summary>
        public string UnsavedBarText => GetInEditor("lblUnsaved").Name;

        /// <summary>確認の帯の「破棄して読み込む」を押し、帯が消えるまで待つ。</summary>
        public void DiscardAndLoad()
        {
            Invoke(GetInEditor("btnDiscardAndLoad"));
            WaitUntil(() => !IsUnsavedBarVisible, "確認の帯が消えませんでした。");
        }

        /// <summary>確認の帯の「キャンセル」を押し、帯が消えるまで待つ。</summary>
        public void CancelLoad()
        {
            Invoke(GetInEditor("btnCancelLoad"));
            WaitUntil(() => !IsUnsavedBarVisible, "確認の帯が消えませんでした。");
        }

        /// <summary>「自動処理」にチェックが入っているか</summary>
        public bool IsAutoRunOn => GetById("chkAutoRun").Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;

        /// <summary>
        /// 「自動処理」のチェックを入れる（on が true）・外す。
        /// </summary>
        public void SetAutoRun(bool on)
        {
            var check = GetById("chkAutoRun");
            WaitUntil(() => check.IsEnabled, "自動処理のチェックボックスが操作できません。");
            var toggle = check.Patterns.Toggle.Pattern;
            if ((toggle.ToggleState.Value == ToggleState.On) != on) toggle.Toggle();
        }

        /// <summary>
        /// 「上書き保存」を押し、上書きの確認に「はい」で答える。
        /// </summary>
        public void Save()
        {
            Invoke(GetInEditor("btnSave"));
            AnswerDialog(yes: true);
        }

        /// <summary>
        /// 表示中の「OK」だけのメッセージボックスを閉じる。
        /// </summary>
        public void CloseDialog()
        {
            Window dialog = WaitForDialog();
            // 「OK」だけのメッセージボックスでは、OK ボタンの ID は 2（Windows 標準の決まり）
            Invoke(dialog.FindFirstDescendant(cf => cf.ByAutomationId("2")));
            WaitUntil(() => _window.ModalWindows.Length == 0, "ダイアログが閉じませんでした。");
        }

        /// <summary>
        /// 表示中のダイアログ（メッセージボックス）の本文を返す。
        /// </summary>
        public string DialogText()
        {
            return string.Join("\n", WaitForDialog().FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(e => e.Name));
        }

        /// <summary>
        /// 表示中のダイアログのボタンを押す。yes = true で「はい」、false で「いいえ」。
        /// </summary>
        public void AnswerDialog(bool yes)
        {
            Window dialog = WaitForDialog();
            // 「はい」（6）と「いいえ」（7）は Windows 標準メッセージボックスの決まった ID
            string buttonId = yes ? "6" : "7";
            Invoke(dialog.FindFirstDescendant(cf => cf.ByAutomationId(buttonId)));
            WaitUntil(() => _window.ModalWindows.Length == 0, "ダイアログが閉じませんでした。");
        }

        #endregion

        #region 一覧（グリッド）

        /// <summary>
        /// 一覧の行数（一番下の新規入力用の行は数えない）。
        /// </summary>
        public int RowCount => GetGridRows(GetGrid()).Length - 2; // 見出しの行と新規入力用の行を除く

        /// <summary>今のタブの一覧に、この見出しの列が出ているか（隠した列は画面の要素として見つからない）</summary>
        public bool HasColumn(string column) => GetGridRows(GetGrid())[0].FindAllChildren().Any(header => header.Name == column);

        /// <summary>
        /// 1行分を入力する。row は 0 から数える。新規入力用の行に入力すると、その下に次の新規入力用の行ができる。
        /// </summary>
        public void SetRow(int row, TransferAction action, string source, string dest = null, TransferMode? mode = null)
        {
            if (_kind == PlanKind.Release)
            {
                // リリースのタブは、列が役割の名前（新しい版・対象・バックアップ先）。転送元・転送先を、行の種類に合わせて入れる
                // 先に入力できる列に入力して、新規入力用の行を普通の行にしてから（初期値の処理種別＝配置が入る）、処理種別を選ぶ
                if (action == TransferAction.Backup)
                {
                    SetText(row, Msg.Column.Target, source);
                    SetCombo(row, Msg.Column.Action, Msg.Actions[action]);
                    if (dest != null) SetText(row, Msg.Column.BackupLocation, dest);
                }
                else
                {
                    SetText(row, Msg.Column.NewVersion, source);
                    SetCombo(row, Msg.Column.Action, Msg.Actions[action]);
                    if (dest != null) SetText(row, Msg.Column.Target, dest);
                }
                return;
            }
            SetText(row, Msg.Column.Source, source);
            SetCombo(row, Msg.Column.Action, Msg.Actions[action]);
            if (dest != null) SetText(row, Msg.Column.Dest, dest);
            if (mode != null) SetCombo(row, Msg.Column.Mode, Msg.Modes[mode.Value]);
        }

        /// <summary>
        /// テキストのセルに入力する。
        /// </summary>
        public void SetText(int row, string column, string text)
        {
            // セルを編集状態にしてから、表示された入力欄に値を入れる（人が入力したときと同じ流れになる）
            GetCell(row, column).Patterns.LegacyIAccessible.Pattern.DoDefaultAction();
            var editor = Retry.WhileNull(() => GetCell(row, column).FindFirstChild(cf => cf.ByControlType(ControlType.Edit)), Timeout).Result;
            if (editor == null) throw new InvalidOperationException($"{row}行目の「{column}」が編集できません。");
            editor.Patterns.Value.Pattern.SetValue(text);
            EndEdit(row);
        }

        /// <summary>
        /// プルダウンのセルで、表示名を指定して選ぶ。
        /// </summary>
        public void SetCombo(int row, string column, string displayText)
        {
            GetCell(row, column).Patterns.Value.Pattern.SetValue(displayText);
        }

        public string GetText(int row, string column) => GetCellText(GetCell(row, column));
        public string GetStatus(int row) => GetText(row, Msg.Column.Status);
        public bool IsReadOnly(int row, string column) => GetCell(row, column).Patterns.Value.Pattern.IsReadOnly.Value;

        /// <summary>
        /// 行の中のボタン（個別実行・削除・上・下）を押す。
        /// </summary>
        public void ClickRowButton(int row, string column) => Invoke(GetCell(row, column));

        /// <summary>
        /// 行の「個別実行」を押し、結果（完了・エラー）が出るまで待つ。
        /// </summary>
        public void ExecuteRow(int row)
        {
            ClickRowButton(row, Msg.Column.Exec);
            WaitUntil(() => IsExecuteAllEnabled && GetStatus(row) != Msg.Status.Proc && GetStatus(row) != Msg.Status.Wait, "個別実行が終わりませんでした。");
        }

        #endregion

        #region 取り消す（リリースのタブ）

        /// <summary>取り消しの履歴の行数（見るだけの一覧なので、新規入力用の行はない）</summary>
        public int HistoryRowCount => GetGridRows(GetById("dgvRestore")).Length - 1;

        /// <summary>取り消しの履歴の、行と列（見出し）を指定したセルの文字</summary>
        public string GetHistoryText(int row, string column) => GetCellText(GetCell(GetById("dgvRestore"), row, column));

        /// <summary>取り消しの履歴の、行のステータス</summary>
        public string GetHistoryStatus(int row) => GetHistoryText(row, Msg.Column.Status);

        /// <summary>取り消しの履歴の、全部の行のステータス</summary>
        public string[] HistoryStatuses => Enumerable.Range(0, HistoryRowCount).Select(GetHistoryStatus).ToArray();

        /// <summary>
        /// アプリを閉じようとする（右上の × と同じ）。確認が出たら、AnswerDialog で答える。
        /// </summary>
        public void RequestClose() => NativeMethods.PostMessage(_window.Properties.NativeWindowHandle.Value, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        /// <summary>アプリが終了したか</summary>
        public bool HasExited => _app.HasExited;

        /// <summary>
        /// 閉じるときの確認に答える。「はい」ならアプリが終了するまで待つ（終了するので、ダイアログが閉じるのは待たない）。
        /// 確認の文を返す。
        /// </summary>
        public string AnswerCloseDialog(bool yes)
        {
            Window dialog = WaitForDialog();
            string text = string.Join("\n", dialog.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name));
            if (!yes)
            {
                AnswerDialog(false);
                return text;
            }
            Invoke(dialog.FindFirstDescendant(cf => cf.ByAutomationId("6"))); // 「はい」
            WaitUntil(() => _app.HasExited, "アプリが終了しませんでした。");
            return text;
        }

        /// <summary>「すべて確定」が押せるか</summary>
        public bool IsFinalizeEnabled => GetById("btnFinalize").IsEnabled;

        /// <summary>
        /// 「すべて確定」を押し、確認に答える。「はい」なら、実行と履歴の作り直しが終わるまで待つ。確認の文（件数・容量）を返す。
        /// </summary>
        public string Finalize(bool yes = true)
        {
            int endCount = CountInLog(Msg.Run.RunEnd);
            Invoke(GetById("btnFinalize"));
            string message = AnswerDialogWithText(yes);
            if (!yes) return message;

            WaitUntil(() => CountInLog(Msg.Run.RunEnd) > endCount, "確定が終わりませんでした。");
            WaitForHistoryRefreshed("確定した後の履歴の作り直しが終わりませんでした。");
            return message;
        }

        /// <summary>
        /// 本番から外れたファイルを残すか消すかを聞く画面に答える。画面の一覧と、見出し（移す先を含む）の文を返す。
        ///   ・delete でなければ：残す。移し終わったことがログに出るまで待つ
        ///   ・delete なら：消す。確認に confirmDelete で答える。「はい」なら消し終わるまで、「いいえ」なら画面がもう一度出るまで待つ
        /// </summary>
        public string AnswerLeftFiles(bool delete = false, bool confirmDelete = true)
        {
            Window dialog = WaitForDialog();
            string text = dialog.FindFirstDescendant(cf => cf.ByAutomationId("lblLeftHeader")).Name + "\n"
                        + dialog.FindFirstDescendant(cf => cf.ByAutomationId("txtLeftFiles")).Patterns.Value.Pattern.Value.Value;
            int answered = CountInLogFormat(Msg.Profile.LeftFilesKept) + CountInLogFormat(Msg.Profile.LeftFilesDeleted);

            if (!delete)
            {
                Invoke(dialog.FindFirstDescendant(cf => cf.ByAutomationId("btnKeep")));
            }
            else
            {
                Invoke(dialog.FindFirstDescendant(cf => cf.ByAutomationId("btnDelete")));
                // 残す・消すの画面が閉じて、消す確認（MessageBox）が出るまで待つ
                WaitUntil(() => _window.ModalWindows.Length == 1 && _window.ModalWindows[0].FindFirstDescendant(cf => cf.ByAutomationId("btnKeep")) == null,
                          "消す確認が出ませんでした。");
                Window confirm = _window.ModalWindows[0];
                Invoke(confirm.FindFirstDescendant(cf => cf.ByAutomationId(confirmDelete ? "6" : "7")));
                if (!confirmDelete)
                {
                    // 「いいえ」なら、残すか消すかの画面がもう一度出る
                    WaitUntil(() => _window.ModalWindows.Length == 1 && _window.ModalWindows[0].FindFirstDescendant(cf => cf.ByAutomationId("btnKeep")) != null,
                              "残すか消すかの画面が、もう一度出ませんでした。");
                    return text;
                }
            }
            WaitUntil(() => _window.ModalWindows.Length == 0, "本番から外れたファイルの画面が閉じませんでした。");
            WaitUntil(() => CountInLogFormat(Msg.Profile.LeftFilesKept) + CountInLogFormat(Msg.Profile.LeftFilesDeleted) > answered,
                      "本番から外れたファイルの扱いが終わりませんでした。");
            return text;
        }

        /// <summary>「いちばん新しいリリースを取り消す」が押せるか</summary>
        public bool IsRestoreEnabled => GetById("btnRestore").IsEnabled;

        /// <summary>
        /// 「いちばん新しいリリースを取り消す」を押し、確認に答える。「はい」なら、実行が終わるまで待つ。
        /// 全部取り消せたら履歴が作り直される（実行中のステータスが消える）ので、それも待つ。失敗したときは作り直されない。
        /// </summary>
        public void Restore(bool yes = true)
        {
            int endCount = CountInLog(Msg.Run.RunEnd);
            Invoke(GetById("btnRestore"));
            AnswerDialog(yes);
            if (!yes) return;
            WaitUntil(() => CountInLog(Msg.Run.RunEnd) > endCount, "取り消しが終わりませんでした。");
            WaitForHistoryRefreshed("取り消した後の履歴の作り直しが終わりませんでした。");
        }

        /// <summary>
        /// 取り消しの履歴が作り直されるのを待つ（実行中のステータスが消え、履歴のステータスだけになる。失敗したときは作り直されないので、エラーが出たら待つのをやめる）。
        /// </summary>
        private void WaitForHistoryRefreshed(string timeoutMessage)
        {
            var historyStatuses = new[] { Msg.Status.UndoNext, Msg.Status.UndoWaiting };
            WaitUntil(() =>
            {
                string[] statuses = HistoryStatuses;
                return statuses.Contains(Msg.Status.Err) || statuses.All(status => historyStatuses.Contains(status));
            }, timeoutMessage);
        }

        #endregion

        #region 調査用

        /// <summary>
        /// 画面の要素ツリー（UI Automation からどう見えているか）を文字列にする。テストがうまく動かないときの調査用。
        ///
        /// 1行に1要素で「種類 Name="表示名" Id="AutomationId" [使える操作(パターン)]」を、親子関係を字下げで表す。
        ///   例）ComboBox Name="A" Id="cmbProfiles" [ExpandCollapse,Value,LegacyIAccessible]
        ///       → Selection が無いので「選択中の項目」は Value で読む必要がある、と分かる
        ///
        /// 使い方：調べたい場所に一時的に次の1行を入れてテストを実行し、出力されたファイルを見る。
        ///   File.WriteAllText(@"C:\temp\tree.txt", _app.DumpTree());
        /// 一部だけ見たいときは、その要素を渡す（例：ドロップダウンを開いた状態のコンボだけ）。
        ///   File.WriteAllText(@"C:\temp\combo.txt", _app.DumpTree("cmbProfiles"));
        /// ※ 画面全体だと一覧の行数に比例して時間がかかる。調査が終わったら呼び出しは消しておく。
        /// </summary>
        /// <param name="automationId">この ID の要素から下だけを書き出す。省略すると画面全体。</param>
        public string DumpTree(string automationId = null)
        {
            // ID を省略したときは、画面全体を書き出す
            AutomationElement root;
            if (automationId == null) root = _window;
            else root = GetById(automationId);
            var sb = new StringBuilder();
            DumpElement(root, 0, sb);
            return sb.ToString();
        }

        /// <summary>
        /// 要素1つを1行に書き出し、子の要素も字下げして書き出す（DumpTree から呼ぶ）。
        /// </summary>
        private static void DumpElement(AutomationElement element, int depth, StringBuilder sb)
        {
            // 種類や名前を持たない要素もあるので、取れない値は空として書き出す（調査用なので途中で止めない）
            var props = element.Properties;
            string patterns;
            try { patterns = string.Join(",", element.GetSupportedPatterns().Select(p => p.Name)); }
            catch (Exception) { patterns = "?"; }
            sb.AppendLine($"{new string(' ', depth * 2)}{props.ControlType.ValueOrDefault} Name=\"{props.Name.ValueOrDefault}\" Id=\"{props.AutomationId.ValueOrDefault}\" [{patterns}]");
            foreach (var child in element.FindAllChildren())
            {
                DumpElement(child, depth + 1, sb);
            }
        }

        #endregion

        #region 共通の部品

        /// <summary>
        /// 条件がそろうまで待つ。時間内にそろわなければテスト失敗にする。
        /// </summary>
        public void WaitUntil(Func<bool> condition, string failMessage)
        {
            bool ok = Retry.WhileFalse(() =>
            {
                try { return condition(); }
                catch (Exception) { return false; } // 画面の更新中で要素が取れないときは、もう一度試す
            }, Timeout).Result;
            if (!ok) throw new TimeoutException(failMessage);
        }

        /// <summary>
        /// AutomationId（WinForms ではコントロールの Name）で要素を探す。見つかるまで少し待ち、見つからなければ例外。
        /// </summary>
        private AutomationElement GetById(string automationId)
        {
            var element = Retry.WhileNull(() => _window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)), Timeout).Result;
            if (element == null) throw new InvalidOperationException($"画面に「{automationId}」が見つかりません。");
            return element;
        }

        /// <summary>
        /// 今この瞬間に画面にある要素を探す（待たない）。見つからなければ null。
        /// </summary>
        private AutomationElement FindById(string automationId) => _window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));

        /// <summary>
        /// 今のタブの一覧の部品（PlanEditor）の中で、AutomationId で要素を探す。見つかるまで少し待ち、見つからなければ例外。
        /// </summary>
        private AutomationElement GetInEditor(string automationId)
        {
            var element = Retry.WhileNull(() => FindInEditor(automationId), Timeout).Result;
            if (element == null) throw new InvalidOperationException($"一覧の部品「{_editorId}」に「{automationId}」が見つかりません。");
            return element;
        }

        /// <summary>
        /// 今のタブの一覧の部品の中で、今この瞬間にある要素を探す（待たない）。見つからなければ null。
        /// </summary>
        private AutomationElement FindInEditor(string automationId)
        {
            AutomationElement editor = FindById(_editorId);
            if (editor == null) return null;
            return editor.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
        }

        private AutomationElement GetGrid() => GetInEditor("dgvTasks");

        /// <summary>セルの文字</summary>
        private static string GetCellText(AutomationElement cell)
        {
            // 空のセルは、UI Automation では「(Null)」という文字で読める（DataGridView がそう返す）。画面では空なので "" にする
            string text = cell.Patterns.Value.Pattern.Value.Value;
            if (text == "(Null)") return "";
            return text;
        }

        /// <summary>
        /// 一覧の行を「見出しの行, 1行目, 2行目, …, 新規入力用の行」の順で返す。
        /// 行が多くて画面に入りきらないと、スクロールバーも一覧の子要素として先頭に入ってくるので、それを除く。
        /// （画面の外の行も要素としては全部あるので、スクロールしなくても読み書きできる）
        /// </summary>
        private static AutomationElement[] GetGridRows(AutomationElement grid)
        {
            // 一覧の行は ControlType を持たない（そのまま読むと例外になる）ので、取れないときは既定値として扱う
            return grid.FindAllChildren()
                            .Where(child => child.Properties.ControlType.ValueOrDefault != ControlType.ScrollBar)
                            .ToArray();
        }

        /// <summary>
        /// セルを探す。グリッドの子要素は「見出しの行, 1行目, 2行目, …」の順に並び、
        /// 各行の子要素は「行見出し, 1列目, 2列目, …」の順に並んでいる。
        /// </summary>
        private AutomationElement GetCell(int row, string column) => GetCell(GetGrid(), row, column);

        /// <summary>
        /// 指定した一覧（grid）のセルを探す。
        /// </summary>
        private AutomationElement GetCell(AutomationElement grid, int row, string column)
        {
            var cell = Retry.WhileNull(() =>
            {
                var rows = GetGridRows(grid);
                if (rows.Length <= row + 1) return null; // その行がまだない

                int col = Array.FindIndex(rows[0].FindAllChildren(), header => header.Name == column);
                var cells = rows[row + 1].FindAllChildren();
                if (col < 0 || col >= cells.Length) return null; // その列が見つからない

                return cells[col];
            }, Timeout).Result;
            if (cell == null) throw new InvalidOperationException($"{row}行目の「{column}」セルが見つかりません。");
            return cell;
        }

        /// <summary>
        /// 編集中のセルを確定する（同じ行の読み取り専用セルへ移動させる）。
        /// </summary>
        private void EndEdit(int row)
        {
            GetCell(row, Msg.Column.Status).Patterns.LegacyIAccessible.Pattern.DoDefaultAction();
        }

        /// <summary>
        /// ボタンを押す。
        /// UI Automation の Invoke は、押した結果ダイアログが開くと閉じるまで戻らず、その間ほかの操作もできなくなる。
        /// そのため、ウィンドウを持つボタンは「クリックしたという通知（BM_CLICK）」を投げるだけにする。
        /// 一覧の中のボタンのようにウィンドウを持たないものは Invoke で押す。
        /// </summary>
        private static void Invoke(AutomationElement element)
        {
            IntPtr hwnd = element.Properties.NativeWindowHandle.ValueOrDefault;
            if (hwnd != IntPtr.Zero)
                NativeMethods.PostMessage(hwnd, NativeMethods.BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            else
                element.Patterns.Invoke.Pattern.Invoke();
        }

        /// <summary>
        /// 【学習用・今は未使用】コンボの選択変更をきっかけにダイアログが開く画面を操作するための部品。
        ///
        /// このアプリは「コンボで選ぶ → ボタンで確定」の作りなので、今は使っていない。
        /// 選択変更で即ダイアログが出る画面ができた場合は、FlaUI の Select() だとダイアログが閉じるまで
        /// 戻らなくなる（Invoke と同じ問題）ため、この方法で「選択が変わった」という通知を投げるだけにする。
        ///
        /// 仕組み：
        ///   1. CB_SETCURSEL で選択位置だけを変える（これだけではアプリの SelectedIndexChanged は起きない）
        ///   2. 親ウィンドウへ WM_COMMAND（CBN_SELCHANGE）を投げ、人が選んだときと同じ通知を届ける
        ///
        /// 注意（実際にハマった点）：
        ///   WM_COMMAND の wParam は「上位16ビット＝通知の種類、下位16ビット＝コントロールID」を1つの数値に詰めたもの。
        ///   WinForms はコントロールIDにウィンドウハンドルの値（例：0x3A0F30）を使っていて16ビットに収まらないため、
        ///   そのまま (CBN_SELCHANGE << 16) | id とすると、はみ出した部分が上位16ビットに混ざって通知の種類が
        ///   1 ではなく 0x3B（59）になり、アプリに無視される（エラーも出ない）。
        ///   → id を & 0xFFFF で下位16ビットに切り詰めてから合成する。
        ///   （WinForms は通知元を lParam のハンドルで判断するので、ID を切り詰めても問題ない）
        /// </summary>
        public static void SelectComboItemWithNotification(AutomationElement combo, string itemText)
        {
            IntPtr hwnd = combo.Properties.NativeWindowHandle.Value;
            int index = (int)NativeMethods.SendMessage(hwnd, NativeMethods.CB_FINDSTRINGEXACT, new IntPtr(-1), itemText);
            if (index < 0) throw new InvalidOperationException($"「{itemText}」が一覧にありません。");

            NativeMethods.SendMessage(hwnd, NativeMethods.CB_SETCURSEL, new IntPtr(index), null);
            IntPtr wParam = new IntPtr((NativeMethods.CBN_SELCHANGE << 16) | (NativeMethods.GetDlgCtrlID(hwnd) & 0xFFFF));
            NativeMethods.PostMessage(NativeMethods.GetParent(hwnd), NativeMethods.WM_COMMAND, wParam, hwnd);
        }

        private static class NativeMethods
        {
            public const uint BM_CLICK = 0x00F5;
            public const uint WM_COMMAND = 0x0111;
            public const uint WM_CLOSE = 0x0010;
            public const uint CB_SETCURSEL = 0x014E;
            public const uint CB_FINDSTRINGEXACT = 0x0158;
            public const int CBN_SELCHANGE = 1;

            [DllImport("user32.dll")]
            public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

            [DllImport("user32.dll")]
            public static extern int GetDlgCtrlID(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern IntPtr GetParent(IntPtr hWnd);
        }

        /// <summary>
        /// メッセージボックスなどのダイアログが出るまで待ち、それを返す。
        /// </summary>
        private Window WaitForDialog()
        {
            var dialog = Retry.WhileNull(() => _window.ModalWindows.FirstOrDefault(), Timeout, ignoreException: true).Result;
            if (dialog == null) throw new TimeoutException("ダイアログが表示されませんでした。");
            return dialog;
        }

        private int CountInLog(string text) => Regex.Matches(Log, Regex.Escape(text)).Count;

        /// <summary>{0} などの入る文言が、ログに何回出たか（{0} などは何でもよいとして数える）。</summary>
        private int CountInLogFormat(string format)
        {
            string pattern = Regex.Replace(Regex.Escape(format), @"\\\{\d+}", ".*?");
            return Regex.Matches(Log, pattern).Count;
        }

        /// <summary>
        /// いま出ている確認（MessageBox）の文を読んでから、「はい」「いいえ」で答える。閉じるまで待つ。
        /// </summary>
        private string AnswerDialogWithText(bool yes)
        {
            Window dialog = WaitForDialog();
            string text = string.Join("\n", dialog.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name));
            AnswerDialog(yes);
            return text;
        }

        /// <summary>
        /// 日付ごとのログファイル（yyyyMMdd.log）を古い順に読んでつなげる（テストが日付をまたいでも全部読めるように）。
        /// アプリが書き込んでいる最中でも読めるよう、ほかのプログラムとの共有を許可して開く。
        /// </summary>
        private string ReadLogFiles()
        {
            if (!Directory.Exists(Config.LogDir)) return "";

            var sb = new StringBuilder();
            foreach (string file in Directory.GetFiles(Config.LogDir, "????????.log").OrderBy(name => name))
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    sb.Append(reader.ReadToEnd());
                }
            }
            return sb.ToString();
        }

        #endregion

        /// <summary>
        /// テストの後始末：アプリを強制終了し、一時フォルダを消す。
        /// </summary>
        public void Dispose()
        {
            // 未保存の確認などで終了が止まらないよう、テストの後始末では強制終了する
            try
            {
                using (var process = Process.GetProcessById(_app.ProcessId))
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
            }
            catch (ArgumentException) { } // すでに終了している
            _automation.Dispose();
            _files.Dispose();
        }
    }
}
