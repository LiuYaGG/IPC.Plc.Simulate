using Sim;
using System.Text.Json;
namespace Simulate;

public partial class MainForm
{
    void ResetRows()
    {
        if (current != null) current.Refresh();
        FillRows();
    }
    void FillRows()
    {
        if (current == null) return;
        string term = filter.Text.Trim();
        lock (current.Device.Sync)
        {
            var points = current.Device.Points;
            visibleTotal = points.Count;
            rows.Clear();
            rows.AddRange(points.Where(p => p.Address.Contains(term, StringComparison.OrdinalIgnoreCase) || p.Type.Contains(term, StringComparison.OrdinalIgnoreCase)
                || current.Cpu?.Symbol(p.Address).Contains(term,StringComparison.OrdinalIgnoreCase) == true));
        }
        grid.RowCount = rows.Count;
        rowCount.Text = $"{rows.Count:N0} / {visibleTotal:N0} 个点";
        grid.Invalidate();
    }
    void Filter_Changed(object? sender, EventArgs e) { if (!binding) FillRows(); }
    void Grid_Value(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
        var p = rows[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => e.RowIndex + 1,
            1 => p.Address,
            2 => p.Type.EndsWith("Array") ? $"{p.Type}[{(p.Length > 0 ? p.Length : p.ElementCount())}]" :
                p.Type == "String" && p.Length > 0 ? $"String[{p.Length}]" : p.Type,
            3 => p.Value,
            4 => current?.Cpu?.Symbol(p.Address) ?? p.Mode,
            5 => p.Mode == "手动" || p.Type == "Bool" ? "—" : $"{p.Minimum} ～ {p.Maximum}",
            6 => p.Mode is "递增" or "正弦" ? p.Step.ToString() : "—",
            7 => p.Changes,
            8 => p.LastChange == default ? "—" : p.LastChange.ToString("HH:mm:ss.fff"),
            _ => ""
        };
    }
    void Add_Click(object? sender, EventArgs e) => ShowEditor(null);
    void Edit_Click(object? sender, EventArgs e)
    {
        if (grid.CurrentRow?.Index is int index && index >= 0 && index < rows.Count) ShowEditor(rows[index]);
    }
    void Grid_DoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex >= 0 && e.RowIndex < rows.Count) ShowEditor(rows[e.RowIndex]);
    }
    void Grid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete && remove.Enabled) { e.Handled = true; Remove_Click(sender, e); }
        if (e.KeyCode == Keys.Enter && edit.Enabled) { e.Handled = e.SuppressKeyPress = true; Edit_Click(sender, e); }
    }
    void ShowEditor(PointValue? point)
    {
        if (current == null) return;
        var lab = current;
        if (transitions.Contains(lab.Device.Index)) return;
        using var dlg = new PointDialog(point, lab.Device.Points.FirstOrDefault()?.Address ?? "D0", lab.Running, lab.Cpu != null, lab.Device.Index);
        while (dlg.ShowDialog(this) == DialogResult.OK)
        {
            try
            {
                var p = dlg.Result[0];
                if (point != null && point.Address == p.Address && point.Type == p.Type && point.Length == p.Length)
                {
                    lab.Edit(point, p);
                    lab.Refresh();
                    grid.Invalidate();
                }
                else
                {
                    lab.Refresh();
                    var table = lab.Device.Points.ToList();
                    if (point == null) table.AddRange(dlg.Result);
                    else table[table.IndexOf(point)] = p;
                    lab.Replace(table);
                    filter.Clear();
                    ResetRows();
                    int index = rows.FindIndex(x => x.Address == p.Address);
                    if (index >= 0) grid.CurrentCell = grid[1, index];
                }
                footer.Text = point == null ? $"已添加 {dlg.Result.Count} 个点位" : "已更新 " + p.Address;
                break;
            }
            catch (Exception ex) { ShowError(ex); }
        }
    }
    void Remove_Click(object? sender, EventArgs e)
    {
        if (current == null || current.Running) return;
        try
        {
            var selected = grid.SelectedRows.Cast<DataGridViewRow>().Select(x => rows[x.Index]).ToHashSet();
            if (selected.Count == 0 || !Confirm($"从模拟点表移除选中的 {selected.Count} 个点位？")) return;
            current.Refresh();
            current.Replace(current.Device.Points.Where(p => !selected.Contains(p)));
            ResetRows();
        }
        catch (Exception ex) { ShowError(ex); }
    }
    void Defaults_Click(object? sender, EventArgs e)
    {
        if (current == null || current.Running) return;
        if (Samples.StressName(current.Device.Index) is not string name)
        {
            LoadExample(false);
            return;
        }
        var menu = new ContextMenuStrip();
        menu.Items.Add("基础点表 · 手动赋值", null, Basic_Click);
        menu.Items.Add("动态点表 · " + name, null, Stress_Click);
        menu.Closed += (s, args) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(defaults, 0, defaults.Height);
    }
    void Basic_Click(object? sender, EventArgs e) => LoadExample(false);
    void Stress_Click(object? sender, EventArgs e) => LoadExample(true);
    async void LoadExample(bool dynamicValues)
    {
        if (current == null || current.Running || !Confirm("将替换当前协议的全部点位。需要保留时请先导出。继续？")) return;
        try
        {
            if (dynamicValues) current.Replace(Samples.Stress(current.Device.Index));
            else
            {
                await using var fresh = Lab.Create(current.Device.Index);
                current.Replace(fresh.Device.Points);
            }
            filter.Clear();
            ResetRows();
            footer.Text = dynamicValues ? "已载入动态点表。启动后按设定周期更新。" : "已恢复示例点表。";
        }
        catch (Exception ex) { ShowError(ex); }
    }
    sealed record PointFile(string DriverId, List<PointValue> Points);
    void Save_Click(object? sender, EventArgs e)
    {
        if (current == null) return;
        using var dlg = new SaveFileDialog { Filter = "模拟点表 (*.json)|*.json", FileName = current.Profile.DriverId + ".json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            PointFile snapshot;
            lock (current.Device.Sync)
            {
                current.Refresh();
                snapshot = new(current.Profile.DriverId, current.Device.Points.Select(p => p.Copy()).ToList());
            }
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            footer.Text = "已导出 " + dlg.FileName;
        }
        catch (Exception ex) { ShowError(ex); }
    }
    void Load_Click(object? sender, EventArgs e)
    {
        if (current == null || current.Running) return;
        using var dlg = new OpenFileDialog { Filter = "模拟点表 (*.json)|*.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > 32 * 1024 * 1024) throw new FormatException("点表文件超过 32 MB");
            var data = JsonSerializer.Deserialize<PointFile>(File.ReadAllText(dlg.FileName));
            if (data?.DriverId != current.Profile.DriverId || data.Points == null) throw new FormatException("请导入当前协议的点表");
            if (!Confirm($"使用文件中的 {data.Points.Count} 个点位替换当前点表？")) return;
            current.Replace(data.Points);
            filter.Clear(); ResetRows();
            footer.Text = "已载入 " + dlg.FileName;
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
