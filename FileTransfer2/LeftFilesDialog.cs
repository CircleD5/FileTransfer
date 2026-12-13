using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FileTransfer2
{
    /// <summary>
    /// 取り消しで本番から外れたファイル（リリースの後に増えた・変わったもの）を、残すか消すかを聞く画面。
    /// 一覧（add/modify、元の場所、今の置き場所）と、残すときの移す先を出し、次のどちらかを選んでもらう。
    ///   ・残す：決まった場所（LeftFilesDir\取り消した日時）へ、元のパスの形で移す（移したファイルは、アプリはもう管理しない）
    ///   ・消す：呼び出し元で、元に戻せないことを確認してから消す
    /// 「あとで決める」は置かない（迷ったら「残す」で、何もなくならない）。× もなく、Alt+F4 でも閉じない。
    /// 部品が少ないので、Designer を使わずにここで並べる。最初に選ばれているのは「残す」（Enter で押しても、何もなくならない）。
    /// </summary>
    public class LeftFilesDialog : Form
    {
        /// <summary>選んだこと</summary>
        public LeftFilesChoice Choice { get; private set; }

        /// <summary>
        /// 画面を作る。
        /// </summary>
        /// <param name="leftLines">本番から外れたファイル（1件に1つ。画面では2行。RestorePlan.LeftFileLinesOf）</param>
        /// <param name="destination">残すときの移す先</param>
        public LeftFilesDialog(Messages msg, IList<string> leftLines, string destination)
        {
            Name = "LeftFilesDialog";
            Text = msg.Ui.LeftFilesTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ControlBox = false; // × を出さない（残すか消すかを、必ず選んでもらう）
            ShowInTaskbar = false;
            const int width = 720;
            ClientSize = new Size(width, 360);

            var lblHeader = new Label
            {
                Name = "lblLeftHeader", Text = Messages.Format(msg.Ui.LeftFilesHeader, leftLines.Count, destination),
                Location = new Point(16, 16), Size = new Size(width - 32, 96)
            };
            // 一覧は、パスをコピーできるように、読み取り専用のテキストにする
            var txtLeft = new TextBox
            {
                Name = "txtLeftFiles", Text = string.Join("\r\n", leftLines), Location = new Point(16, 116), Size = new Size(width - 32, 190),
                Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both
            };
            var btnKeep = new Button { Name = "btnKeep", Text = msg.Ui.LeftFilesKeep, Location = new Point(16, 318), Size = new Size(200, 30) };
            btnKeep.Click += (sender, e) => Choose(LeftFilesChoice.Keep);
            // 消すのは元に戻せないので、残すボタンから離し、文字を赤くする
            var btnDelete = new Button { Name = "btnDelete", Text = msg.Ui.LeftFilesDelete, Location = new Point(width - 116, 318), Size = new Size(100, 30), ForeColor = Color.DarkRed };
            btnDelete.Click += (sender, e) => Choose(LeftFilesChoice.Delete);

            Controls.AddRange(new Control[] { lblHeader, txtLeft, btnKeep, btnDelete });
            ActiveControl = btnKeep;
            // ボタン以外（Alt+F4 など）では閉じない
            FormClosing += (sender, e) =>
            {
                if (DialogResult != DialogResult.OK) e.Cancel = true;
            };
        }

        /// <summary>
        /// 残す・消すを選んで閉じる。
        /// </summary>
        private void Choose(LeftFilesChoice choice)
        {
            Choice = choice;
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>
    /// 本番から外れたファイルをどうするか。
    /// </summary>
    public enum LeftFilesChoice
    {
        /// <summary>決まった場所に残す</summary>
        Keep,
        /// <summary>消す</summary>
        Delete,
    }
}
