using System.Threading.Tasks;
using System.Windows.Media;

namespace FusionDesk.Views;

public partial class BoardView
{
    internal void SetShortcut(string name)
    {
        powerKey=name;
        PowerHint.Text=name.Length==0 ? "快捷键已停用，可用右侧按钮开启或关闭当前配置。"
            : $"{name} 开启或关闭当前配置。仅连接板卡不会启用。";
        DisplayPower(link?.Status.Enabled==true);
    }

    private void DisplayPower(bool enabled)
    {
        bool on=enabled || sending;
        string label=stopping ? "关闭中…" : opening!=null ? "取消连接" : on ? "关闭" : "开启";
        Stop.Content=(powerKey.Length==0 ? "" : powerKey+"   ")+label;
        Stop.IsEnabled=!disconnecting && !stopping && (opening!=null || on || validNetwork);
        Stop.ToolTip=on ? "停止压枪和连点，保留板卡连接" : "按当前武器配置连接并启用板卡";
        Stop.Foreground=(Brush)FindResource(on ? "Error" : "Mint");
        Stop.Background=(Brush)FindResource(on ? "Raised" : "Tint");
        Stop.BorderBrush=(Brush)FindResource(on ? "Error" : "Mint");
    }

    // 快捷键、板卡页和托盘走同一条路径。再次按键优先取消连接或停止正在下发的配置。
    internal async Task ToggleAsync()
    {
        if (disconnecting || stopping) return;
        if (opening!=null) { opening.Cancel(); return; }
        if (sending || link?.Status.Enabled==true)
        {
            await StopAsync();
            return;
        }
        if (!validNetwork || candidate==null)
        {
            Message?.Invoke(!validNetwork ? NetworkNote.Text : validation ?? "请先核对武器配置。");
            return;
        }
        if (link==null) await ConnectAsync();
        if (!Connected || stopping || disconnecting) return;
        if (Submit.IsEnabled) await SendAsync(true);
        else Message?.Invoke(Tip.Text);
    }
}
