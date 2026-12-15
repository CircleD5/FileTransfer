using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace FileTransfer2
{
    /// <summary>
    /// 画面やログに出す文言（messages.json の中身）。プロパティ名が messages.json のキーに対応する。
    ///
    /// [JsonObject(ItemRequired = Required.Always)] を付けたクラスは、messages.json に
    /// 1つでも項目が欠けていると読み込み時にエラーになる（起動時に抜けを見つけられる）。
    /// また、プログラムからは _msg.Status.Done のようにプロパティで参照するので、
    /// キー名の打ち間違いはビルド時にエラーになる。
    /// </summary>
    [JsonObject(ItemRequired = Required.Always)]
    public class Messages
    {
        public UiMessages Ui { get; set; }
        public ColumnMessages Column { get; set; }
        public Dictionary<TransferAction, string> Actions { get; set; } // 処理種別の表示名
        public Dictionary<TransferMode, string> Modes { get; set; }     // モードの表示名
        public Dictionary<TransferAction, string> SourceHints { get; set; } // 転送元のセルに出す説明（処理種別ごと）
        public Dictionary<TransferAction, string> DestHints { get; set; }   // 転送先のセルに出す説明（処理種別ごと）
        public StatusMessages Status { get; set; }
        public ProfileMessages Profile { get; set; }
        public AutoRunMessages AutoRun { get; set; }
        public RunMessages Run { get; set; }
        public InputMessages Input { get; set; }
        public TransferMessages Transfer { get; set; }
        public ErrorMessages Error { get; set; }
        public ConfigMessages Config { get; set; } // 設定ファイルの誤りを知らせる文言

        /// <summary>
        /// 文言の {0} {1} に値を埋め込む。
        /// 文言を書き換えたときに {0} の数を間違えても落ちないよう、失敗したら文言をそのまま返す。
        /// </summary>
        public static string Format(string template, params object[] args)
        {
            try { return string.Format(template, args); }
            catch (FormatException) { return template; }
        }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class UiMessages
    {
        public string TitleFormat { get; set; }
        public string DirtyMark { get; set; }
        public string ProfileUnselected { get; set; }
        public string BtnExecuteAll { get; set; }
        public string BtnStop { get; set; }
        public string ProgressFormat { get; set; }
        public string BtnSave { get; set; }
        public string BtnSaveAs { get; set; }
        public string UnsavedBar { get; set; }
        public string BtnDiscardAndLoad { get; set; }
        public string BtnCancelLoad { get; set; }
        public string ChkAutoRun { get; set; }
        public string SaveDialogTitle { get; set; }
        public string SaveDialogFilter { get; set; }
        public string FolderDialogDesc { get; set; }
        public string RunningCannotClose { get; set; }
        public string RunningTitle { get; set; }
        public string TabFileOperation { get; set; }
        public string TabRelease { get; set; }
        public string RestoreLabel { get; set; }
        public string BtnRestore { get; set; }
        public string RestoreConfirm { get; set; }
        public string RestoreConfirmTitle { get; set; }
        public string DeployBackupAuto { get; set; } // 配置の行のバックアップ先（自動）の説明
        public string BtnFinalize { get; set; }
        public string PendingOnClose { get; set; }      // {0} まだ確定していないリリースの件数
        public string PendingOnCloseTitle { get; set; }
        public string FinalizeTitle { get; set; }
        public string FinalizeConfirm { get; set; }    // {0} 件数 {1} バックアップの容量
        public string LeftFilesTitle { get; set; }
        public string LeftFilesHeader { get; set; }       // {0} 本番から外れたファイルの件数 {1} 残すときの移す先
        public string LeftFileLine { get; set; }          // {0} add/modify {1} 元の場所 {2} 今の置き場所
        public string LeftFilesKeep { get; set; }
        public string LeftFilesDelete { get; set; }
        public string LeftFilesDeleteConfirm { get; set; } // {0} 件数
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class ColumnMessages
    {
        public string Action { get; set; }
        public string Source { get; set; }
        public string Dest { get; set; }
        public string Browse { get; set; }
        public string Mode { get; set; }
        public string Date { get; set; }
        public string Status { get; set; }
        public string Up { get; set; }
        public string Down { get; set; }
        public string Exec { get; set; }
        public string Delete { get; set; }
        public string NewVersion { get; set; }     // リリースのタブ：新しい版（配置の転送元）
        public string Target { get; set; }         // リリースのタブ：対象（本番のフォルダ。変わるかもしれない・バックアップされるもの）
        public string BackupLocation { get; set; } // リリースのタブと取り消しの履歴：バックアップ先
        public string ExecutedAt { get; set; }     // 取り消しの履歴：実行日時
        public string Profile { get; set; }        // 取り消しの履歴：プロファイル
        public string RestoreTarget { get; set; }  // 取り消しの履歴：戻す先
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class StatusMessages
    {
        public string Wait { get; set; }
        public string Proc { get; set; }
        public string Done { get; set; }
        public string Err { get; set; }
        public string Unexec { get; set; }
        public string NoChange { get; set; }
        public string UndoNext { get; set; }     // 取り消しの履歴：次に取り消す計画の行
        public string UndoWaiting { get; set; }  // 取り消しの履歴：その後に取り消せる計画の行
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class ProfileMessages
    {
        public string UnsavedWarn { get; set; }
        public string UnsavedTitle { get; set; }
        public string Loaded { get; set; }
        public string Cleared { get; set; }
        public string LoadFailed { get; set; }
        public string OverwriteConfirm { get; set; }
        public string OverwriteTitle { get; set; }
        public string SaveSuccess { get; set; }
        public string SaveError { get; set; }
        public string SaveErrorTitle { get; set; }
        public string RestorePlanSaveError { get; set; }
        public string RestorePlanSaved { get; set; }
        public string RestorePlanUnused { get; set; }
        public string RestorePlanBroken { get; set; }
        public string RestorePlanLoadFailed { get; set; }
        public string RestorePlanCompleted { get; set; }
        public string LeftFilesKept { get; set; }      // {0} 件数 {1} 残す先
        public string LeftFilesDeleted { get; set; }   // {0} 件数
        public string LeftFilesError { get; set; }
        public string LeftFilesDestTooLong { get; set; } // {0} 超える文字数 {1} いちばん長いパス
        public string LeftFilesNoteHeader { get; set; }  // 残す先の 〇〇.txt の1行目（2行目は元の本番のパス）
        public string RestorePlanMoveError { get; set; }
        public string UnsavedProfileName { get; set; }
        public string DefaultNotFound { get; set; }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class AutoRunMessages
    {
        public string Ready { get; set; }
        public string Start { get; set; }
        public string Stop { get; set; }
        public string SkipLock { get; set; }
        public string Detect { get; set; }
        public string Done { get; set; }
        public string Failed { get; set; }
        public string Stopped { get; set; }
        public string LeftRunning { get; set; }
        public string Error { get; set; }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class RunMessages
    {
        public string RunStart { get; set; }
        public string RunEnd { get; set; }
        public string RowStart { get; set; }
        public string RowStartToDest { get; set; }
        public string RowSuccess { get; set; }
        public string RowFailed { get; set; }
        public string RowAbort { get; set; }
        public string StopRequested { get; set; }
        public string Stopped { get; set; }
        public string InputError { get; set; }
        public string Executor { get; set; }
        public string LogsDeleted { get; set; }
        public string LogsDeleteFailed { get; set; }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class InputMessages
    {
        public string ActionInvalid { get; set; }
        public string ActionNotAllowed { get; set; }
        public string SourceEmpty { get; set; }
        public string DestEmpty { get; set; }
        public string NewVersionEmpty { get; set; }     // リリースのタブの列名に合わせた、入力の抜けの知らせ
        public string TargetEmpty { get; set; }
        public string BackupLocationEmpty { get; set; }
        public string ModeInvalid { get; set; }
        public string DateNotAllowed { get; set; }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class TransferMessages
    {
        public string Overwrite { get; set; }
        public string FolderDate { get; set; }
        public string PathEmpty { get; set; }
        public string SourceNotFound { get; set; }
        public string SamePath { get; set; }
        public string Conflict { get; set; }
        public string Avoided { get; set; }
        public string LinkAvoided { get; set; }
        /// <summary>転送元・転送先がリンクを通っているので止めた（{0}=リンクのフォルダ）</summary>
        public string PathThroughLink { get; set; }
        public string SnapshotInUse { get; set; }
        public string SourceMustBeFolder { get; set; }
        public string DeployNoReleaseId { get; set; }
        public string DeployAlreadyDone { get; set; }
        public string DeployBackedUp { get; set; }
        public string DeployKept { get; set; }
        public string CannotModify { get; set; }
        public string BackupSaved { get; set; }
        public string BackupExists { get; set; }
        public string PathTooLong { get; set; }
        public string SnapshotNameConflict { get; set; }
        public string RestoreRolledBack { get; set; }
        public string RestoreNoLeftFiles { get; set; }
        public string RestoreLeftFiles { get; set; }  // {1} 件数 {2} 置き場所
        public string RestoreLeftFile { get; set; }   // {0} 増えた/変わった {1} 元の場所
        public string RestoreLeftMore { get; set; }   // {0} 残りの件数 {1} 一覧のファイル
        public string LeftFileAdded { get; set; }
        public string LeftFileChanged { get; set; }
        public string LeftFileUnknown { get; set; }   // 一覧がない（この機能より前に取り消した・取り消しの途中で落ちた）
        public string RestoreDone { get; set; }
        public string RestoreAlreadyDone { get; set; }
        public string FinalizeDeleted { get; set; }
        public string FinalizeNothing { get; set; }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public class ErrorMessages
    {
        public string GlobalAlert { get; set; }
        public string GlobalDetail { get; set; }
        public string Fatal { get; set; }
        public string FatalTitle { get; set; }
        public string AlreadyRunning { get; set; }
        public string AlreadyRunningTitle { get; set; }
    }

    /// <summary>
    /// 設定ファイルの誤りを知らせる文言。
    /// ※messages.json 自体が読めないときは、この文言も使えないので、.NET や Newtonsoft.Json のエラー文をそのまま出す。
    /// </summary>
    [JsonObject(ItemRequired = Required.Always)]
    public class ConfigMessages
    {
        public string Title { get; set; }
        public string FileNotFound { get; set; }
        public string SettingsInvalid { get; set; }
        public string SectionMissing { get; set; }
        public string PathListInvalid { get; set; }
        public string MessagesMissingKeys { get; set; }
        public string FolderCreateFailed { get; set; }
        /// <summary>設定のパスがリンクを通っている（{0}=設定のパス、{1}=リンクのフォルダ）</summary>
        public string PathThroughLink { get; set; }
    }
}
