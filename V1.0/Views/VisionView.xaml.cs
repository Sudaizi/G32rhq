using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bitmap = System.Drawing.Bitmap;
using Screen = System.Windows.Forms.Screen;

namespace FusionDesk.Views;

public partial class VisionView : UserControl, IDisposable
{
    private sealed record Row(string Label, BitmapSource? Crop, string Raw, string Confidence, Brush Color, string Tip);
    private readonly CancellationTokenSource lifetime = new();
    private Catalog catalog = null!;
    private DeskConfig data = null!;
    private VisionCore core = null!;
    private Bitmap? frame;
    private BitmapSource? thumbnail;
    private BitmapSource[] snippets = [];
    private ScreenLayout template = null!;
    private bool binding, disposed;
    private string source = "";
    private VisionResult? result;
    internal Reading? Current { get; private set; }
    public bool IsBusy { get; private set; }
    public event Action? Applied;
    public event Action? SelectionApplied;
    public event Action? OpenSettings;
    public event Action? WatchChanged;
    public event Action<OperatorInfo>? Recognized;
    public event Action? Edited;
    public event Action<string>? Message;

    public VisionView()
    {
        InitializeComponent();
        Preview.Calibrated += Calibrated;
    }

    public void Bind(Catalog library, DeskConfig config)
    {
        binding = true;
        catalog = library;
        data = config;
        core ??= new VisionCore(catalog);
        Presets.ItemsSource = new[]{"自动匹配"}.Concat(catalog.Layouts.Select(p => p.DisplayName));
        Presets.SelectedIndex = Array.FindIndex(catalog.Layouts,p => p.Id == data.LayoutId) + 1;
        AdjustRegion.ItemsSource = new[]{"校准区域…"}.Concat(ScreenLayout.Labels.Select((name,i) => $"{i+1}  {name}"));
        AdjustRegion.SelectedIndex = 0;
        Weapons.IsChecked = data.RecognizeWeapons;
        binding = false;
        DropFrame();
        ShowLayout();
        ClearResult();
        SetBusy(false);
    }

    private void DropFrame()
    {
        frame?.Dispose();
        frame = null;
        thumbnail = null;
        snippets = [];
    }

    internal void RefreshGameLayout()
    {
        // 已显示的识别结果仍对应上次取图，下一次取图或重新识别才切换区域。
        if (!disposed && !IsBusy && frame == null && data.LayoutId.Length == 0) ShowLayout();
    }

    private void ShowLayout()
    {
        int w = frame?.Width ?? Screen.PrimaryScreen?.Bounds.Width ?? 1920;
        int h = frame?.Height ?? Screen.PrimaryScreen?.Bounds.Height ?? 1080;
        string? fromGame = data.LayoutId.Length == 0 ? data.GameValues?.Display.Match(catalog.Layouts,w,h) : null;
        template = catalog.Resolve(fromGame ?? data.LayoutId,w,h,data.Regions);
        Preview.Present(thumbnail,template);
        Prompt.Visibility = frame == null ? Visibility.Visible : Visibility.Collapsed;
        string fit = w==template.Width && h==template.Height ? "" : $"  ·  按 {template.Width}×{template.Height} 缩放";
        string edit = data.Regions.ContainsKey(template.Id) ? "  ·  已校准" : "";
        string origin = fromGame == null ? "" : "  ·  游戏配置";
        FrameHint.Text = (frame == null ? "模板" : source) + $"  ·  {w}×{h}   {template.Aspect}{origin}{fit}{edit}";
        FrameHint.ToolTip = FrameHint.Text;
        Calibration();
    }

    private void Calibration()
    {
        int index = AdjustRegion.SelectedIndex - 1;
        Preview.Select(frame == null ? -1 : index);
        CalibrationHint.Text = index < 0 || frame == null
            ? "如位置偏移，选择需校准的区域，再依次点击截图上的两个对角。"
            : $"依次点击「{ScreenLayout.Labels[index]}」左上角和右下角，将自动保存并重新识别。";
        Restore.IsEnabled = !IsBusy && data.Regions.ContainsKey(template.Id);
    }

    private void ClearResult(string? hint = null)
    {
        result = null;
        Current = null;
        Timing.Text = "";
        RenderResult(hint);
    }

    private void RenderResult(string? hint = null)
    {
        var r = Current;
        Rows.ItemsSource = ScreenLayout.Labels.Select((name,i) =>
        {
            var hit = r?.Fields[i];
            bool hasText = hit != null && !string.IsNullOrWhiteSpace(hit.Raw.Text);
            string text = i != 0 && !data.RecognizeWeapons ? "已停用" : hasText ? hit!.Raw.Text : "—";
            string tip = hasText ? $"{text}   →   {hit!.Match?.Value ?? "未匹配"}" : "未识别到文字";
            return new Row($"{i+1}   {name}", snippets.ElementAtOrDefault(i), text,
                hasText ? hit!.Raw.Confidence.ToString("0%") : "—",
                (Brush)FindResource(hit?.Match != null ? "Mint" : hasText ? "Amber" : "Muted"),tip);
        }).ToArray();
        if (r != null) Timing.Text = $"{r.ElapsedMs} ms";
        binding = true;
        string op = result?.Reading.Operator is { } detected ? "自动  ·  " + detected.Id : "自动  ·  未匹配";
        int selected = result == null ? 0 : Math.Max(0, Override.SelectedIndex);
        Override.ItemsSource = new[] { result == null ? "等待识别" : op }.Concat(catalog.Operators.Select(o =>
            o.Id + (o.Alias.Length > 0 ? "  ·  " + o.Alias : "")));
        Override.SelectedIndex = selected;
        binding = false;
        Override.IsEnabled = result != null && !IsBusy;
        MainResult.Text = r?.Primary ?? "—";
        SubResult.Text = r?.Secondary ?? "—";
        MainResult.ToolTip = MainResult.Text;
        SubResult.ToolTip = SubResult.Text;
        Explanation.Text = hint ?? (r == null ? "导入完整截图，或使用测试图检查本机识别效果。"
            : r.Operator == null ? "未匹配干员。请检查区域 1，或手动选择干员来核对武器。"
            : !data.RecognizeWeapons ? "仅识别干员。应用后会恢复该干员已保存的武器和配件。"
            : r.Conflict ? "两个区域的武器结果冲突。应用时会保留该槽的原配装。"
            : r.Primary == null || r.Secondary == null ? "只更新已匹配的武器，未匹配的槽位沿用该干员上次的配置。"
            : "干员和主副武器已匹配。应用后将恢复各自保存的配件。");
        Apply.IsEnabled = !IsBusy && Current?.Operator != null;
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        Weapons.IsEnabled = Presets.IsEnabled = Actions.IsEnabled = AutoApply.IsEnabled = !busy;
        AdjustRegion.IsEnabled = Again.IsEnabled = Preview.IsEnabled = !busy && frame != null;
        Restore.IsEnabled = !busy && data.Regions.ContainsKey(template.Id);
        Override.IsEnabled = !busy && result != null;
        Apply.IsEnabled = !busy && Current?.Operator != null;
    }

    private async Task Run(Func<Task> work)
    {
        if (IsBusy || disposed) return;
        SetBusy(true);
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!disposed)
            {
                ClearResult("本次识别未完成，请检查图片格式或屏幕设置。");
                Message?.Invoke("识别失败  " + e.Message);
            }
        }
        finally
        {
            if (!disposed) SetBusy(false);
            else { core.Dispose(); lifetime.Dispose(); }
        }
    }

    private async Task SetFrame(Bitmap image,string label,CancellationToken cancellation = default)
    {
        if (disposed) { image.Dispose(); return; }
        DropFrame();
        frame = image;
        source = label;
        thumbnail = Frames.Source(frame);
        AdjustRegion.SelectedIndex = 0;
        ShowLayout();
        await Analyze();
        if (!disposed && !cancellation.IsCancellationRequested && Current?.Operator is { } op) Recognized?.Invoke(op);
    }

    private async Task Analyze()
    {
        if (frame == null || disposed) return;
        ClearResult("正在本机识别…");
        Timing.Text = "识别中";
        var fields = Frames.Crop(frame,template);
        try
        {
            snippets = fields.Select(b => Frames.Source(b,450)).ToArray();
            bool matchWeapons = data.RecognizeWeapons;
            var read = await Task.Run(() => core.Read(fields,lifetime.Token,matchWeapons));
            if (disposed) return;
            result = read;
            Current = read.Reading;
            RenderResult();
        }
        finally { foreach (var field in fields) field.Dispose(); }
    }

    private async void WeaponsChanged(object sender,RoutedEventArgs e)
    {
        if (binding || IsBusy) return;
        data.RecognizeWeapons = Weapons.IsChecked==true;
        Edited?.Invoke();
        if (frame != null) await Run(Analyze);
        else RenderResult();
    }

    private async void PresetChanged(object sender,SelectionChangedEventArgs e)
    {
        if (binding || data==null || IsBusy || Presets.SelectedIndex<0) return;
        data.LayoutId = Presets.SelectedIndex == 0 ? "" : catalog.Layouts[Presets.SelectedIndex-1].Id;
        Edited?.Invoke();
        AdjustRegion.SelectedIndex = 0;
        ShowLayout();
        await Run(Analyze);
    }
    private void AdjustChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!binding && template!=null) Calibration();
    }
    private async void Calibrated(Area area)
    {
        int index = AdjustRegion.SelectedIndex-1;
        if (IsBusy || frame == null || index < 0) return;
        var regions = template.Regions.ToArray();
        regions[index] = area;
        data.Regions[template.Id] = regions;
        Edited?.Invoke();
        ShowLayout();
        await Run(Analyze);
    }
    private async void ResetLayout(object sender,RoutedEventArgs e)
    {
        data.Regions.Remove(template.Id);
        AdjustRegion.SelectedIndex = 0;
        Edited?.Invoke();
        ShowLayout();
        await Run(Analyze);
    }

    private void ChangeOperator(object sender,SelectionChangedEventArgs e)
    {
        if (binding || result == null || Override.SelectedIndex < 0) return;
        Current = Override.SelectedIndex == 0 ? result.Reading :
            NameMatcher.Resolve(catalog,result.Candidates,result.Reading.ElapsedMs,catalog.Operators[Override.SelectedIndex-1]);
        RenderResult();
    }
    private void Confirm(object sender,RoutedEventArgs e)
    {
        if (Current?.Operator == null || IsBusy) return;
        data.Apply(Current.Operator,Current.Primary,Current.Secondary);
        Applied?.Invoke();
    }

    internal Task Demo() => Run(() => SetFrame(Frames.Sample(catalog.Layouts.First(p => p.Id == template.Id)),"测试图"));
    private async void Example(object sender, RoutedEventArgs e) => await Demo();
    private async void Recheck(object sender,RoutedEventArgs e)
    {
        if (IsBusy) return;
        ShowLayout();
        await Run(Analyze);
        if (!disposed && Current?.Operator is { } op) Recognized?.Invoke(op);
    }
    private async void OpenImage(object sender,RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter="图片 (*.png;*.jpg;*.jpeg;*.bmp;*.jxr;*.avif)|*.png;*.jpg;*.jpeg;*.bmp;*.jxr;*.wdp;*.avif", Title="选择完整截图" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await LoadImage(dialog.FileName);
    }
    public Task LoadImage(string path) => Run(async () => await SetFrame(await Task.Run(() => Frames.FromImage(path)),"图片"));
    public Task PasteImage() => Run(async () =>
    {
        var image = Clipboard.GetImage();
        if (image == null) { Message?.Invoke("剪贴板中没有图片"); return; }
        await SetFrame(Frames.FromSource(image),"粘贴");
    });

    private void SettingsClick(object sender, RoutedEventArgs e) => OpenSettings?.Invoke();
    private void WatchClick(object sender, RoutedEventArgs e) => WatchChanged?.Invoke();

    internal void ShowSource(string folder,bool watching,bool apply,string status)
    {
        string name = folder.Length==0 ? "选择截图目录" : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        FolderName.Text = name;
        FolderName.ToolTip = folder;
        Watch.IsChecked = watching;
        AutoApply.IsChecked = apply;
        WatchStatus.Text = status;
        WatchStatus.ToolTip = folder;
    }

    internal async Task<bool> ProcessScreenshot(ScreenshotFile file,CancellationToken cancellation)
    {
        while (IsBusy && !disposed) await Task.Delay(40,cancellation);
        if (disposed || cancellation.IsCancellationRequested) return false;
        bool success = false;
        await Run(async () =>
        {
            var image = await Task.Run(file.Load,cancellation);
            if (disposed || cancellation.IsCancellationRequested) { image.Dispose(); return; }
            await SetFrame(image,"外部截图",cancellation);
            if (disposed || cancellation.IsCancellationRequested || Current?.Operator is not { } op) return;
            success = StableReading.Reliable(Current);
            if (!success || AutoApply.IsChecked != true) return;
            data.Apply(op,Current.Primary,Current.Secondary);
            SelectionApplied?.Invoke();
            Edited?.Invoke();
            Explanation.Text = "已自动应用 " + op.Id + " 的配装。未匹配的武器沿用原设置。";
        });
        return success;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        DropFrame();
        if (!IsBusy) { core.Dispose(); lifetime.Dispose(); }
    }
}
