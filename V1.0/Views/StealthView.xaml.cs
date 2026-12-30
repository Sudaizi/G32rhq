using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FusionDesk.Views;

public sealed class StealthProcessRow
{
    public ProcessEntry Entry { get; }
    public string Name => Entry.Name;
    public string PidText => Entry.PidText;
    public string SessionText => Entry.SessionText;
    public string Path => Entry.Path.Length > 0 ? Entry.Path : Entry.Reason;
    public string Status { get; }
    public Brush StatusBrush { get; }
    internal StealthProcessRow(ProcessEntry entry, string status, Brush brush) { Entry = entry; Status = status; StatusBrush = brush; }
}

public sealed class StealthRecordRow
{
    public string Title { get; }
    public string Status { get; }
    public string Detail { get; }
    public Brush Color { get; }
    internal StealthRecordRow(InjectionResult result)
    {
        Title = $"{result.Target}  ·  PID {result.Pid}";
        Status = result.Ok ? "已注入" : "失败";
        Color = result.Ok ? StealthView.MintBrush : StealthView.ErrorBrush;
        Detail = result.Ok
            ? $"{result.Message}  ·  模块 0x{result.ModuleBase:X}"
            : result.Message;
    }
    internal StealthRecordRow(AuditReport report, AuditFinding finding)
    {
        Title = $"{report.Scope}  ·  {finding.Name}";
        Status = finding.Suspicious ? "可疑" : "正常";
        Color = finding.Suspicious ? StealthView.AmberBrush : StealthView.MintBrush;
        Detail = finding.Note.Length > 0 ? $"{finding.Value}  ·  {finding.Note}" : finding.Value;
    }
}

public partial class StealthView : UserControl, IDisposable
{
    internal static readonly Brush MintBrush = Frozen(0x63, 0xE8, 0xC6);
    internal static readonly Brush SoftBrush = Frozen(0x94, 0xA5, 0xB9);
    internal static readonly Brush ErrorBrush = Frozen(0xFF, 0x95, 0x95);
    internal static readonly Brush AmberBrush = Frozen(0xFF, 0xC8, 0x6B);

    private readonly ObservableCollection<StealthRecordRow> records = new();
    private readonly Dictionary<int, InjectionResult> injected = new();
    private List<ProcessEntry> scan = new();
    private StealthProcessRow? selected;
    private bool disposed, bound;

    internal event Action<string>? Message;
    internal event Action? HideSelfRequested;
    internal event Action<bool>? AutoHideChanged;
    internal event Action<bool>? AutoInjectChanged;

    public StealthView()
    {
        InitializeComponent();
        Records.ItemsSource = records;
    }

    internal StealthOptions Options => new()
    {
        HideChild = HideChild.IsChecked == true,
        EraseHeaders = EraseHeaders.IsChecked == true
    };

    internal int CandidateCount => scan.Count(entry => !entry.IsSystem);
    internal int ExcludedCount => scan.Count(entry => entry.IsSystem);
    internal IReadOnlyList<InjectionResult> Injections => injected.Values.ToArray();
    internal string SelfStateText => SelfState.Text;

    internal void SetAutoHide(bool value)
    {
        bound = true;
        AutoHide.IsChecked = value;
        bound = false;
    }

    internal void SetAutoInject(bool value)
    {
        bound = true;
        AutoInject.IsChecked = value;
        bound = false;
    }

    private void UpdateSelfState()
    {
        bool injectedSelf = injected.ContainsKey(Environment.ProcessId);
        SelfState.Text = SelfDisguise.IsDisguised
            ? "当前进程已隐藏：RuntimeBroker.exe（PEB 路径 C:\\Windows\\System32\\RuntimeBroker.exe）" + (injectedSelf ? "，已注入自身载荷" : "")
            : "当前进程未隐藏：FusionDesk.exe" + (injectedSelf ? "，已注入自身载荷" : "");
    }

    internal void RefreshList()
    {
        if (disposed) return;
        scan = ProcessScanner.Scan().ToList();
        foreach (int pid in injected.Keys.ToArray())
            if (!IsAlive(pid)) injected.Remove(pid);
        UpdateSelfState();
        RefreshRows();
    }

    private static bool IsAlive(int pid)
    {
        try { using Process process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private void RefreshRows()
    {
        int previous = selected?.Entry.Pid ?? -1;
        var rows = new List<StealthProcessRow>();
        foreach (ProcessEntry entry in scan)
        {
            if (entry.IsSystem && ShowSystem.IsChecked != true) continue;
            string status;
            Brush brush;
            if (entry.IsSystem) { status = "已排除 · " + entry.Reason; brush = SoftBrush; }
            else if (injected.ContainsKey(entry.Pid)) { status = "已注入"; brush = MintBrush; }
            else { status = "普通应用"; brush = SoftBrush; }
            rows.Add(new StealthProcessRow(entry, status, brush));
        }
        selected = rows.FirstOrDefault(row => row.Entry.Pid == previous) ?? rows.FirstOrDefault(row => !row.Entry.IsSystem);
        ProcessList.ItemsSource = rows;
        ProcessList.SelectedItem = selected;
        Counts.Text = $"普通应用 {CandidateCount}  ·  已排除其他进程 {ExcludedCount}";
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var row = ProcessList.SelectedItem as StealthProcessRow;
        selected = row;
        InjectButton.IsEnabled = row != null && !row.Entry.IsSystem && !disposed;
        if (row == null) SelectedPath.Text = "选择要注入的普通应用。";
        else if (row.Entry.IsSystem) SelectedPath.Text = "已排除（仅查看）：" + row.Entry.Reason;
        else SelectedPath.Text = injected.ContainsKey(row.Entry.Pid) ? "已注入：" + row.Entry.Path : row.Entry.Path;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void ShowSystemClick(object sender, RoutedEventArgs e) => RefreshRows();

    private void RefreshClick(object sender, RoutedEventArgs e)
    {
        RefreshList();
        Message?.Invoke($"扫描完成：普通应用 {CandidateCount} 个，已排除系统进程 {ExcludedCount} 个。");
    }

    private void HideSelfClick(object sender, RoutedEventArgs e) => HideSelfRequested?.Invoke();

    private void AutoHideClick(object sender, RoutedEventArgs e)
    {
        if (!bound) AutoHideChanged?.Invoke(AutoHide.IsChecked == true);
    }

    private void AutoInjectClick(object sender, RoutedEventArgs e)
    {
        if (!bound) AutoInjectChanged?.Invoke(AutoInject.IsChecked == true);
    }

    // 启动时自动注入：只随机挑一个普通应用，跳过系统、游戏和反作弊进程。
    internal void AutoInjectOne()
    {
        if (disposed) return;
        RefreshList();
        var targets = scan.Where(entry => !entry.IsSystem && !injected.ContainsKey(entry.Pid)).ToList();
        if (targets.Count == 0) { Message?.Invoke("启动自动注入：没有可注入的普通应用。"); return; }
        ProcessEntry entry = targets[Random.Shared.Next(targets.Count)];
        _ = InjectManyAsync(new List<ProcessEntry> { entry }, Options, $"启动自动注入（{entry.Name}）");
    }

    // 主进程自身也注入隐藏载荷：不拉工作子进程，只让载荷进入内存并擦除其 PE 头。
    internal void SelfInject()
    {
        if (disposed) return;
        int pid = Environment.ProcessId;
        if (injected.ContainsKey(pid) && IsAlive(pid)) return;
        _ = InjectSelfAsync(pid, Options with { HideChild = false, EraseHeaders = true });
    }

    private async Task InjectSelfAsync(int pid, StealthOptions options)
    {
        // 起一个短暂的自旋线程，让注入器优先劫持它执行载荷后恢复，避免退回新建隐藏线程。
        int stop = 0, ready = 0;
        var spinner = new Thread(() =>
        {
            Volatile.Write(ref ready, 1);
            int spin = 0;
            while (Volatile.Read(ref stop) == 0) { spin = unchecked(spin + 1); Thread.SpinWait(10); }
        }) { IsBackground = true };
        spinner.Start();
        while (Volatile.Read(ref ready) == 0) Thread.Sleep(1);
        Thread.Sleep(20);
        InjectionResult result;
        try { result = await Task.Run(() => StealthInjector.Inject(pid, options)); }
        catch (Exception ex) { result = new InjectionResult(false, pid, "主进程", ex.Message); }
        finally { Volatile.Write(ref stop, 1); spinner.Join(500); }
        if (disposed) return;
        Record(new StealthRecordRow(result));
        if (result.Ok) injected[pid] = result;
        UpdateSelfState();
        RefreshRows();
        Message?.Invoke(result.Ok ? $"主进程：{result.Message}" : $"主进程注入失败：{result.Message}");
    }

    private async Task InjectManyAsync(List<ProcessEntry> targets, StealthOptions options, string label)
    {
        var results = await Task.Run(() =>
        {
            var list = new List<(ProcessEntry Entry, InjectionResult Result)>();
            foreach (ProcessEntry entry in targets)
            {
                try { list.Add((entry, StealthInjector.Inject(entry.Pid, options))); }
                catch (Exception) { }
            }
            return list;
        });
        if (disposed) return;
        int succeeded = 0;
        foreach (var (entry, result) in results)
        {
            Record(new StealthRecordRow(result));
            if (result.Ok) { injected[entry.Pid] = result; succeeded++; }
        }
        RefreshRows();
        Message?.Invoke($"{label}：已注入 {succeeded}/{targets.Count} 个普通应用。");
    }

    private void AuditClick(object sender, RoutedEventArgs e)
    {
        var reports = new List<AuditReport> { StealthAudit.InspectProcess(Environment.ProcessId) };
        foreach (InjectionResult injection in injected.Values.ToArray())
            if (IsAlive(injection.Pid)) reports.Add(StealthAudit.InspectInjection(injection.Pid, injection.ModuleBase));
        foreach (AuditReport report in reports) ShowReport(report);
        Message?.Invoke(string.Join("；", reports.Select(report => report.Summary)));
    }

    private void ShowReport(AuditReport report)
    {
        foreach (AuditFinding finding in report.Findings) Record(new StealthRecordRow(report, finding));
    }

    private void InjectClick(object sender, RoutedEventArgs e)
    {
        if (selected is { Entry.IsSystem: false }) InjectOne(selected.Entry);
    }

    private void InjectOne(ProcessEntry entry)
    {
        if (injected.ContainsKey(entry.Pid)) { Message?.Invoke($"{entry.Name} 已注入，跳过。"); return; }
        InjectionResult result = StealthInjector.Inject(entry.Pid, Options);
        Record(new StealthRecordRow(result));
        if (result.Ok) injected[entry.Pid] = result;
        RefreshRows();
        Message?.Invoke(result.Ok ? $"{entry.Name}：{result.Message}" : $"{entry.Name} 注入失败：{result.Message}");
    }

    private void InjectAllClick(object sender, RoutedEventArgs e)
    {
        var targets = scan.Where(entry => !entry.IsSystem && !injected.ContainsKey(entry.Pid)).ToList();
        if (targets.Count == 0) { Message?.Invoke("没有待注入的普通应用。"); return; }
        int succeeded = 0;
        foreach (ProcessEntry entry in targets)
        {
            InjectionResult result = StealthInjector.Inject(entry.Pid, Options);
            Record(new StealthRecordRow(result));
            if (result.Ok) { injected[entry.Pid] = result; succeeded++; }
        }
        RefreshRows();
        Message?.Invoke($"已注入 {succeeded}/{targets.Count} 个普通应用。");
    }

    private void Record(StealthRecordRow row)
    {
        if (records.Count == 0 || NoRecords.Visibility != Visibility.Collapsed) NoRecords.Visibility = Visibility.Collapsed;
        records.Insert(0, row);
        while (records.Count > 30) records.RemoveAt(records.Count - 1);
    }

    public void Dispose() => disposed = true;

    private static Brush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
