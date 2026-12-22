using IPC.Plc.Runtime;
using Sim;

namespace Simulate;

public partial class MainForm
{
    void UpdateCpu(Lab lab, bool idle, bool busy)
    {
        var cpu=lab.Cpu;
        program.Enabled=idle;
        runCpu.Enabled=!busy && lab.Running && cpu is { Running:false, Fault:null };
        stopCpu.Enabled=!busy && cpu?.Running==true;
        stepCpu.Enabled=!busy && cpu is {Running:false, Fault:null};
        resetCpu.Enabled=!busy && cpu is {Running:false};
        unloadCpu.Enabled=idle && cpu!=null;
        hintSiemens.ForeColor=cpu?.Fault!=null ? Color.Firebrick : Color.FromArgb(65,91,121);
        hintSiemens.Text=cpu==null ? "可直接进行 S7 点位测试，或导入 .ipcsim 程序。打开设备通信后，点击 RUN 开始扫描。" :
            cpu.Fault!=null ? "FAULT  ·  "+cpu.Fault :
            $"{cpu.Name}    {cpu.CpuType}    {(cpu.Running?"RUN":"STOP")}    目标 {cpu.CycleMs} ms    上次耗时 {cpu.LastMs:0.00} ms    扫描 {cpu.ScanCount:N0} 次    超周期 {cpu.Overruns:N0} 次";
    }

    async void Program_Click(object? sender,EventArgs e)
    {
        if (current is not { Running:false } lab || lab.Device.Index!=4) return;
        using var pick=new OpenFileDialog { Title="加载 PLC 程序",Filter="虚拟 PLC 工程 (*.ipcsim)|*.ipcsim" };
        if (pick.ShowDialog(this)!=DialogResult.OK || transitions.Contains(4)) return;
        StoreFields(lab);
        transitions.Add(4);
        try
        {
            UpdateView();
            var file=pick.FileName;
            var p=await Task.Run(()=>ProjectFile.Read(file));
            if (closing || current!=lab) return;
            string notes=string.Join(Environment.NewLine,p.Notes.Take(5));
            if (p.Notes.Count>5) notes+=$"\n其余 {p.Notes.Count-5} 条提示请在转换器查看";
            if (!Confirm($"{p.Name} · {p.Cpu} · {p.CycleMs} ms\n{p.Tags.Count} 个点位 · {p.Blocks.Count} 个程序块\n{notes}\n加载会替换西门子点表和之前的程序，是否继续？")) return;
            await Task.Run(()=>lab.LoadProgram(p));
            if (!closing && current==lab)
            {
                filter.Clear();
                SelectDevice();
                footer.Text="已加载程序。单次扫描可离线调试，连续运行请先启动设备再点击 RUN。";
            }
        }
        catch (Exception ex) { ShowError(ex); }
        finally { transitions.Remove(4); if (!closing) UpdateView(); }
    }
    void UnloadCpu_Click(object? sender,EventArgs e)
    {
        if (current is not {Running:false, Cpu:not null} lab || !Confirm("卸载当前程序，恢复西门子基础点表？")) return;
        try
        {
            var d=new Device(4);
            Sim.PlcProtocols.Create(4).Seed(d);
            lab.Replace(d.Points);
            interval.Value=lab.Device.Interval;
            filter.Clear();
            SelectDevice();
        }
        catch(Exception ex){ShowError(ex);}
    }
    void RunCpu_Click(object? sender,EventArgs e)
    {
        try { if (current?.Running==true) current.Cpu?.Run(); UpdateView(); }
        catch(Exception ex){ShowError(ex);}
    }
    void StopCpu_Click(object? sender,EventArgs e) { current?.Cpu?.Stop(); UpdateView(); }
    void StepCpu_Click(object? sender,EventArgs e)
    {
        try { current?.Cpu?.Step(); ResetRows(); UpdateView(); }
        catch(Exception ex){ShowError(ex);}
    }
    void ResetCpu_Click(object? sender,EventArgs e)
    {
        if (!Confirm("将清空定时器、计数器和实例状态，所有点位恢复工程初值。继续？")) return;
        try { current?.Cpu?.Reset(); ResetRows(); UpdateView(); }
        catch(Exception ex){ShowError(ex);}
    }
}
