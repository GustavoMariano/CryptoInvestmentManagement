namespace CryptoInvestmentManagement.UI.Features.Coins
{
    partial class AddCoin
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

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            groupBoxCrypto = new GroupBox();
            textBoxTargetProfitPrice = new TextBox();
            labelTargetProfitPercentage = new Label();
            textBoxSymbol = new TextBox();
            textBoxAmountInvested = new TextBox();
            textBoxQuantity = new TextBox();
            labelAmountInvested = new Label();
            labelQuantity = new Label();
            labelSymbol = new Label();
            buttonSave = new Button();
            buttonCancel = new Button();
            labelTitle = new Label();
            groupBoxCrypto.SuspendLayout();
            SuspendLayout();
            // 
            // groupBoxCrypto
            // 
            groupBoxCrypto.Controls.Add(textBoxTargetProfitPrice);
            groupBoxCrypto.Controls.Add(labelTargetProfitPercentage);
            groupBoxCrypto.Controls.Add(textBoxSymbol);
            groupBoxCrypto.Controls.Add(textBoxAmountInvested);
            groupBoxCrypto.Controls.Add(textBoxQuantity);
            groupBoxCrypto.Controls.Add(labelAmountInvested);
            groupBoxCrypto.Controls.Add(labelQuantity);
            groupBoxCrypto.Controls.Add(labelSymbol);
            groupBoxCrypto.Location = new Point(12, 60);
            groupBoxCrypto.Name = "groupBoxCrypto";
            groupBoxCrypto.Size = new Size(311, 162);
            groupBoxCrypto.TabIndex = 0;
            groupBoxCrypto.TabStop = false;
            groupBoxCrypto.Text = "Cryto";
            // 
            // textBoxTargetProfitPrice
            // 
            textBoxTargetProfitPrice.Location = new Point(144, 124);
            textBoxTargetProfitPrice.Name = "textBoxTargetProfitPrice";
            textBoxTargetProfitPrice.Size = new Size(121, 23);
            textBoxTargetProfitPrice.TabIndex = 5;
            textBoxTargetProfitPrice.KeyPress += textBoxTargetProfitPercentage_KeyPress;
            // 
            // labelTargetProfitPercentage
            // 
            labelTargetProfitPercentage.AutoSize = true;
            labelTargetProfitPercentage.Location = new Point(42, 127);
            labelTargetProfitPercentage.Name = "labelTargetProfitPercentage";
            labelTargetProfitPercentage.Size = new Size(96, 15);
            labelTargetProfitPercentage.TabIndex = 4;
            labelTargetProfitPercentage.Text = "Target Value USD";
            // 
            // textBoxSymbol
            // 
            textBoxSymbol.Location = new Point(144, 37);
            textBoxSymbol.Name = "textBoxSymbol";
            textBoxSymbol.Size = new Size(121, 23);
            textBoxSymbol.TabIndex = 1;
            // 
            // textBoxAmountInvested
            // 
            textBoxAmountInvested.Location = new Point(144, 95);
            textBoxAmountInvested.Name = "textBoxAmountInvested";
            textBoxAmountInvested.Size = new Size(121, 23);
            textBoxAmountInvested.TabIndex = 3;
            textBoxAmountInvested.KeyPress += textBoxAmountInvested_KeyPress;
            // 
            // textBoxQuantity
            // 
            textBoxQuantity.Location = new Point(144, 66);
            textBoxQuantity.Name = "textBoxQuantity";
            textBoxQuantity.Size = new Size(121, 23);
            textBoxQuantity.TabIndex = 2;
            textBoxQuantity.KeyPress += textBoxQuantity_KeyPress;
            // 
            // labelAmountInvested
            // 
            labelAmountInvested.AutoSize = true;
            labelAmountInvested.Location = new Point(15, 98);
            labelAmountInvested.Name = "labelAmountInvested";
            labelAmountInvested.Size = new Size(123, 15);
            labelAmountInvested.TabIndex = 2;
            labelAmountInvested.Text = "Amount Invested USD";
            // 
            // labelQuantity
            // 
            labelQuantity.AutoSize = true;
            labelQuantity.Location = new Point(85, 69);
            labelQuantity.Name = "labelQuantity";
            labelQuantity.Size = new Size(53, 15);
            labelQuantity.TabIndex = 1;
            labelQuantity.Text = "Quantity";
            // 
            // labelSymbol
            // 
            labelSymbol.AutoSize = true;
            labelSymbol.Location = new Point(91, 40);
            labelSymbol.Name = "labelSymbol";
            labelSymbol.Size = new Size(47, 15);
            labelSymbol.TabIndex = 0;
            labelSymbol.Text = "Symbol";
            // 
            // buttonSave
            // 
            buttonSave.DialogResult = DialogResult.OK;
            buttonSave.Location = new Point(167, 228);
            buttonSave.Name = "buttonSave";
            buttonSave.Size = new Size(75, 23);
            buttonSave.TabIndex = 4;
            buttonSave.Text = "Save";
            buttonSave.UseVisualStyleBackColor = true;
            buttonSave.Click += buttonSave_Click;
            // 
            // buttonCancel
            // 
            buttonCancel.DialogResult = DialogResult.Cancel;
            buttonCancel.Location = new Point(248, 228);
            buttonCancel.Name = "buttonCancel";
            buttonCancel.Size = new Size(75, 23);
            buttonCancel.TabIndex = 5;
            buttonCancel.Text = "Cancel";
            buttonCancel.UseVisualStyleBackColor = true;
            // 
            // labelTitle
            // 
            labelTitle.AutoSize = true;
            labelTitle.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            labelTitle.Location = new Point(148, 27);
            labelTitle.Name = "labelTitle";
            labelTitle.Size = new Size(40, 15);
            labelTitle.TabIndex = 3;
            labelTitle.Text = "label1";
            labelTitle.TextAlign = ContentAlignment.MiddleCenter;
            // 
            // AddCoin
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(335, 263);
            Controls.Add(labelTitle);
            Controls.Add(buttonCancel);
            Controls.Add(buttonSave);
            Controls.Add(groupBoxCrypto);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Name = "AddCoin";
            StartPosition = FormStartPosition.CenterParent;
            Text = "AddCoin";
            groupBoxCrypto.ResumeLayout(false);
            groupBoxCrypto.PerformLayout();
            ResumeLayout(false);
            PerformLayout();
        }

        #endregion

        private GroupBox groupBoxCrypto;
        private Button buttonSave;
        private Button buttonCancel;
        private Label labelTitle;
        private TextBox textBoxAmountInvested;
        private TextBox textBoxQuantity;
        private Label labelAmountInvested;
        private Label labelQuantity;
        private Label labelSymbol;
        private TextBox textBoxSymbol;
        private Label labelTargetProfitPercentage;
        private TextBox textBoxTargetProfitPrice;
    }
}
