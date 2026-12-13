namespace FileTransfer2
{
    partial class PlanEditor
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

        #region コンポーネント デザイナーで生成されたコード

        /// <summary>
        /// デザイナー サポートに必要なメソッドです。このメソッドの内容を
        /// コード エディターで変更しないでください。
        /// </summary>
        private void InitializeComponent()
        {
            this.btnExecuteAll = new System.Windows.Forms.Button();
            this.btnSave = new System.Windows.Forms.Button();
            this.btnSaveAs = new System.Windows.Forms.Button();
            this.cmbProfiles = new System.Windows.Forms.ComboBox();
            this.pnlUnsaved = new System.Windows.Forms.Panel();
            this.lblUnsaved = new System.Windows.Forms.Label();
            this.btnDiscardAndLoad = new System.Windows.Forms.Button();
            this.btnCancelLoad = new System.Windows.Forms.Button();
            this.dgvTasks = new System.Windows.Forms.DataGridView();
            this.pnlUnsaved.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgvTasks)).BeginInit();
            this.SuspendLayout();
            //
            // btnExecuteAll
            //
            this.btnExecuteAll.Location = new System.Drawing.Point(6, 6);
            this.btnExecuteAll.Name = "btnExecuteAll";
            this.btnExecuteAll.Size = new System.Drawing.Size(86, 24);
            this.btnExecuteAll.TabIndex = 0;
            this.btnExecuteAll.Text = "すべて実行";
            this.btnExecuteAll.UseVisualStyleBackColor = true;
            //
            // btnSave
            //
            this.btnSave.Location = new System.Drawing.Point(110, 6);
            this.btnSave.Name = "btnSave";
            this.btnSave.Size = new System.Drawing.Size(86, 24);
            this.btnSave.TabIndex = 1;
            this.btnSave.Text = "上書き保存";
            this.btnSave.UseVisualStyleBackColor = true;
            //
            // btnSaveAs
            //
            this.btnSaveAs.Location = new System.Drawing.Point(202, 6);
            this.btnSaveAs.Name = "btnSaveAs";
            this.btnSaveAs.Size = new System.Drawing.Size(110, 24);
            this.btnSaveAs.TabIndex = 2;
            this.btnSaveAs.Text = "名前を付けて保存";
            this.btnSaveAs.UseVisualStyleBackColor = true;
            //
            // cmbProfiles
            //
            this.cmbProfiles.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cmbProfiles.FormattingEnabled = true;
            this.cmbProfiles.Location = new System.Drawing.Point(330, 8);
            this.cmbProfiles.Name = "cmbProfiles";
            this.cmbProfiles.Size = new System.Drawing.Size(250, 20);
            this.cmbProfiles.TabIndex = 3;
            //
            // pnlUnsaved（未保存のままプロファイルを切り替えようとしたときに出す帯。ふだんは隠しておく）
            //
            this.pnlUnsaved.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.pnlUnsaved.BackColor = System.Drawing.Color.LightYellow;
            this.pnlUnsaved.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.pnlUnsaved.Controls.Add(this.btnCancelLoad);
            this.pnlUnsaved.Controls.Add(this.btnDiscardAndLoad);
            this.pnlUnsaved.Controls.Add(this.lblUnsaved);
            this.pnlUnsaved.Location = new System.Drawing.Point(6, 36);
            this.pnlUnsaved.Name = "pnlUnsaved";
            this.pnlUnsaved.Size = new System.Drawing.Size(1230, 30);
            this.pnlUnsaved.TabIndex = 4;
            this.pnlUnsaved.Visible = false;
            //
            // lblUnsaved
            //
            this.lblUnsaved.AutoSize = true;
            this.lblUnsaved.Location = new System.Drawing.Point(8, 8);
            this.lblUnsaved.Name = "lblUnsaved";
            this.lblUnsaved.Size = new System.Drawing.Size(0, 12);
            this.lblUnsaved.TabIndex = 0;
            //
            // btnDiscardAndLoad
            //
            this.btnDiscardAndLoad.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right)));
            this.btnDiscardAndLoad.Location = new System.Drawing.Point(1000, 2);
            this.btnDiscardAndLoad.Name = "btnDiscardAndLoad";
            this.btnDiscardAndLoad.Size = new System.Drawing.Size(130, 24);
            this.btnDiscardAndLoad.TabIndex = 1;
            this.btnDiscardAndLoad.Text = "破棄して読み込む";
            this.btnDiscardAndLoad.UseVisualStyleBackColor = true;
            //
            // btnCancelLoad
            //
            this.btnCancelLoad.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right)));
            this.btnCancelLoad.Location = new System.Drawing.Point(1136, 2);
            this.btnCancelLoad.Name = "btnCancelLoad";
            this.btnCancelLoad.Size = new System.Drawing.Size(90, 24);
            this.btnCancelLoad.TabIndex = 2;
            this.btnCancelLoad.Text = "キャンセル";
            this.btnCancelLoad.UseVisualStyleBackColor = true;
            //
            // dgvTasks
            //
            this.dgvTasks.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom)
            | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.dgvTasks.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.dgvTasks.Location = new System.Drawing.Point(6, 70);
            this.dgvTasks.Name = "dgvTasks";
            this.dgvTasks.RowTemplate.Height = 21;
            this.dgvTasks.Size = new System.Drawing.Size(1230, 224);
            this.dgvTasks.TabIndex = 5;
            //
            // PlanEditor
            //
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 12F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.Controls.Add(this.dgvTasks);
            this.Controls.Add(this.pnlUnsaved);
            this.Controls.Add(this.cmbProfiles);
            this.Controls.Add(this.btnSaveAs);
            this.Controls.Add(this.btnSave);
            this.Controls.Add(this.btnExecuteAll);
            this.Name = "PlanEditor";
            this.Size = new System.Drawing.Size(1242, 300);
            this.pnlUnsaved.ResumeLayout(false);
            this.pnlUnsaved.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgvTasks)).EndInit();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.Button btnExecuteAll;
        private System.Windows.Forms.Button btnSave;
        private System.Windows.Forms.Button btnSaveAs;
        private System.Windows.Forms.ComboBox cmbProfiles;
        private System.Windows.Forms.Panel pnlUnsaved;
        private System.Windows.Forms.Label lblUnsaved;
        private System.Windows.Forms.Button btnDiscardAndLoad;
        private System.Windows.Forms.Button btnCancelLoad;
        private System.Windows.Forms.DataGridView dgvTasks;
    }
}
