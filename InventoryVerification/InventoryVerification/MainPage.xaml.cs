using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using InventoryVerification.Services;
using InventoryVerification.Shared.Models;

namespace InventoryVerification;

public partial class MainPage : ContentPage
{
    private WebServerService? _webServer;
    private List<InventorySheet> _allSheets = new();

    // 当前操作状态
    private InventorySheet? _currentSheet;
    private string _currentLocation = "";
    private InventoryItem? _currentItem = null;

    // 本地保存路径
    private readonly string _savePath = Path.Combine(FileSystem.AppDataDirectory, "inventory_state.json");

    public MainPage()
    {
        InitializeComponent();
        GetLocalIpAddress();
        LoadSavedData(); // 启动时尝试加载暂停的数据
    }

    // ================= 网络服务逻辑 =================
    private void GetLocalIpAddress()
    {
        try
        {
            var networkInterfaces = NetworkInterface.GetAllNetworkInterfaces();
            var activeInterface = networkInterfaces.FirstOrDefault(ni =>
                ni.OperationalStatus == OperationalStatus.Up &&
                ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel);

            if (activeInterface != null)
            {
                var ipProperties = activeInterface.GetIPProperties();
                var ipv4Address = ipProperties.UnicastAddresses.FirstOrDefault(addr => addr.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ipv4Address != null)
                {
                    IpLabel.Text = $"http://{ipv4Address.Address}:8080";
                    return;
                }
            }
            IpLabel.Text = "未连接到局域网，请检查 Wi-Fi";
        }
        catch
        {
            IpLabel.Text = "无法获取 IP 地址";
        }
    }

    private void OnStartClicked(object? sender, EventArgs e)
    {
        if (_webServer == null)
        {
            try
            {
                _webServer = new WebServerService();
                _webServer.OnFileUploaded += (fileName) =>
                {
                    Dispatcher.Dispatch(() =>
                    {
                        // 收到新文件，覆盖当前内存数据
                        _allSheets = _webServer.CurrentSheets;
                        UpdateSheetPicker();
                        UpdateStatus();

                        UploadPanel.IsVisible = true;
                        int total = _allSheets.Sum(s => s.TotalCount);
                        UploadInfoLabel.Text = $"✅ 已接收文件: {fileName}\n总数据: {total} 条";
                        EnterScanBtn.IsVisible = true;
                    });
                };

                _webServer.Start(8080);
                StartBtn.Text = "停止网络服务";
                StartBtn.BackgroundColor = Colors.Red;
                StatusLabel.Text = "服务运行中...";
            }
            catch (Exception ex)
            {
                StatusLabel.Text = $"启动失败: {ex.Message}";
            }
        }
        else
        {
            _webServer.Stop();
            _webServer = null;
            StartBtn.Text = "启动网络服务";
            StartBtn.BackgroundColor = Color.FromArgb("#28a745");
            StatusLabel.Text = "服务已停止";
            UploadPanel.IsVisible = false;
            EnterScanBtn.IsVisible = false;
        }
    }

    // ================= 界面切换与初始化 =================
    private void OnEnterScanClicked(object? sender, EventArgs e)
    {
        ServerPanel.IsVisible = false;
        ScanPanel.IsVisible = true;

        UpdateSheetPicker();
        ResetScanState();
        LocationEntry.Focus();
    }

    private void OnExitScanClicked(object? sender, EventArgs e)
    {
        ScanPanel.IsVisible = false;
        ServerPanel.IsVisible = true;
    }

    private void UpdateSheetPicker()
    {
        if (_allSheets == null || !_allSheets.Any()) return;

        AreaPicker.ItemsSource = _allSheets.Select(s => s.AreaName).ToList();
        if (AreaPicker.SelectedIndex < 0 && _allSheets.Any())
        {
            AreaPicker.SelectedIndex = 0;
        }
        _currentSheet = _allSheets.ElementAtOrDefault(AreaPicker.SelectedIndex);
    }

    private void OnAreaChanged(object? sender, EventArgs e)
    {
        if (AreaPicker.SelectedIndex < 0) return;
        _currentSheet = _allSheets.ElementAtOrDefault(AreaPicker.SelectedIndex);
        ResetScanState();
        UpdateStatus();
    }

    private void ResetScanState()
    {
        _currentLocation = "";
        _currentItem = null;
        LocationEntry.Text = "";
        MaterialEntry.Text = "";

        LocationStatusLabel.Text = "当前步骤：扫描库位";
        LocationStatusLabel.TextColor = Color.FromArgb("#d9534f");
        LocationEntry.Placeholder = "请扫描或输入库位，按回车确认";
        LocationEntry.IsEnabled = true;

        MaterialStatusLabel.Text = "当前步骤：扫描物料";
        MaterialStatusLabel.TextColor = Colors.Gray;
        MaterialEntry.Placeholder = "等待库位确认...";
        MaterialFrame.IsEnabled = false;

        ItemInfoFrame.IsVisible = false;
        ActionGrid.IsVisible = false;
        ScanItemList.IsVisible = false;
    }

    // ================= 扫码与切换库位逻辑 =================

    private async void OnLocationCompleted(object? sender, EventArgs e)
    {
        var loc = LocationEntry.Text?.Trim();
        if (string.IsNullOrEmpty(loc) || _currentSheet == null) return;

        // 1. 校验之前库位的数据
        if (!string.IsNullOrEmpty(_currentLocation))
        {
            var prevItems = _currentSheet.GetItemsByLocation(_currentLocation);
            var unscannedCount = prevItems.Count(i => i.State == ConfirmState.NotScanned);

            if (unscannedCount > 0)
            {
                bool confirm = await DisplayAlertAsync("警告",
                    $"原库位 {_currentLocation} 还有 {unscannedCount} 个物料未盘点！\n是否确认切换？",
                    "确认切换", "取消");
                if (!confirm)
                {
                    LocationEntry.Text = _currentLocation;
                    return;
                }
            }
        }

        // 2. 校验新库位
        var items = _currentSheet.GetItemsByLocation(loc);
        if (items == null || !items.Any())
        {
            bool isUnexpected = await DisplayAlertAsync("未找到库位",
                $"当前区域清单中没有库位：{loc}\n\n是否将此库位作为【账外区域】进行扫描？",
                "是，开始扫描", "否，取消");

            if (!isUnexpected)
            {
                LocationEntry.Text = "";
                return;
            }
            // 账外库位可以继续，但列表为空
        }

        // 3. 锁定新库位，加载数据
        _currentLocation = loc;
        LocationStatusLabel.Text = $"✅ 库位已锁定：{loc}";
        LocationStatusLabel.TextColor = Colors.Green;
        LocationEntry.IsEnabled = false;

        // 显示该库位下的所有物料
        ScanItemList.ItemsSource = items;
        ScanItemList.IsVisible = true;

        MaterialFrame.IsEnabled = true;
        MaterialEntry.Focus();
    }

    private async void OnMaterialCompleted(object? sender, EventArgs e)
    {
        var matCode = MaterialEntry.Text?.Trim();
        if (string.IsNullOrEmpty(matCode) || _currentSheet == null) return;

        var item = _currentSheet.FindItem(_currentLocation, matCode);

        // 1. 找不到物料的情况（账外）
        if (item == null)
        {
            bool isUnexpected = await DisplayAlertAsync("未找到物料",
                $"库位 {_currentLocation} 的清单中没有物料：{matCode}\n\n是否作为【账外物料】进行记录？",
                "是，记录账外", "否，取消");

            if (!isUnexpected)
            {
                MaterialEntry.Text = "";
                MaterialEntry.Focus();
                return;
            }

            item = new InventoryItem
            {
                Area = _currentSheet.AreaName,
                Location = _currentLocation,
                MaterialCode = matCode,
                Description = "账外物料",
                ExpectedQuantity = 0,
                Unit = "",
                IsUnexpected = true
            };
            _currentSheet.Items.Add(item);

            // 刷新列表
            ScanItemList.ItemsSource = null;
            ScanItemList.ItemsSource = _currentSheet.GetItemsByLocation(_currentLocation);
        }

        // 2. 重复扫描检查
        if (item.State != ConfirmState.NotScanned && !item.IsUnexpected)
        {
            bool reScan = await DisplayAlertAsync("重复扫描",
                $"物料 {matCode} 已经盘过（状态：{item.StateText}）。\n是否修改之前的记录？",
                "修改", "取消");
            if (!reScan)
            {
                MoveToNextMaterial();
                return;
            }
        }

        _currentItem = item;

        // 显示物料信息
        ItemDescLabel.Text = item.Description;
        ItemCodeLabel.Text = $"编码: {item.MaterialCode} | 单位: {item.Unit} | PO: {item.PoNumber}";
        ItemQtyLabel.Text = item.IsUnexpected ? "系统数量: 0 (账外)" : $"系统数量: {item.ExpectedQuantity}";

        ItemInfoFrame.IsVisible = true;
        ActionGrid.IsVisible = true;
        MaterialEntry.IsEnabled = false;

        // 如果是账外物料，直接弹窗要求输入数量
        if (item.IsUnexpected)
        {
            ShowUnexpectedQuantityPrompt();
        }
    }

    // ================= 确认操作逻辑 =================

    // 浮动提示 (需在 XAML 或 NuGet 中实现，此处用自带的 DisplayAlertAsync 替代)
    private async Task ShowToast(string message)
    {
        // 如果你后续引入了 CommunityToolkit.Maui，可以改为 Toast.Make(message).Show();
        // 目前为了减少点击，我们使用无按钮的自动消失提示逻辑。
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            // 如果不需要强确认，可以用 DisplaySnackbar
            await DisplayAlertAsync("提示", message, "OK");
        });
    }

    private async void OnOkClicked(object? sender, EventArgs e)
    {
        if (_currentItem == null) return;

        if (!ConfirmQuantitySwitch.IsToggled)
        {
            // 仅核对模式
            _currentItem.State = ConfirmState.Ok;
            if (!_currentItem.IsUnexpected) _currentItem.ActualQuantity = null;
            _currentItem.ScannedAt = DateTime.Now;

            await ShowToast("已确认该物料存在！");
            MoveToNextMaterial();
        }
        else
        {
            // 数量确认模式
            _currentItem.State = ConfirmState.Ok;
            _currentItem.ActualQuantity = _currentItem.ExpectedQuantity;
            _currentItem.ScannedAt = DateTime.Now;

            await ShowToast("盘点一致，已记录！");
            MoveToNextMaterial();
        }
    }

    private async void OnNcClicked(object? sender, EventArgs e)
    {
        if (_currentItem == null) return;

        // 输入实际数量 (小数支持)
        string result = await DisplayPromptAsync("数量不符",
            $"请输入物料 {_currentItem.MaterialCode} 的实际数量 (单位: {_currentItem.Unit})：",
            "确认", "取消",
            keyboard: Keyboard.Numeric,
            initialValue: _currentItem.ExpectedQuantity.ToString());

        if (!string.IsNullOrEmpty(result) && decimal.TryParse(result, out decimal actualQty))
        {
            _currentItem.State = ConfirmState.NotOk;
            _currentItem.ActualQuantity = actualQty;
            _currentItem.ScannedAt = DateTime.Now;

            await ShowToast($"已记录差异：实际数量 {actualQty}");
            MoveToNextMaterial();
        }
    }

    private async void ShowUnexpectedQuantityPrompt()
    {
        string result = await DisplayPromptAsync("记录账外数量",
            $"请输入物料 {_currentItem?.MaterialCode} 的实际数量：",
            "确认", "取消",
            keyboard: Keyboard.Numeric,
            initialValue: "1");

        if (!string.IsNullOrEmpty(result) && decimal.TryParse(result, out decimal qty))
        {
            _currentItem!.State = ConfirmState.NotOk;
            _currentItem.ActualQuantity = qty;
            _currentItem.ScannedAt = DateTime.Now;

            await ShowToast($"已记录账外物料：实际数量 {qty}");
            MoveToNextMaterial();
        }
        else
        {
            if (_currentItem != null && _currentItem.IsUnexpected)
            {
                _currentSheet?.Items.Remove(_currentItem);
                ScanItemList.ItemsSource = null;
                ScanItemList.ItemsSource = _currentSheet?.GetItemsByLocation(_currentLocation);
            }
            MoveToNextMaterial();
        }
    }

    private void MoveToNextMaterial()
    {
        _currentItem = null;
        MaterialEntry.Text = "";
        MaterialEntry.IsEnabled = true;
        MaterialEntry.Focus();

        ItemInfoFrame.IsVisible = false;
        ActionGrid.IsVisible = false;

        UpdateStatus();
    }

    private void OnSwitchToggled(object? sender, ToggledEventArgs e)
    {
        if (e.Value)
        {
            BtnNc.IsVisible = true;
            BtnOk.Text = "🟢 OK (一致)";
        }
        else
        {
            BtnNc.IsVisible = false;
            BtnOk.Text = "✅ 确认有此物料";
        }
    }

    // ================= 批量确认逻辑 =================

    // 库位内所有物料一键全选/确认 (简略版，对应需求9)
    private async void OnConfirmAllClicked(object? sender, EventArgs e)
    {
        if (_currentSheet == null || string.IsNullOrEmpty(_currentLocation)) return;

        var items = _currentSheet.GetItemsByLocation(_currentLocation);
        var unscanned = items.Where(i => i.State == ConfirmState.NotScanned).ToList();

        if (!unscanned.Any())
        {
            await ShowToast("当前库位已全部盘点完毕！");
            return;
        }

        bool confirm = await DisplayAlertAsync("一键确认",
            $"确定要将库位 {_currentLocation} 下 {unscanned.Count} 个未盘物料全部标记为 OK 吗？",
            "确定全盘", "取消");

        if (confirm)
        {
            foreach (var item in unscanned)
            {
                item.State = ConfirmState.Ok;
                item.ActualQuantity = ConfirmQuantitySwitch.IsToggled ? item.ExpectedQuantity : null;
                item.ScannedAt = DateTime.Now;
            }
            await ShowToast($"已批量确认 {unscanned.Count} 个物料");
            UpdateStatus();
        }
    }

    // ================= 数据持久化 =================

    private void UpdateStatus()
    {
        if (_currentSheet == null) return;
        int total = _currentSheet.TotalCount;
        int confirmed = _currentSheet.ConfirmedCount;
        StatusLabel.Text = $"区域: {_currentSheet.AreaName} | 总计: {total} | 已盘: {confirmed}";
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        try
        {
            if (_allSheets == null || !_allSheets.Any()) return;

            // 序列化为 JSON 保存
            var json = JsonSerializer.Serialize(_allSheets);
            await File.WriteAllTextAsync(_savePath, json);

            // 同时让 WebServer 更新内存里的数据，以便导出
            if (_webServer != null)
            {
                _webServer.CurrentSheets = _allSheets;
            }

            await ShowToast("数据已保存到本地！");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("错误", $"保存失败: {ex.Message}", "确定");
        }
    }

    private void LoadSavedData()
    {
        try
        {
            if (File.Exists(_savePath))
            {
                var json = File.ReadAllText(_savePath);
                var savedSheets = JsonSerializer.Deserialize<List<InventorySheet>>(json);
                if (savedSheets != null && savedSheets.Any())
                {
                    _allSheets = savedSheets;
                    EnterScanBtn.IsVisible = true;
                    UpdateStatus();
                }
            }
        }
        catch
        {
            // 读取失败就忽略，等待用户重新上传
        }
    }
}