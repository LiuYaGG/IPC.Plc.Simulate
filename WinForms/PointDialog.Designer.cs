namespace Simulate;

partial class PointDialog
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
        addressLabel = new Label();
        address = new TextBox();
        typeLabel = new Label();
        dataType = new ComboBox();
        valueLabel = new Label();
        value = new TextBox();
        modeLabel = new Label();
        mode = new ComboBox();
        minLabel = new Label();
        min = new TextBox();
        maxLabel = new Label();
        max = new TextBox();
        stepLabel = new Label();
        step = new TextBox();
        countLabel = new Label();
        count = new NumericUpDown();
        strideLabel = new Label();
        stride = new NumericUpDown();
        batchTip = new Label();
        tip = new Label();
        cancel = new Button();
        ok = new Button();
        ((System.ComponentModel.ISupportInitialize)count).BeginInit();
        ((System.ComponentModel.ISupportInitialize)stride).BeginInit();
        SuspendLayout();
        // addressLabel
        addressLabel.Name = "addressLabel";
        addressLabel.Location = new Point(22, 17);
        addressLabel.Size = new Size(150, 23);
        addressLabel.TabIndex = 0;
        addressLabel.Text = "点位地址";
        addressLabel.TextAlign = ContentAlignment.MiddleLeft;
        addressLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // address
        address.Name = "address";
        address.Location = new Point(22, 42);
        address.Size = new Size(320, 26);
        address.TabIndex = 1;
        // typeLabel
        typeLabel.Name = "typeLabel";
        typeLabel.Location = new Point(358, 17);
        typeLabel.Size = new Size(150, 23);
        typeLabel.TabIndex = 2;
        typeLabel.Text = "数据类型";
        typeLabel.TextAlign = ContentAlignment.MiddleLeft;
        typeLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // dataType
        dataType.Name = "dataType";
        dataType.Location = new Point(358, 42);
        dataType.Size = new Size(193, 26);
        dataType.TabIndex = 3;
        dataType.DropDownStyle = ComboBoxStyle.DropDownList;
        dataType.SelectedIndexChanged += Type_Changed;
        // valueLabel
        valueLabel.Name = "valueLabel";
        valueLabel.Location = new Point(22, 80);
        valueLabel.Size = new Size(400, 23);
        valueLabel.TabIndex = 4;
        valueLabel.Text = "当前值  ·  数组使用英文逗号分隔";
        valueLabel.TextAlign = ContentAlignment.MiddleLeft;
        valueLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // value
        value.Name = "value";
        value.Location = new Point(22, 106);
        value.Size = new Size(529, 70);
        value.TabIndex = 5;
        value.Multiline = true;
        value.ScrollBars = ScrollBars.Vertical;
        value.MaxLength = 262144;
        // modeLabel
        modeLabel.Name = "modeLabel";
        modeLabel.Location = new Point(22, 189);
        modeLabel.Size = new Size(150, 23);
        modeLabel.TabIndex = 6;
        modeLabel.Text = "变化方式";
        modeLabel.TextAlign = ContentAlignment.MiddleLeft;
        modeLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // mode
        mode.Name = "mode";
        mode.Location = new Point(22, 214);
        mode.Size = new Size(128, 26);
        mode.TabIndex = 7;
        mode.DropDownStyle = ComboBoxStyle.DropDownList;
        mode.SelectedIndexChanged += Mode_Changed;
        // minLabel
        minLabel.Name = "minLabel";
        minLabel.Location = new Point(164, 189);
        minLabel.Size = new Size(116, 23);
        minLabel.TabIndex = 8;
        minLabel.Text = "最小值";
        minLabel.TextAlign = ContentAlignment.MiddleLeft;
        minLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // min
        min.Name = "min";
        min.Location = new Point(164, 214);
        min.Size = new Size(119, 26);
        min.TabIndex = 9;
        // maxLabel
        maxLabel.Name = "maxLabel";
        maxLabel.Location = new Point(297, 189);
        maxLabel.Size = new Size(116, 23);
        maxLabel.TabIndex = 10;
        maxLabel.Text = "最大值";
        maxLabel.TextAlign = ContentAlignment.MiddleLeft;
        maxLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // max
        max.Name = "max";
        max.Location = new Point(297, 214);
        max.Size = new Size(119, 26);
        max.TabIndex = 11;
        // stepLabel
        stepLabel.Name = "stepLabel";
        stepLabel.Location = new Point(432, 189);
        stepLabel.Size = new Size(116, 23);
        stepLabel.TabIndex = 12;
        stepLabel.Text = "步长 / 角度";
        stepLabel.TextAlign = ContentAlignment.MiddleLeft;
        stepLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // step
        step.Name = "step";
        step.Location = new Point(432, 214);
        step.Size = new Size(119, 26);
        step.TabIndex = 13;
        // countLabel
        countLabel.Name = "countLabel";
        countLabel.Location = new Point(22, 257);
        countLabel.Size = new Size(150, 23);
        countLabel.TabIndex = 14;
        countLabel.Text = "添加数量";
        countLabel.TextAlign = ContentAlignment.MiddleLeft;
        countLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // count
        count.Name = "count";
        count.Location = new Point(22, 281);
        count.Size = new Size(128, 26);
        count.TabIndex = 15;
        count.Minimum = 1;
        count.Maximum = 50000;
        count.Value = 1;
        // strideLabel
        strideLabel.Name = "strideLabel";
        strideLabel.Location = new Point(164, 257);
        strideLabel.Size = new Size(150, 23);
        strideLabel.TabIndex = 16;
        strideLabel.Text = "地址间隔";
        strideLabel.TextAlign = ContentAlignment.MiddleLeft;
        strideLabel.ForeColor = Color.FromArgb(65, 91, 121);
        // stride
        stride.Name = "stride";
        stride.Location = new Point(164, 281);
        stride.Size = new Size(119, 26);
        stride.TabIndex = 17;
        stride.Minimum = 1;
        stride.Maximum = 65535;
        stride.Value = 1;
        // batchTip
        batchTip.Name = "batchTip";
        batchTip.Location = new Point(297, 255);
        batchTip.Size = new Size(254, 55);
        batchTip.TabIndex = 18;
        batchTip.Text = "批量创建递增末尾数字，保留前导零。\n例如 D0000、D0001、D0002。";
        batchTip.TextAlign = ContentAlignment.MiddleLeft;
        batchTip.ForeColor = Color.FromArgb(65, 91, 121);
        // tip
        tip.Name = "tip";
        tip.Location = new Point(22, 321);
        tip.Size = new Size(530, 45);
        tip.TabIndex = 19;
        tip.TextAlign = ContentAlignment.MiddleLeft;
        tip.ForeColor = Color.FromArgb(65, 91, 121);
        // cancel
        cancel.Name = "cancel";
        cancel.Location = new Point(348, 375);
        cancel.Size = new Size(93, 34);
        cancel.TabIndex = 20;
        cancel.Text = "取消";
        cancel.FlatStyle = FlatStyle.Flat;
        cancel.FlatAppearance.BorderColor = Color.FromArgb(199, 215, 237);
        cancel.ForeColor = Color.FromArgb(26, 61, 111);
        cancel.BackColor = Color.White;
        cancel.Cursor = Cursors.Hand;
        cancel.DialogResult = DialogResult.Cancel;
        // ok
        ok.Name = "ok";
        ok.Location = new Point(453, 375);
        ok.Size = new Size(98, 34);
        ok.TabIndex = 21;
        ok.Text = "确定";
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
        ClientSize = new Size(574, 430);
        Name = "PointDialog";
        Text = "添加点位";
        StartPosition = FormStartPosition.CenterParent;
        Controls.Add(addressLabel);
        Controls.Add(address);
        Controls.Add(typeLabel);
        Controls.Add(dataType);
        Controls.Add(valueLabel);
        Controls.Add(value);
        Controls.Add(modeLabel);
        Controls.Add(mode);
        Controls.Add(minLabel);
        Controls.Add(min);
        Controls.Add(maxLabel);
        Controls.Add(max);
        Controls.Add(stepLabel);
        Controls.Add(step);
        Controls.Add(countLabel);
        Controls.Add(count);
        Controls.Add(strideLabel);
        Controls.Add(stride);
        Controls.Add(batchTip);
        Controls.Add(tip);
        Controls.Add(cancel);
        Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ((System.ComponentModel.ISupportInitialize)stride).EndInit();
        ((System.ComponentModel.ISupportInitialize)count).EndInit();
        ResumeLayout(false);
        PerformLayout();
    }
    #endregion

    private Label addressLabel;
    private TextBox address;
    private Label typeLabel;
    private ComboBox dataType;
    private Label valueLabel;
    private TextBox value;
    private Label modeLabel;
    private ComboBox mode;
    private Label minLabel;
    private TextBox min;
    private Label maxLabel;
    private TextBox max;
    private Label stepLabel;
    private TextBox step;
    private Label countLabel;
    private NumericUpDown count;
    private Label strideLabel;
    private NumericUpDown stride;
    private Label batchTip;
    private Label tip;
    private Button cancel;
    private Button ok;
}
