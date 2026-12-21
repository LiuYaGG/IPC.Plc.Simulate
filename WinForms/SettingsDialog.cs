using Sim;
namespace Simulate;

public partial class SettingsDialog : Form
{
    readonly Lab? lab;
    public SettingsDialog() { InitializeComponent(); }
    internal SettingsDialog(Lab instance) : this()
    {
        lab = instance;
        var d = lab.Device;
        Text = lab.Profile.Name + " · 协议参数";
        description.Text = lab.Profile.Hint;
        options.Text = d.Parameter;
        parity.Items.AddRange(["None", "Even", "Odd", "Mark", "Space"]); parity.SelectedItem = d.Parity;
        stopBits.Items.AddRange(["One", "Two", "OnePointFive"]); stopBits.SelectedItem = d.StopBits;
        dataBits.Items.AddRange(["5", "6", "7", "8"]); dataBits.SelectedItem = d.DataBits.ToString();
        parity.Enabled = stopBits.Enabled = dataBits.Enabled = d.Transport == "COM" && !lab.Running;
        options.ReadOnly = lab.Running;
        ok.Enabled = !lab.Running;
        if (lab.Running) note.Text = "停止此设备后可以修改协议参数。";
    }

    void Ok_Click(object? sender, EventArgs e)
    {
        if (lab == null) return;
        var d = lab.Device;
        var original = d.Parameter;
        try
        {
            lab.Refresh();
            d.Parameter = options.Text.Trim();
            if (d.Index is 0 or 1 or 58 or 59)
            {
                var fields = d.Parameter.ToUpperInvariant().Split(',');
                if (fields[0] is not ("ABCD" or "BADC" or "CDAB" or "DCBA") || fields.Length > 2 ||
                  (fields.Length == 2 && (!int.TryParse(fields[1], out int capacity) || capacity is < 1 or > 65536)))
                    throw new FormatException("请填写字序和容量，例如 ABCD,2000");
            }
            if (original != d.Parameter) lab.Replace(d.Points);
            d.Parity = parity.Text; d.StopBits = stopBits.Text; d.DataBits = int.Parse(dataBits.Text);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            d.Parameter = original;
            MessageBox.Show(this, ex.Message, "参数未生效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
