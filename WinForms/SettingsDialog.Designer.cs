namespace Simulate;

partial class SettingsDialog
{
    private System.ComponentModel.IContainer components = null;

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code
    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        description = new Label();
        optionLabel = new Label();
        options = new TextBox();
        parityLabel = new Label();
        parity = new ComboBox();
        dataBitsLabel = new Label();
        dataBits = new ComboBox();
        stopBitsLabel = new Label();
        stopBits = new ComboBox();
        note = new Label();
        cancel = new Button();
        ok = new Button();
        SuspendLayout();
        // description
        description.Name = "description";
        description.Location = new Point(22, 10);
        description.Size = new Size(530, 68);
        description.TabIndex = 0;
        description.TextAlign = ContentAlignment.MiddleLeft;
        description.ForeColor = Color.FromArgb(65, 91, 121);
        // optionLabel
        optionLabel.Name = "optionLabel";
        optionLabel.Location = new Point(22, 86);
        optionLabel.Size = new Size(520, 23);
        optionLabel.TabIndex = 1;
        optionLabel.Text = "扩展参数";
        optionLabel.TextAlign = ContentAlignment.MiddleLeft;
        optionLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // options
        options.Name = "options";
        options.Location = new Point(22, 112);
        options.Size = new Size(529, 65);
        options.TabIndex = 2;
        options.Multiline = true;
        options.ScrollBars = ScrollBars.Vertical;
        // parityLabel
        parityLabel.Name = "parityLabel";
        parityLabel.Location = new Point(22, 191);
        parityLabel.Size = new Size(150, 23);
        parityLabel.TabIndex = 3;
        parityLabel.Text = "串口校验";
        parityLabel.TextAlign = ContentAlignment.MiddleLeft;
        parityLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // parity
        parity.Name = "parity";
        parity.Location = new Point(22, 217);
        parity.Size = new Size(167, 26);
        parity.TabIndex = 4;
        parity.DropDownStyle = ComboBoxStyle.DropDownList;
        // dataBitsLabel
        dataBitsLabel.Name = "dataBitsLabel";
        dataBitsLabel.Location = new Point(203, 191);
        dataBitsLabel.Size = new Size(150, 23);
        dataBitsLabel.TabIndex = 5;
        dataBitsLabel.Text = "数据位";
        dataBitsLabel.TextAlign = ContentAlignment.MiddleLeft;
        dataBitsLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // dataBits
        dataBits.Name = "dataBits";
        dataBits.Location = new Point(203, 217);
        dataBits.Size = new Size(167, 26);
        dataBits.TabIndex = 6;
        dataBits.DropDownStyle = ComboBoxStyle.DropDownList;
        // stopBitsLabel
        stopBitsLabel.Name = "stopBitsLabel";
        stopBitsLabel.Location = new Point(384, 191);
        stopBitsLabel.Size = new Size(150, 23);
        stopBitsLabel.TabIndex = 7;
        stopBitsLabel.Text = "停止位";
        stopBitsLabel.TextAlign = ContentAlignment.MiddleLeft;
        stopBitsLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // stopBits
        stopBits.Name = "stopBits";
        stopBits.Location = new Point(384, 217);
        stopBits.Size = new Size(167, 26);
        stopBits.TabIndex = 8;
        stopBits.DropDownStyle = ComboBoxStyle.DropDownList;
        // note
        note.Name = "note";
        note.Location = new Point(22, 256);
        note.Size = new Size(530, 33);
        note.TabIndex = 9;
        note.Text = "扩展参数仅用于本次会话，导出的点表不包含这些参数。";
        note.TextAlign = ContentAlignment.MiddleLeft;
        note.ForeColor = Color.FromArgb(65, 91, 121);
        // cancel
        cancel.Name = "cancel";
        cancel.Location = new Point(348, 299);
        cancel.Size = new Size(93, 34);
        cancel.TabIndex = 10;
        cancel.Text = "取消";
        cancel.FlatStyle = FlatStyle.Flat;
        cancel.FlatAppearance.BorderColor = Color.FromArgb(199, 215, 237);
        cancel.ForeColor = Color.FromArgb(26, 61, 111);
        cancel.BackColor = Color.White;
        cancel.Cursor = Cursors.Hand;
        cancel.DialogResult = DialogResult.Cancel;
        // ok
        ok.Name = "ok";
        ok.Location = new Point(453, 299);
        ok.Size = new Size(98, 34);
        ok.TabIndex = 11;
        ok.Text = "应用";
        ok.FlatStyle = FlatStyle.Flat;
        ok.FlatAppearance.BorderColor = Color.FromArgb(34, 98, 236);
        ok.ForeColor = Color.White;
        ok.BackColor = Color.FromArgb(34, 98, 236);
        ok.Cursor = Cursors.Hand;
        ok.Click += Ok_Click;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.FromArgb(239, 244, 250);
        ClientSize = new Size(574, 352);
        Name = "SettingsDialog";
        Text = "协议参数";
        StartPosition = FormStartPosition.CenterParent;
        Controls.Add(description);
        Controls.Add(optionLabel);
        Controls.Add(options);
        Controls.Add(parityLabel);
        Controls.Add(parity);
        Controls.Add(dataBitsLabel);
        Controls.Add(dataBits);
        Controls.Add(stopBitsLabel);
        Controls.Add(stopBits);
        Controls.Add(note);
        Controls.Add(cancel);
        Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ResumeLayout(false);
        PerformLayout();
    }
    #endregion

    private Label description;
    private Label optionLabel;
    private TextBox options;
    private Label parityLabel;
    private ComboBox parity;
    private Label dataBitsLabel;
    private ComboBox dataBits;
    private Label stopBitsLabel;
    private ComboBox stopBits;
    private Label note;
    private Button cancel;
    private Button ok;
}
