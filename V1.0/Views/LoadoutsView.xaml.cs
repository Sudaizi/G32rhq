using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FusionDesk.Views;

public partial class LoadoutsView : UserControl
{
    private sealed record Row(OperatorInfo Info, Brush Tile, Brush Accent, string Star);
    private static readonly string[] Colors = ["#68E3C3","#97BAFF","#F0B981","#C2AAF7","#82D0EF","#F39DAB"];
    private bool favoritesOnly, updating;
    private Catalog catalog = null!;
    private DeskConfig data = null!;
    public event Action? Edited;
    public event Action? OpenVision;
    public event Action? OpenSense;

    public LoadoutsView()
    {
        InitializeComponent();
        Primary.Edited += OnEdit;
        Secondary.Edited += OnEdit;
    }

    public void Bind(Catalog library, DeskConfig config)
    {
        catalog = library;
        data = config;
        favoritesOnly = false;
        Search.Clear();
        RefreshList(true);
        ShowCurrent();
    }

    private void RefreshList(bool scroll)
    {
        if (data == null) return;
        updating = true;
        string q = Search.Text.Trim();
        bool Matches(string value) => value.Contains(q, StringComparison.OrdinalIgnoreCase);
        var selection = catalog.Operators.Where(o => (!favoritesOnly || data.Favorites.Contains(o.Id)) &&
            (Matches(o.Id) || Matches(o.Alias) || o.Primary.Concat(o.Secondary).Any(Matches)));
        Row AsRow(OperatorInfo o)
        {
            int index = o.Id.Aggregate(0,(sum,c) => (sum * 17 + c) % Colors.Length);
            Color color = (Color)ColorConverter.ConvertFromString(Colors[index]);
            return new(o,new SolidColorBrush(Color.FromArgb(31,color.R,color.G,color.B)),new SolidColorBrush(color),
                data.Favorites.Contains(o.Id) ? "★" : "");
        }
        var rows = selection.Select(AsRow).ToArray();
        Count.Text = rows.Length.ToString();
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = favoritesOnly && q == "" ? "还没有收藏的干员\n点击干员名称旁的星标添加" : "没有匹配的干员";
        Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Filter.Foreground = (Brush)FindResource(favoritesOnly ? "Amber" : "Soft");
        FilterIcon.Fill = favoritesOnly ? Filter.Foreground : Brushes.Transparent;
        Roster.ItemsSource = rows;
        Roster.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == data.Current);
        if (scroll && Roster.SelectedItem != null) Roster.ScrollIntoView(Roster.SelectedItem);
        updating = false;
    }

    private void ShowCurrent()
    {
        var op = catalog.Get(data.Current);
        NameLabel.Text = op.Id;
        Alias.Text = op.Alias.Length > 0 ? op.Alias : "干员配置";
        bool pinned = data.Favorites.Contains(op.Id);
        Pin.ToolTip = pinned ? "取消收藏" : "收藏干员";
        Pin.Foreground = (Brush)FindResource(pinned ? "Amber" : "Soft");
        Star.Fill = pinned ? Pin.Foreground : Brushes.Transparent;
        var loadout = data.For(op);
        loadout.NormalizeActive();
        Primary.ShowSlot(catalog, data, op, loadout.Primary, false);
        Secondary.ShowSlot(catalog, data, op, loadout.Secondary, true);
        RefreshSlot(false);
    }

    internal void RefreshClicks(bool supported)
    {
        Primary.ClickEnabled.IsEnabled=Secondary.ClickEnabled.IsEnabled=supported;
        Primary.RefreshClick();
        Secondary.RefreshClick();
    }

    public void UpdateScale()
    {
        var slot = data.For(catalog.Get(data.Current)).Active();
        string scope = slot.Read(catalog).Scope;
        bool baseMode = slot.Board.Mode == 1;
        var sensitivity = data.EffectiveSensitivity;
        var values = sensitivity.Convert(baseMode ? "基础" : scope == WeaponInfo.None ? "1.0x" : scope);
        ActiveScope.Text = sensitivity.Enabled
            ? (baseMode ? "基础倍率" : scope == WeaponInfo.None ? "1.0× 参数" : scope.Replace("x","×") + "  开镜") + "  ·  换算系数"
            : "换算已关闭";
        X.Text = values.X.ToString("0.0000");
        Y.Text = values.Y.ToString("0.0000");
    }

    private void OnEdit()
    {
        if (data.For(catalog.Get(data.Current)).NormalizeActive()) RefreshSlot(false);
        UpdateScale();
        Edited?.Invoke();
    }

    internal void RefreshSlot(bool animate)
    {
        bool secondary = data.For(catalog.Get(data.Current)).SecondaryActive;
        updating = true;
        ActiveSlot.SelectedIndex = secondary ? 1 : 0;
        updating = false;
        PrimaryColumn.Width = new GridLength(secondary ? 1 : 1.1,GridUnitType.Star);
        SecondaryColumn.Width = new GridLength(secondary ? 1.1 : 1,GridUnitType.Star);
        Primary.SetActive(!secondary,animate);
        Secondary.SetActive(secondary,animate);
        UpdateScale();
    }

    internal void SelectWeapon(bool secondary)
    {
        var current = data.For(catalog.Get(data.Current));
        bool changed = current.SetActive(secondary);
        RefreshSlot(true);
        if (changed) Edited?.Invoke();
    }

    private void SwitchSlot(object sender, SelectionChangedEventArgs e)
    {
        if (updating || data == null || ActiveSlot.SelectedIndex < 0) return;
        SelectWeapon(ActiveSlot.SelectedIndex == 1);
    }

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Roster.SelectedItem is not Row selected || data.Current == selected.Info.Id) return;
        data.Current = selected.Info.Id;
        ShowCurrent();
        Edited?.Invoke();
    }

    private void Favorite(object sender, RoutedEventArgs e)
    {
        if (!data.Favorites.Add(data.Current)) data.Favorites.Remove(data.Current);
        RefreshList(true);
        ShowCurrent();
        Edited?.Invoke();
    }

    private void ToggleFavorites(object sender, RoutedEventArgs e) { favoritesOnly = !favoritesOnly; RefreshList(true); }
    private void SearchChanged(object sender, TextChangedEventArgs e) => RefreshList(false);
    private void ClearClicked(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Search.Clear();
        if (e.Key == Key.Enter && Roster.Items.Count > 0) Roster.SelectedIndex = 0;
    }
    private void Recognize(object sender, RoutedEventArgs e) => OpenVision?.Invoke();
    private void Adjust(object sender, RoutedEventArgs e) => OpenSense?.Invoke();
}
