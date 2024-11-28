namespace CryptoInvestmentManagement.UI
{
    partial class MainForm
    {
        /// <summary>
        ///  Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        ///  Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        ///  Required method for Designer support - do not modify
        ///  the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            splitContainer = new SplitContainer();
            buttonReload = new Button();
            labelCurrent = new Label();
            labelTotal = new Label();
            buttonRemove = new Button();
            buttonExport = new Button();
            buttonUpdate = new Button();
            buttonAdd = new Button();
            labelTargetProfit = new Label();
            ((System.ComponentModel.ISupportInitialize)splitContainer).BeginInit();
            splitContainer.Panel1.SuspendLayout();
            splitContainer.SuspendLayout();
            SuspendLayout();
            // 
            // splitContainer
            // 
            splitContainer.Dock = DockStyle.Fill;
            splitContainer.Location = new Point(0, 0);
            splitContainer.Name = "splitContainer";
            splitContainer.Orientation = Orientation.Horizontal;
            // 
            // splitContainer.Panel1
            // 
            splitContainer.Panel1.AccessibleName = "SplitPanelTop";
            splitContainer.Panel1.Controls.Add(labelTargetProfit);
            splitContainer.Panel1.Controls.Add(buttonReload);
            splitContainer.Panel1.Controls.Add(labelCurrent);
            splitContainer.Panel1.Controls.Add(labelTotal);
            splitContainer.Panel1.Controls.Add(buttonRemove);
            splitContainer.Panel1.Controls.Add(buttonExport);
            splitContainer.Panel1.Controls.Add(buttonUpdate);
            splitContainer.Panel1.Controls.Add(buttonAdd);
            // 
            // splitContainer.Panel2
            // 
            splitContainer.Panel2.AccessibleName = "SplitPanelBottom";
            splitContainer.Panel2.BackColor = SystemColors.ActiveBorder;
            splitContainer.Size = new Size(1175, 613);
            splitContainer.SplitterDistance = 70;
            splitContainer.TabIndex = 0;
            // 
            // buttonReload
            // 
            buttonReload.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            buttonReload.Location = new Point(1117, 33);
            buttonReload.Name = "buttonReload";
            buttonReload.Size = new Size(55, 34);
            buttonReload.TabIndex = 8;
            buttonReload.Text = "Reload";
            buttonReload.UseVisualStyleBackColor = true;
            buttonReload.Click += buttonReload_Click;
            // 
            // labelCurrent
            // 
            labelCurrent.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right;
            labelCurrent.AutoSize = true;
            labelCurrent.Location = new Point(770, 51);
            labelCurrent.Name = "labelCurrent";
            labelCurrent.Size = new Size(78, 15);
            labelCurrent.TabIndex = 5;
            labelCurrent.Text = "Current Value";
            // 
            // labelTotal
            // 
            labelTotal.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right;
            labelTotal.AutoSize = true;
            labelTotal.Location = new Point(754, 9);
            labelTotal.Name = "labelTotal";
            labelTotal.Size = new Size(94, 15);
            labelTotal.TabIndex = 4;
            labelTotal.Text = "Total Investment";
            // 
            // buttonRemove
            // 
            buttonRemove.Location = new Point(179, 24);
            buttonRemove.Name = "buttonRemove";
            buttonRemove.Size = new Size(101, 23);
            buttonRemove.TabIndex = 3;
            buttonRemove.Text = "Remove Crypto";
            buttonRemove.UseVisualStyleBackColor = true;
            buttonRemove.Click += buttonRemove_Click;
            // 
            // buttonExport
            // 
            buttonExport.Location = new Point(489, 24);
            buttonExport.Name = "buttonExport";
            buttonExport.Size = new Size(101, 23);
            buttonExport.TabIndex = 2;
            buttonExport.Text = "Export";
            buttonExport.UseVisualStyleBackColor = true;
            buttonExport.Click += buttonExport_Click;
            // 
            // buttonUpdate
            // 
            buttonUpdate.Location = new Point(334, 24);
            buttonUpdate.Name = "buttonUpdate";
            buttonUpdate.Size = new Size(101, 23);
            buttonUpdate.TabIndex = 1;
            buttonUpdate.Text = "Update Values";
            buttonUpdate.UseVisualStyleBackColor = true;
            buttonUpdate.Click += buttonUpdate_Click;
            // 
            // buttonAdd
            // 
            buttonAdd.Location = new Point(24, 24);
            buttonAdd.Name = "buttonAdd";
            buttonAdd.Size = new Size(101, 23);
            buttonAdd.TabIndex = 0;
            buttonAdd.Text = "Add Crypto";
            buttonAdd.UseVisualStyleBackColor = true;
            buttonAdd.Click += buttonAdd_Click;
            // 
            // labelTargetProfit
            // 
            labelTargetProfit.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right;
            labelTargetProfit.AutoSize = true;
            labelTargetProfit.Location = new Point(749, 30);
            labelTargetProfit.Name = "labelTargetProfit";
            labelTargetProfit.Size = new Size(99, 15);
            labelTargetProfit.TabIndex = 9;
            labelTargetProfit.Text = "Total Target Profit";
            // 
            // MainForm
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(1175, 613);
            Controls.Add(splitContainer);
            Name = "MainForm";
            StartPosition = FormStartPosition.CenterScreen;
            Text = "CIM";
            splitContainer.Panel1.ResumeLayout(false);
            splitContainer.Panel1.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)splitContainer).EndInit();
            splitContainer.ResumeLayout(false);
            ResumeLayout(false);
        }

        #endregion

        private SplitContainer splitContainer;
        private Button buttonRemove;
        private Button buttonExport;
        private Button buttonUpdate;
        private Button buttonAdd;
        private Label labelCurrent;
        private Label labelTotal;
        private Button buttonReload;
        private Label labelTargetProfit;
    }
}
