using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace HonorControl;

public sealed partial class MainWindow
{
    private static readonly string[] HomeCardKeys = ["performance", "fan", "gpu", "charge"];
    private readonly DispatcherTimer _homeTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly HashSet<string> _hiddenHomeCards = [];
    private bool _editingHome, _homeRefreshing;
    private int _homeTicks;
    private static string HomeLayoutFile => Path.Combine(AppPaths.UserState, "home-layout.json");

    private Border HomeCard(string key) => key switch
    {
        "fan" => HomeFanCard,
        "gpu" => HomeGpuCard,
        "charge" => HomeChargeCard,
        _ => HomePerformanceCard
    };

    private StackPanel HomeEditBar(string key) => key switch
    {
        "fan" => HomeFanEditBar,
        "gpu" => HomeGpuEditBar,
        "charge" => HomeChargeEditBar,
        _ => HomePerformanceEditBar
    };

    private CheckBox HomeVisibleCheck(string key) => key switch
    {
        "fan" => HomeFanVisible,
        "gpu" => HomeGpuVisible,
        "charge" => HomeChargeVisible,
        _ => HomePerformanceVisible
    };

    private static string HomeCardKey(Border card) => card.Name switch
    {
        "HomeFanCard" => "fan",
        "HomeGpuCard" => "gpu",
        "HomeChargeCard" => "charge",
        _ => "performance"
    };

    private void LoadHomeLayout()
    {
        try
        {
            if (File.Exists(HomeLayoutFile))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(HomeLayoutFile));
                var root = document.RootElement;
                if (root.TryGetProperty("Order", out var order) && order.ValueKind == JsonValueKind.Array)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var item in order.EnumerateArray())
                    {
                        string? key = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                        if (key is null || Array.IndexOf(HomeCardKeys, key) < 0 || !seen.Add(key)) continue;
                        var card = HomeCard(key);
                        HomeCards.Children.Remove(card);
                        HomeCards.Children.Add(card);
                    }
                }
                if (root.TryGetProperty("Hidden", out var hidden) && hidden.ValueKind == JsonValueKind.Array)
                    foreach (var item in hidden.EnumerateArray())
                    {
                        string? key = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                        if (key is not null && Array.IndexOf(HomeCardKeys, key) >= 0) _hiddenHomeCards.Add(key);
                    }
            }
        }
        catch { }
        ApplyHomeVisibility();
    }

    private void SaveHomeLayout()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.UserState);
            string[] order = HomeCards.Children.OfType<Border>().Select(HomeCardKey).ToArray();
            File.WriteAllText(HomeLayoutFile, JsonSerializer.Serialize(new
            {
                Order = order,
                Hidden = _hiddenHomeCards.OrderBy(key => key, StringComparer.Ordinal).ToArray()
            }));
        }
        catch { }
    }

    private void ApplyHomeVisibility()
    {
        foreach (string key in HomeCardKeys)
        {
            var card = HomeCard(key);
            bool hidden = _hiddenHomeCards.Contains(key);
            card.Visibility = hidden && !_editingHome ? Visibility.Collapsed : Visibility.Visible;
            card.Opacity = hidden && _editingHome ? 0.5 : 1;
        }
    }

    private void EditHome_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SetHomeEditMode(EditHomeToggle.IsChecked == true);
    }

    private void SetHomeEditMode(bool editing)
    {
        _editingHome = editing;
        foreach (string key in HomeCardKeys)
        {
            HomeEditBar(key).Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            HomeVisibleCheck(key).IsChecked = !_hiddenHomeCards.Contains(key);
        }
        ApplyHomeVisibility();
        HomeEditHint.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        ResetHomeLayoutButton.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        EditHomeToggle.Content = L.T(editing ? "完成" : "编辑排版");
        if (!editing) SaveHomeLayout();
    }

    private void HomeCardUp_Click(object sender, RoutedEventArgs e) => MoveHomeCard((string)((FrameworkElement)sender).Tag, -1);
    private void HomeCardDown_Click(object sender, RoutedEventArgs e) => MoveHomeCard((string)((FrameworkElement)sender).Tag, 1);

    private void MoveHomeCard(string key, int delta)
    {
        var card = HomeCard(key);
        int index = HomeCards.Children.IndexOf(card);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= HomeCards.Children.Count) return;
        HomeCards.Children.RemoveAt(index);
        HomeCards.Children.Insert(target, card);
        SaveHomeLayout();
    }

    private void HomeCardVisible_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box) return;
        if (box.IsChecked == true) _hiddenHomeCards.Remove(key); else _hiddenHomeCards.Add(key);
        ApplyHomeVisibility();
        SaveHomeLayout();
    }

    private void ResetHomeLayout_Click(object sender, RoutedEventArgs e)
    {
        _hiddenHomeCards.Clear();
        foreach (string key in HomeCardKeys)
        {
            var card = HomeCard(key);
            HomeCards.Children.Remove(card);
            HomeCards.Children.Add(card);
            HomeVisibleCheck(key).IsChecked = true;
        }
        ApplyHomeVisibility();
        SaveHomeLayout();
    }

    private async void HomeTick(object? sender, object e)
    {
        if (!_ready || _busy || _closing || _homeRefreshing || !AppWindow.IsVisible || HomePage.Visibility != Visibility.Visible || !_backend.IsConnected) return;
        _homeRefreshing = true;
        try
        {
            UpdateFirmware(await _backend.HardwareAsync("firmware-status"));
            if (++_homeTicks % 5 == 0) await RefreshHomeAuxiliaryAsync();
        }
        catch (Exception ex) { HomeModeFootnote.Text = Friendly(ex); }
        finally { _homeRefreshing = false; }
    }

    private async Task RefreshHomeAsync()
    {
        if (!AppPaths.Installed && !_backend.IsConnected) { ResetHomeStatus(); return; }
        UpdateFirmware(await _backend.HardwareAsync("firmware-status"));
        await RefreshHomeAuxiliaryAsync();
    }

    private async Task RefreshHomeAuxiliaryAsync()
    {
        try { UpdateGpu(await _backend.GpuStatusAsync(), true); }
        catch (Exception ex) { HomeGpuNote.Text = Friendly(ex); }
        try { UpdateCharge(await _backend.HardwareAsync("charge-status")); }
        catch (Exception ex) { HomeChargeStatus.Text = Friendly(ex); }
    }

    private void ResetHomeStatus()
    {
        HomeModeText.Text = L.T("等待连接");
        HomeModeFootnote.Text = L.T("连接后读取实际模式");
        HomeGpuStateText.Text = "—";
        HomeGpuNote.Text = "";
        HomeChargeStatus.Text = "—";
        HomeCpuTemperature.Text = "— °C";
        HomeFan0Rpm.Text = "—"; HomeFan1Rpm.Text = "—";
        HomeFan0Target.Text = ""; HomeFan1Target.Text = "";
    }

    private async void HomeGpu_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string mode = (string)((ToggleButton)sender).Tag;
        await RunAsync(async () =>
        {
            try { UpdateGpu(await _backend.ConfigureGpuAsync(mode), true); }
            catch { UpdateGpu(await _backend.GpuStatusAsync(), true); throw; }
        }, L.T("显卡策略已保存。"));
    }
}