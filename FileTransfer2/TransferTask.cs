using System;
using System.Linq;

namespace FileTransfer2
{
    /// <summary>
    /// 計画（一覧・プロファイル）の種類。種類ごとに、使える処理種別とプロファイルの置き場所が決まっている。
    /// 混ぜると戻せない計画ができてしまうので、画面でもタブを分け、1つの計画には1つの種類の処理しか入れない。
    /// </summary>
    public enum PlanKind
    {
        /// <summary>ファイル操作（コピー・移動・削除）。「ファイル操作」タブと自動処理</summary>
        FileOperation,
        /// <summary>リリース（配置・バックアップ）。「リリース」タブ。実行すると取り消し用の計画が自動で作られる</summary>
        Release,
        /// <summary>取り消し用の計画（取り消しだけ）。アプリが作り、「リリース」タブの「取り消す」で実行する（画面では編集できない）</summary>
        Restore,
        /// <summary>確定（バックアップを消す）。「すべて確定」で、取り消し用の計画からアプリが作って実行する（保存はしない）</summary>
        Finalize,
    }

    /// <summary>
    /// 処理1件分の内容。画面の1行、TSV ファイルの1行に対応する。
    /// </summary>
    public class TransferTask
    {
        public static readonly TransferMode[] TransferModes = { TransferMode.FolderAsIs, TransferMode.ExtractContents };
        public static readonly TransferMode[] DeleteModes = { TransferMode.DeleteAll, TransferMode.DeleteKeepParent, TransferMode.DeleteFilesOnly };

        /// <summary>
        /// 計画の種類ごとに使える処理種別（画面のプルダウンの選択肢。並び順もこのとおり）。
        /// </summary>
        public static TransferAction[] ActionsFor(PlanKind kind)
        {
            switch (kind)
            {
                case PlanKind.FileOperation: return new[] { TransferAction.Copy, TransferAction.Move, TransferAction.Delete };
                case PlanKind.Release: return new[] { TransferAction.Deploy, TransferAction.Backup };
                case PlanKind.Restore: return new[] { TransferAction.Restore };
                case PlanKind.Finalize: return new[] { TransferAction.Finalize };
                default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null); // 種類を足したら、ここにも足す
            }
        }

        /// <summary>
        /// 処理種別ごとに選べるモード。
        /// </summary>
        public static TransferMode[] ModesFor(TransferAction action)
        {
            switch (action)
            {
                case TransferAction.Delete: return DeleteModes;
                case TransferAction.Deploy: return new[] { TransferMode.DeployReplace };
                case TransferAction.Backup: return new[] { TransferMode.BackupCopy };
                case TransferAction.Restore: return new[] { TransferMode.RestoreReplace };
                case TransferAction.Finalize: return new[] { TransferMode.FinalizeBackup };
                case TransferAction.Copy:
                case TransferAction.Move:
                case TransferAction.Unknown: // 処理種別をまだ選んでいない行（画面）。実行するときは入力エラーになる
                    return TransferModes;
                default: throw new ArgumentOutOfRangeException(nameof(action), action, null); // 処理種別を足したら、ここにも足す
            }
        }

        /// <summary>
        /// リリース用の処理（配置・バックアップ・取り消し）かどうか。バックアップの場所を決まった名前で管理するので、日付付与は使わない。
        /// </summary>
        public static bool IsReleaseAction(TransferAction action)
        {
            return action == TransferAction.Deploy || action == TransferAction.Backup || action == TransferAction.Restore || action == TransferAction.Finalize;
        }

        /// <summary>処理種別</summary>
        public TransferAction Action { get; set; }
        /// <summary>転送元（入力されたままの文字。前後の " や相対パスを含むことがある）</summary>
        public string Source { get; set; } = "";
        /// <summary>転送先（削除では使わない）</summary>
        public string Destination { get; set; } = "";
        /// <summary>モード（選べるものは処理種別ごとに ModesFor で決まる）</summary>
        public TransferMode Mode { get; set; }
        /// <summary>日付付与（コピー・移動だけで使う）</summary>
        public bool AddDate { get; set; }

        /// <summary>
        /// 入力内容に問題があればエラーの文言を、問題なければ null を返す。
        /// </summary>
        /// <param name="kind">この行が入っている計画の種類（ほかの種類の処理種別は使えない）</param>
        public string Validate(AppConfig config, PlanKind kind)
        {
            if (!ActionsFor(kind).Contains(Action))
            {
                // 知らない処理種別（TSV の書き間違いなど）か、ほかの種類の計画の処理種別（リリースの計画にコピーなど）
                if (Action == TransferAction.Unknown) return config.Msg.Input.ActionInvalid;
                return Messages.Format(config.Msg.Input.ActionNotAllowed, config.Msg.Actions[Action]);
            }
            if (string.IsNullOrWhiteSpace(Source)) return EmptyMessage(config.Msg.Input, true);
            if (Action != TransferAction.Delete && string.IsNullOrWhiteSpace(Destination)) return EmptyMessage(config.Msg.Input, false);
            if (!ModesFor(Action).Contains(Mode)) return config.Msg.Input.ModeInvalid;
            if (IsReleaseAction(Action) && AddDate) return config.Msg.Input.DateNotAllowed;
            return null;
        }

        /// <summary>
        /// 転送元・転送先が空のときの知らせ。リリースのタブは列名が役割の名前（新しい版・対象・バックアップ先）なので、それに合わせる。
        ///   配置：転送元＝新しい版、転送先＝対象
        ///   バックアップ：転送元＝対象、転送先＝バックアップ先
        ///   取り消し：転送元＝バックアップ先、転送先＝対象（戻す先）
        /// </summary>
        private string EmptyMessage(InputMessages input, bool isSource)
        {
            if (Action == TransferAction.Deploy) return isSource ? input.NewVersionEmpty : input.TargetEmpty;
            if (Action == TransferAction.Backup) return isSource ? input.TargetEmpty : input.BackupLocationEmpty;
            if (Action == TransferAction.Restore || Action == TransferAction.Finalize) return isSource ? input.BackupLocationEmpty : input.TargetEmpty;
            return isSource ? input.SourceEmpty : input.DestEmpty;
        }

        /// <summary>
        /// TSV の1行にする。形式：処理種別 TAB 転送元 TAB 転送先 TAB モード TAB 日付付与
        /// 処理種別とモードは enum の名前（Copy, FolderAsIs など）で保存する。
        /// </summary>
        public string ToTsvLine()
        {
            return string.Join("\t", Action, Source, Destination, Mode, AddDate);
        }

        /// <summary>
        /// TSV の1行から TransferTask を作る。列が足りなければ空欄、知らない名前は Unknown として読む
        /// （Unknown は実行するときに入力エラーになる）。
        /// </summary>
        public static TransferTask FromTsvLine(string line)
        {
            string[] cols = line.Split('\t');

            var task = new TransferTask();
            task.Action = ParseEnum(GetColumn(cols, 0), TransferAction.Unknown);
            task.Source = GetColumn(cols, 1);
            task.Destination = GetColumn(cols, 2);
            task.Mode = ParseEnum(GetColumn(cols, 3), TransferMode.Unknown);

            // 日付付与は "True" のときだけ付ける（"False"・空欄・読めない値なら付けない）
            bool addDate;
            if (bool.TryParse(GetColumn(cols, 4), out addDate)) task.AddDate = addDate;
            else task.AddDate = false;

            return task;
        }

        /// <summary>
        /// TSV の1行から、index 番目（0 から数える）の列を取り出す。列が足りない行なら空欄として扱う。
        /// </summary>
        private static string GetColumn(string[] cols, int index)
        {
            if (index < cols.Length) return cols[index];
            return "";
        }

        /// <summary>
        /// enum の名前と完全に一致したときだけ変換する（"1" のような数字や表記ゆれは Unknown 扱い）。
        /// </summary>
        private static T ParseEnum<T>(string text, T unknown) where T : struct
        {
            if (Enum.IsDefined(typeof(T), text)) return (T)Enum.Parse(typeof(T), text);
            return unknown;
        }
    }
}
