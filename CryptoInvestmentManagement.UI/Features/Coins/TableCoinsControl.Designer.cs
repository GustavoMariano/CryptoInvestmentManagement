namespace CryptoInvestmentManagement.UI
{
    partial class TableCoinsControl
    {
        /// <summary> 
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary> 
        /// Clean up any resources being used.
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

        #region Component Designer generated code

        /// <summary> 
        /// Required method for Designer support - do not modify 
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            dataGridCoins = new DataGridView();
            ((System.ComponentModel.ISupportInitialize)dataGridCoins).BeginInit();
            SuspendLayout();
            // 
            // dataGridCoins
            // 
            dataGridCoins.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            dataGridCoins.Dock = DockStyle.Fill;
            dataGridCoins.Location = new Point(0, 0);
            dataGridCoins.Name = "dataGridCoins";
            dataGridCoins.Size = new Size(150, 150);
            dataGridCoins.TabIndex = 0;
            dataGridCoins.ColumnHeaderMouseDoubleClick += dataGridCoins_ColumnHeaderMouseDoubleClick;
            // 
            // TableCoinsControl
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            Controls.Add(dataGridCoins);
            Name = "TableCoinsControl";
            ((System.ComponentModel.ISupportInitialize)dataGridCoins).EndInit();
            ResumeLayout(false);
        }

        #endregion

        private DataGridView dataGridCoins;
    }
}
