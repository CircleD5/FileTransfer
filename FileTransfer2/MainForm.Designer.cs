namespace FileTransfer2
{
    partial class MainForm
    {
        /// <summary>
        /// 必要なデザイナー変数です。
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// 使用中のリソースをすべてクリーンアップします。
        /// </summary>
        /// <param name="disposing">マネージド リソースを破棄する場合は true を指定し、その他の場合は false を指定します。</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows フォーム デザイナーで生成されたコード

        /// <summary>
        /// デザイナー サポートに必要なメソッドです。このメソッドの内容を
        /// コード エディターで変更しないでください。
        /// </summary>
        private void InitializeComponent()
        {
            this.btnStop = new System.Windows.Forms.Button();
            this.lblProgress = new System.Windows.Forms.Label();
            this.tabMain = new System.Windows.Forms.TabControl();
            this.tabFileOperation = new System.Windows.Forms.TabPage();
            this.chkAutoRun = new System.Windows.Forms.CheckBox();
            this.editorFileOperation = new FileTransfer2.PlanEditor();
            this.tabRelease = new System.Windows.Forms.TabPage();
            this.editorRelease = new FileTransfer2.PlanEditor();
            this.lblRestore = new System.Windows.Forms.Label();
            this.btnRestore = new System.Windows.Forms.Button();
            this.btnFinalize = new System.Windows.Forms.Button();
            this.dgvRestore = new System.Windows.Forms.DataGridView();
            this.txtLog = new System.Windows.Forms.TextBox();
            this.tabMain.SuspendLayout();
            this.tabFileOperation.SuspendLayout();
            this.tabRelease.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgvRestore)).BeginInit();
            this.SuspendLayout();
            //
            // btnStop（実行中だけ押せる。今の行が終わったら止める。どのタブ・自動処理の実行にも効く）
            //
            this.btnStop.Enabled = false;
            this.btnStop.Location = new System.Drawing.Point(12, 8);
            this.btnStop.Name = "btnStop";
            this.btnStop.Size = new System.Drawing.Size(60, 24);
            this.btnStop.TabIndex = 0;
            this.btnStop.Text = "中止";
            this.btnStop.UseVisualStyleBackColor = true;
            //
            // lblProgress（実行中の進み具合「n / 全件」）
            //
            this.lblProgress.Location = new System.Drawing.Point(84, 14);
            this.lblProgress.Name = "lblProgress";
            this.lblProgress.Size = new System.Drawing.Size(300, 12);
            this.lblProgress.TabIndex = 1;
            //
            // tabMain（ファイル操作とリリースを、タブで分ける）
            //
            this.tabMain.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom)
            | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.tabMain.Controls.Add(this.tabFileOperation);
            this.tabMain.Controls.Add(this.tabRelease);
            this.tabMain.Location = new System.Drawing.Point(12, 38);
            this.tabMain.Name = "tabMain";
            this.tabMain.SelectedIndex = 0;
            this.tabMain.Size = new System.Drawing.Size(1258, 440);
            this.tabMain.TabIndex = 2;
            //
            // tabFileOperation
            //
            this.tabFileOperation.Controls.Add(this.editorFileOperation);
            this.tabFileOperation.Controls.Add(this.chkAutoRun);
            this.tabFileOperation.Location = new System.Drawing.Point(4, 22);
            this.tabFileOperation.Name = "tabFileOperation";
            this.tabFileOperation.Size = new System.Drawing.Size(1250, 414);
            this.tabFileOperation.TabIndex = 0;
            this.tabFileOperation.Text = "ファイル操作";
            this.tabFileOperation.UseVisualStyleBackColor = true;
            //
            // chkAutoRun（自動処理はファイル操作だけ）
            //
            this.chkAutoRun.AutoSize = true;
            this.chkAutoRun.Location = new System.Drawing.Point(10, 8);
            this.chkAutoRun.Name = "chkAutoRun";
            this.chkAutoRun.Size = new System.Drawing.Size(72, 16);
            this.chkAutoRun.TabIndex = 0;
            this.chkAutoRun.Text = "自動処理";
            this.chkAutoRun.UseVisualStyleBackColor = true;
            //
            // editorFileOperation
            //
            this.editorFileOperation.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom)
            | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.editorFileOperation.Location = new System.Drawing.Point(0, 28);
            this.editorFileOperation.Name = "editorFileOperation";
            this.editorFileOperation.Size = new System.Drawing.Size(1250, 386);
            this.editorFileOperation.TabIndex = 1;
            //
            // tabRelease
            //
            this.tabRelease.Controls.Add(this.dgvRestore);
            this.tabRelease.Controls.Add(this.btnRestore);
            this.tabRelease.Controls.Add(this.btnFinalize);
            this.tabRelease.Controls.Add(this.lblRestore);
            this.tabRelease.Controls.Add(this.editorRelease);
            this.tabRelease.Location = new System.Drawing.Point(4, 22);
            this.tabRelease.Name = "tabRelease";
            this.tabRelease.Size = new System.Drawing.Size(1250, 414);
            this.tabRelease.TabIndex = 1;
            this.tabRelease.Text = "リリース";
            this.tabRelease.UseVisualStyleBackColor = true;
            //
            // editorRelease
            //
            this.editorRelease.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.editorRelease.Location = new System.Drawing.Point(0, 0);
            this.editorRelease.Name = "editorRelease";
            this.editorRelease.Size = new System.Drawing.Size(1250, 226);
            this.editorRelease.TabIndex = 0;
            //
            // lblRestore
            //
            this.lblRestore.AutoSize = true;
            this.lblRestore.Location = new System.Drawing.Point(8, 234);
            this.lblRestore.Name = "lblRestore";
            this.lblRestore.Size = new System.Drawing.Size(0, 12);
            this.lblRestore.TabIndex = 1;
            //
            // btnRestore
            //
            this.btnRestore.Location = new System.Drawing.Point(8, 252);
            this.btnRestore.Name = "btnRestore";
            this.btnRestore.Size = new System.Drawing.Size(240, 24);
            this.btnRestore.TabIndex = 2;
            this.btnRestore.Text = "いちばん新しいリリースを取り消す";
            this.btnRestore.UseVisualStyleBackColor = true;
            //
            // btnFinalize（すべて確定。バックアップを消して、もう取り消さないことにする）
            // 「取り消す」と押し間違えないよう、右端に離し、文字を赤くする（元に戻せない操作なので）
            //
            this.btnFinalize.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right)));
            this.btnFinalize.ForeColor = System.Drawing.Color.DarkRed;
            this.btnFinalize.Location = new System.Drawing.Point(1002, 252);
            this.btnFinalize.Name = "btnFinalize";
            this.btnFinalize.Size = new System.Drawing.Size(240, 24);
            this.btnFinalize.TabIndex = 4;
            this.btnFinalize.Text = "すべて確定（バックアップを消す）";
            this.btnFinalize.UseVisualStyleBackColor = true;
            //
            // dgvRestore（取り消しの履歴。新しいものが上。見るだけで、編集はできない）
            //
            this.dgvRestore.AllowUserToAddRows = false;
            this.dgvRestore.AllowUserToDeleteRows = false;
            this.dgvRestore.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom)
            | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.dgvRestore.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.dgvRestore.Location = new System.Drawing.Point(6, 282);
            this.dgvRestore.Name = "dgvRestore";
            this.dgvRestore.ReadOnly = true;
            this.dgvRestore.RowHeadersVisible = false;
            this.dgvRestore.AllowUserToResizeRows = false;
            this.dgvRestore.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.FullRowSelect;
            this.dgvRestore.RowTemplate.Height = 21;
            this.dgvRestore.Size = new System.Drawing.Size(1236, 126);
            this.dgvRestore.TabIndex = 3;
            //
            // txtLog
            //
            this.txtLog.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.txtLog.Location = new System.Drawing.Point(12, 484);
            this.txtLog.Multiline = true;
            this.txtLog.Name = "txtLog";
            this.txtLog.ReadOnly = true;
            this.txtLog.ScrollBars = System.Windows.Forms.ScrollBars.Vertical;
            this.txtLog.Size = new System.Drawing.Size(1258, 150);
            this.txtLog.TabIndex = 3;
            //
            // MainForm
            //
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 12F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(1282, 646);
            this.Controls.Add(this.txtLog);
            this.Controls.Add(this.tabMain);
            this.Controls.Add(this.lblProgress);
            this.Controls.Add(this.btnStop);
            this.Name = "MainForm";
            this.Text = "MainForm";
            this.tabMain.ResumeLayout(false);
            this.tabFileOperation.ResumeLayout(false);
            this.tabFileOperation.PerformLayout();
            this.tabRelease.ResumeLayout(false);
            this.tabRelease.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgvRestore)).EndInit();
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.Button btnStop;
        private System.Windows.Forms.Label lblProgress;
        private System.Windows.Forms.TabControl tabMain;
        private System.Windows.Forms.TabPage tabFileOperation;
        private System.Windows.Forms.CheckBox chkAutoRun;
        private PlanEditor editorFileOperation;
        private System.Windows.Forms.TabPage tabRelease;
        private PlanEditor editorRelease;
        private System.Windows.Forms.Label lblRestore;
        private System.Windows.Forms.Button btnRestore;
        private System.Windows.Forms.Button btnFinalize;
        private System.Windows.Forms.DataGridView dgvRestore;
        private System.Windows.Forms.TextBox txtLog;
    }
}
