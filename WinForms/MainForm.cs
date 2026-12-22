using Sim;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.Json;
using System.Net;

namespace Simulate;

public partial class MainForm : Form
{
    readonly Dictionary<int, Lab> devices = [];
    readonly HashSet<int> transitions = [];
    readonly Dictionary<int, string> filters = [];
    readonly List<PointValue> rows = [];
    Lab? current;
    int visibleTotal;
    bool binding = true, closing, finished;
    string? lastGlobal;
    string? lastState;
    string? lastLog;
    ComboBox[] Lists => [driverSiemens, driverMitsubishi, driverModbus, driverOmron, driverRockwell, driverBeckhoff, driverLocal, driverOther, driverRobot, driverIndustrial, driverMeter, driverEquipment];
    Label[] Hints => [hintSiemens, hintMitsubishi, hintModbus, hintOmron, hintRockwell, hintBeckhoff, hintLocal, hintOther, hintRobot, hintIndustrial, hintMeter, hintEquipment];

    public MainForm()
    {
        InitializeComponent();
    }

    void MainForm_Load(object? sender, EventArgs e)
    {
        InitGrid();
        var boxes = Lists;
        for (int i = 0; i < boxes.Length; i++)
        {
            var family = Catalog.Families[i];
            foreach (int index in family.Items) boxes[i].Items.Add(Catalog.All[index]);
            boxes[i].SelectedIndex = 0;
        }
        binding = false;
        SelectDevice();
        refreshTimer.Start();
    }

    void Banner_Paint(object? sender, PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        e.Graphics.ScaleTransform(s, s);
        using var pen = new Pen(Color.FromArgb(79, 219, 207), 3) { LineJoin = LineJoin.Round };
        e.Graphics.DrawLines(pen, new Point[] { new(19, 29), new(26, 29), new(31, 16), new(38, 40), new(44, 23), new(48, 29), new(54, 29) });
    }

    void InitGrid()
    {
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(239, 244, 250);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(48, 77, 114);
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = grid.ColumnHeadersDefaultCellStyle.BackColor;
        grid.DefaultCellStyle.ForeColor = Color.FromArgb(20, 44, 74);
        grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(10, 46, 96);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(230, 241, 255);
        grid.DefaultCellStyle.Padding = new Padding(7, 0, 4, 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = grid.DefaultCellStyle.Padding;
        string[] labels = ["序号", "点位地址", "数据类型", "当前值", "变化方式", "范围", "步长", "值变化次数", "最近变化"];
        int[] widths = [65, 212, 168, 188, 105, 125, 77, 130, 136];
        for (int i = 0; i < labels.Length; i++)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = labels[i],
                Name = "col" + i,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                MinimumWidth = LogicalToDeviceUnits(widths[i] * 3 / 4),
                FillWeight = widths[i],
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
            });
        }
        grid.Columns[3].DefaultCellStyle.ForeColor = Color.FromArgb(28, 92, 202);
        grid.Columns[3].DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
    }
    void Tabs_Changed(object? sender, EventArgs e) => SelectDevice();
    void Siemens_Changed(object? sender, EventArgs e) => SelectDevice();
    void Mitsubishi_Changed(object? sender, EventArgs e) => SelectDevice();
    void Modbus_Changed(object? sender, EventArgs e) => SelectDevice();
    void Omron_Changed(object? sender, EventArgs e) => SelectDevice();
    void Rockwell_Changed(object? sender, EventArgs e) => SelectDevice();
    void Beckhoff_Changed(object? sender, EventArgs e) => SelectDevice();
    void Local_Changed(object? sender, EventArgs e) => SelectDevice();
    void Other_Changed(object? sender, EventArgs e) => SelectDevice();
    void Robot_Changed(object? sender, EventArgs e) => SelectDevice();
    void Industrial_Changed(object? sender, EventArgs e) => SelectDevice();
    void Meter_Changed(object? sender, EventArgs e) => SelectDevice();
    void Equipment_Changed(object? sender, EventArgs e) => SelectDevice();

    void StoreFields(Lab lab)
    {
        if (lab.Running || transitions.Contains(lab.Device.Index)) return;
        var d = lab.Device;
        d.Host = host.Text.Trim();
        d.Port = (int)port.Value;
        d.Station = (int)station.Value;
        if (lab.Cpu == null) d.Interval = (int)interval.Value;
        d.Transport = lab.Profile.Modes[transport.SelectedIndex];
    }

    void SelectDevice()
    {
        if (binding || tabs.SelectedIndex < 0) return;
        int i = tabs.SelectedIndex;
        if (Lists[i].SelectedItem is not Profile profile) return;
        binding = true;
        try
        {
            if (current != null)
            {
                StoreFields(current);
                filters[current.Device.Index] = filter.Text;
            }
            if (!devices.TryGetValue(profile.Index, out var lab))
                devices[profile.Index] = lab = Lab.Create(profile.Index);
            current = lab;
            grid.Columns[4].HeaderText = lab.Cpu == null ? "变化方式" : "程序变量";
            grid.Columns[4].DisplayIndex = lab.Cpu == null ? 4 : 2;
            grid.Columns[4].FillWeight = lab.Cpu == null ? 105 : 300;
            grid.Columns[5].Visible = grid.Columns[6].Visible = lab.Cpu == null;
            filter.PlaceholderText = lab.Cpu == null ? "筛选地址或类型" : "地址、变量或类型";
            var d = lab.Device;
            lastState = lastLog = null;
            Hints[i].Text = (profile.Writable ? "读写" : "只读") + "  ·  " + profile.Hint;
            host.Text = d.Host;
            hostLabel.Text = d.Index switch { 22 => "接收端 IP", 34 => "发送网卡 IPv4", 63 => "本机", 54 => "本地或对端 IP", _ => d.Transport == "COM" ? "模拟器串口" : "监听地址" };
            portLabel.Text = d.Transport == "COM" ? "波特率" : "端口";
            port.Value = d.Port; station.Value = d.Station;
            intervalLabel.Text = lab.Cpu == null ? "变化周期 ms" : "扫描周期 ms";
            interval.Value = lab.Cpu?.CycleMs ?? d.Interval;
            transport.Items.Clear();
            foreach (var m in profile.Modes) transport.Items.Add(m == "Custom" ? profile.TransportName : m);
            transport.SelectedIndex = Array.IndexOf(profile.Modes, d.Transport);
            trace.Checked = lab.Trace; delay.Value = lab.DelayMs;
            filter.Text = filters.GetValueOrDefault(profile.Index, "");
            lab.Refresh();
            FillRows();
            footer.Text = "双击编辑点值和变化方式。配置、点表和运行状态在切换协议时保留，退出前可导出点表。";
            if (lab.Cpu != null) footer.Text = "双击修改输入值。导出只保存点表，程序请保留原 .ipcsim 文件。STOP 保留通信，复位恢复初值。";
            UpdateView();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { binding = false; }
    }
    void Transport_Changed(object? sender, EventArgs e)
    {
        if (binding || current == null || transport.SelectedIndex < 0) return;
        var d = current.Device;
        var p = current.Profile;
        if ((int)port.Value == p.DefaultPort(d.Transport)) port.Value = p.DefaultPort(transport.Text);
        d.Transport = p.Modes[transport.SelectedIndex];
    }
    void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (binding || current == null || closing) return;
        UpdateView();
        var d = current.Device;
        try
        {
            lock (d.Sync)
            {
                if (visibleTotal != d.Points.Count) FillRows();
                if (!current.Running && current.Cpu == null) return;
                current.Refresh();
            }
            grid.Invalidate();
        }
        catch (Exception ex) { footer.Text = ex.Message; }
    }

    void UpdateView()
    {
        if (current == null) return;
        var lab = current; var d = lab.Device;
        bool busy = transitions.Contains(d.Index);
        bool running = lab.Running;
        bool idle = !running && !busy;
        var active = devices.Values.Where(x => x.Running).ToArray();
        string global = $"{Catalog.All.Length} 种协议     /     {active.Length} 台运行中     /     {active.Sum(x => x.Clients)} 个 TCP 客户端";
        if (global != lastGlobal)
        {
            summary.Text = lastGlobal = global;
            stopAll.Enabled = active.Length > 0;
            for (int i = 0; i < tabs.TabCount; i++)
            {
                var f = Catalog.Families[i];
                string caption = f.Name + (active.Any(x => f.Items.Contains(x.Device.Index)) ? "  ●" : "");
                if (tabs.TabPages[i].Text != caption) tabs.TabPages[i].Text = caption;
            }
        }
        string status = busy ? "切换中" : running ? "运行中" : lab.Error != null ? "启动或运行失败" : "已停止";
        string key = status + lab.Hold + (lab.Cpu != null);
        if (d.Index == 4) UpdateCpu(lab, idle, busy);
        if (key != lastState)
        {
            lastState = key;
            state.Text = "●  " + status;
            state.ForeColor = running ? Color.SeaGreen : lab.Error != null ? Color.Firebrick : Color.SlateGray;
            toggle.Enabled = !busy;
            toggle.Text = running ? "停止设备" : "启动设备";
            toggle.BackColor = running ? Color.FromArgb(191, 58, 70) : Color.FromArgb(34, 98, 236);
            toggle.FlatAppearance.BorderColor = toggle.BackColor;
            if (lab.Error != null) footer.Text = lab.Error;
            bool raw = d.Transport != "Custom";
            host.Enabled = port.Enabled = idle && d.Index != 63;
            transport.Enabled = idle && lab.Profile.Modes.Length > 1;
            interval.Enabled = idle;
            station.Enabled = idle && d.Index is 0 or 1 or 3 or 11 or 12 or 15 or 18 or 19 or 20 or 26 or 27 or 31 or 35 or 36 or 58 or 59 or 61 or 62;
            load.Enabled = defaults.Enabled = add.Enabled = remove.Enabled = idle;
            if (lab.Cpu != null) load.Enabled = defaults.Enabled = add.Enabled = remove.Enabled = interval.Enabled = false;
            save.Enabled = edit.Enabled = advanced.Enabled = !busy;
            pause.Enabled = running && !busy && lab.Cpu == null;
            if (lab.Cpu != null) advanced.Enabled = false;
            pause.Text = lab.Hold ? "继续变化" : "暂停变化";
            trace.Enabled = delay.Enabled = raw;
            drop.Enabled = running && raw;
            disconnect.Enabled = running && d.Transport == "TCP";
        }
        stats.Text = d.Transport == "Custom" ? "使用专用协议栈" : $"RX {lab.Received:N0} B   /   TX {lab.Sent:N0} B";
        var items = d.Messages.ToArray();
        if (lastLog != items.LastOrDefault() || logs.Items.Count != items.Length)
        {
            lastLog = items.LastOrDefault();
            logs.BeginUpdate(); logs.Items.Clear(); logs.Items.AddRange(items);
            if (items.Length > 0) logs.TopIndex = items.Length - 1;
            logs.EndUpdate();
        }
    }

    async void Toggle_Click(object? sender, EventArgs e)
    {
        if (current is not { } lab) return;
        var d = lab.Device;
        try
        {
            if (!lab.Running)
            {
                StoreFields(lab);
                if (d.Index == 63 && !Confirm("启动 OPC DA 将在当前 Windows 用户下临时登记 IPC.Plc.Simulate.DA，停止时撤销。是否启动？")) return;
                if (d.Transport != "COM" && d.Index != 63)
                {
                    if (!IPAddress.TryParse(d.Host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                        throw new FormatException("请填写有效的 IPv4 地址");
                    if (d.Port is < 1 or > 65535) throw new FormatException("端口范围为 1 至 65535");
                    if (!IPAddress.IsLoopback(ip) && !Confirm("此设备将使用非回环地址，可能对局域网提供读写或发送模拟数据。请确认处于隔离测试网络。继续启动？")) return;
                }
            }
            if (!transitions.Add(d.Index)) return;
            UpdateView();
            if (lab.Running) await lab.StopAsync();
            else await lab.StartAsync();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { transitions.Remove(d.Index); if (!closing) UpdateView(); }
    }

    async Task StopAll()
    {
        var all = devices.Values.ToArray();
        foreach (var lab in all) transitions.Add(lab.Device.Index);
        UpdateView();
        try { await Task.WhenAll(all.Select(x => x.StopAsync())); }
        finally { foreach (var lab in all) transitions.Remove(lab.Device.Index); if (!closing) UpdateView(); }
    }
    async void StopAll_Click(object? sender, EventArgs e)
    {
        if (!Confirm("停止全部运行中的模拟设备并断开客户端？")) return;
        try { await StopAll(); } catch (Exception ex) { ShowError(ex); }
    }
    async void MainForm_Closing(object? sender, FormClosingEventArgs e)
    {
        if (finished) return;
        e.Cancel = true;
        if (closing) return;
        closing = true; refreshTimer.Stop(); Enabled = false;
        await Task.Yield();
        try
        {
            await StopAll();
            foreach (var lab in devices.Values) await lab.DisposeAsync();
        }
        finally { finished = true; Close(); }
    }
    void Trace_Changed(object? sender, EventArgs e) { if (!binding && current != null) current.Trace = trace.Checked; }
    void Delay_Changed(object? sender, EventArgs e) { if (!binding && current != null) current.DelayMs = (int)delay.Value; }
    void Drop_Click(object? sender, EventArgs e) { if (current != null) { current.DropNext = true; current.Device.Log("下次发送将被丢弃"); } }
    void Disconnect_Click(object? sender, EventArgs e) => current?.DisconnectClients();
    void Clear_Click(object? sender, EventArgs e) { current?.Device.Messages.Clear(); logs.Items.Clear(); }
    void Pause_Click(object? sender, EventArgs e) { if (current != null) { current.Hold = !current.Hold; UpdateView(); } }
    void Advanced_Click(object? sender, EventArgs e)
    {
        if (current == null) return;
        StoreFields(current);
        using var dialog = new SettingsDialog(current);
        if (dialog.ShowDialog(this) == DialogResult.OK) ResetRows();
    }
    bool Confirm(string question) => MessageBox.Show(this, question, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
    void ShowError(Exception ex)
    {
        footer.Text = ex.GetBaseException().Message;
        if (!closing) MessageBox.Show(this, footer.Text, "模拟设备", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
