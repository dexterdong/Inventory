using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using InventoryVerification.Services;
using InventoryVerification.Shared.Models;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;

namespace InventoryVerification;

public partial class MainPage : ContentPage
{
    private WebServerService? _webServer;
    private List<InventorySheet> _allSheets = new();

    private InventorySheet? _currentSheet;
    private string _currentLocation = "";
    private InventoryItem? _currentItem = null;

    private readonly string _savePath = Path.Combine(FileSystem.AppDataDirectory, "inventory_state.json");
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private CancellationTokenSource? _autoSaveCancellation;
    private long _dataVersion;
    private long _lastSavedVersion;

    private List<string> _unitList = new() { "pc", "pcs","kg", "L", "m", "m2" };

    public MainPage()
    {
        InitializeComponent();
        StartBtn.IsEnabled = false;
        LoadSettings();

        LocationEntry.HandlerChanged += OnEntryHandlerChanged;
        MaterialEntry.HandlerChanged += OnEntryHandlerChanged;
    }

    private async void OnPageLoaded(object? sender, EventArgs e)
    {
        Loaded -= OnPageLoaded;
        StatusLabel.Text = "正在加载本地数据...";

        var ipAddressTask = Task.Run(GetLocalIpAddress);
        var savedSheetsTask = Task.Run(LoadSavedData);
        IpLabel.Text = await ipAddressTask;

        try
        {
            _allSheets = await savedSheetsTask;
            _currentSheet = _allSheets.FirstOrDefault();

            if (_allSheets.Count > 0)
            {
                EnterScanBtn.IsVisible = true;
                ClearDataBtn.IsVisible = true;
                UpdateStatus();
            }
            else
            {
                StatusLabel.Text = "服务未启动";
            }
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"本地数据加载失败: {ex.Message}";
        }
        finally
        {
            StartBtn.IsEnabled = true;
        }
    }

    private void OnEntryHandlerChanged(object? sender, EventArgs e)
    {
#if ANDROID
        if (sender is Entry entry && entry.Handler?.PlatformView is Android.Widget.EditText editText)
        {
            editText.InputType = Android.Text.InputTypes.Null;
            editText.SetCursorVisible(false);
        }
#endif
    }

    private async void OnIpTapped(object? sender, TappedEventArgs e)
    {
        if (IpLabel.Text != null && IpLabel.Text.StartsWith("http"))
        {
            await Clipboard.Default.SetTextAsync(IpLabel.Text);
            await ShowToast("网址已复制，请到电脑浏览器粘贴");
        }
    }

    // ================= 1. 网络服务逻辑 =================
    private static string GetLocalIpAddress()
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
                    return $"http://{ipv4Address.Address}:8080";
                }
            }
            return "未连接到局域网，请检查 Wi-Fi";
        }
        catch
        {
            return "无法获取 IP 地址";
        }
    }

    private async void OnStartClicked(object? sender, EventArgs e)
    {
        if (_webServer == null)
        {
            try
            {
                _webServer = new WebServerService();
                _webServer.OnFileUploaded += (info) =>
                {
                    Dispatcher.Dispatch(() =>
                    {
                        _allSheets = _webServer.CurrentSheets;
                        _currentSheet = _allSheets.FirstOrDefault();
                        UpdateStatus();

                        UploadPanel.IsVisible = true;
                        UploadInfoLabel.Text = $"✅ 已接收文件: {info}";
                        EnterScanBtn.IsVisible = true;
                        ClearDataBtn.IsVisible = true;
                        ScheduleAutoSave();
                    });
                };

                _webServer.CurrentSheets = _allSheets;
                string savedTemplatePath = Path.Combine(FileSystem.AppDataDirectory, "template.xlsx");
                if (File.Exists(savedTemplatePath)) _webServer.TemplateFilePath = savedTemplatePath;
                _webServer.Start(8080);

                // 重启服务时恢复 UI 状态
                if (_webServer.CurrentSheets != null && _webServer.CurrentSheets.Any())
                {
                    _allSheets = _webServer.CurrentSheets;
                    _currentSheet = _allSheets.FirstOrDefault();
                    UpdateStatus();
                    UploadPanel.IsVisible = true;
                    UploadInfoLabel.Text = $"✅ 已加载本地暂存的盘点数据";
                    EnterScanBtn.IsVisible = true;
                    ClearDataBtn.IsVisible = true;
                }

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
            // 停止服务前保存最新状态，避免关闭前的扫描进度丢失。
            await SaveDataAsync(showSuccess: false);

            _webServer?.Stop();
            _webServer = null;
            StartBtn.Text = "启动网络服务";
            StartBtn.BackgroundColor = Color.FromArgb("#28a745");
            StatusLabel.Text = "服务已停止";
            UploadPanel.IsVisible = false;
            EnterScanBtn.IsVisible = false;
            ClearDataBtn.IsVisible = false;
        }
    }

    private async void OnClearDataClicked(object? sender, EventArgs e)
    {
        bool confirm = await DisplayAlertAsync("危险操作",
            "确定要清除手机端的所有盘点数据吗？\n（此操作不可恢复，请确保结果已下载！）",
            "确定清除", "取消");

        if (!confirm) return;

        try
        {
            var version = Interlocked.Increment(ref _dataVersion);
            CancelPendingAutoSave();
            await _saveLock.WaitAsync();
            try
            {
                _allSheets.Clear();
                _currentSheet = null;
                _currentLocation = "";
                _currentItem = null;
                _lastSavedVersion = version;

                if (File.Exists(_savePath)) File.Delete(_savePath);
                string temporarySavePath = _savePath + ".tmp";
                if (File.Exists(temporarySavePath)) File.Delete(temporarySavePath);
                string templatePath = Path.Combine(FileSystem.AppDataDirectory, "template.xlsx");
                if (File.Exists(templatePath)) File.Delete(templatePath);

                if (_webServer != null)
                {
                    _webServer.CurrentSheets = new List<InventorySheet>();
                    _webServer.TemplateFilePath = "";
                }

                UploadPanel.IsVisible = false;
                EnterScanBtn.IsVisible = false;
                ClearDataBtn.IsVisible = false;
                UpdateStatus();

                if (ScanPanel.IsVisible)
                {
                    ScanPanel.IsVisible = false;
                    ServerPanel.IsVisible = true;
                }
            }
            finally
            {
                _saveLock.Release();
            }

            await ShowToast("✅ 所有盘点数据已彻底清除");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("错误", $"清除失败: {ex.Message}", "确定");
        }
    }

    // ================= 2. 界面切换与初始化 =================
    private void OnEnterScanClicked(object? sender, EventArgs e)
    {
        ServerPanel.IsVisible = false;
        ScanPanel.IsVisible = true;

        if (_allSheets.Count > 0 && _currentSheet == null)
            _currentSheet = _allSheets.FirstOrDefault();

        ResetScanState();
        LocationEntry.Focus();
    }

    private void OnExitScanClicked(object? sender, EventArgs e)
    {
        ScanPanel.IsVisible = false;
        ServerPanel.IsVisible = true;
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
        BtnChangeLocation.IsVisible = false;

        MaterialStatusLabel.Text = "当前步骤：扫描物料";
        MaterialStatusLabel.TextColor = Colors.Gray;
        MaterialEntry.Placeholder = "等待库位确认...";
        MaterialFrame.IsEnabled = false;

        LocationItemsArea.IsVisible = false;
        ItemInfoFrame.IsVisible = false;
        ActionGrid.IsVisible = false;
    }

    // ================= 3. 扫码与切换库位逻辑 =================

    private async void OnLocationCompleted(object? sender, EventArgs e)
    {
        var loc = LocationEntry.Text?.Trim();
        if (string.IsNullOrEmpty(loc) || _currentSheet == null) return;

        var items = _currentSheet.GetItemsByLocation(loc);
        if (items == null || !items.Any())
        {
            bool isUnexpected = await DisplayAlertAsync("未找到库位",
                $"当前区域清单中没有库位：{loc}\n\n是否将此库位作为【盘盈区域】进行扫描？",
                "是，开始扫描", "否，取消");

            if (!isUnexpected)
            {
                LocationEntry.Text = "";
                return;
            }
        }

        _currentLocation = loc;
        LocationStatusLabel.Text = $"✅ 库位已锁定：{loc}";
        LocationStatusLabel.TextColor = Colors.Green;
        LocationEntry.IsEnabled = false;
        BtnChangeLocation.IsVisible = true;

        ScanItemList.ItemsSource = items;
        LocationItemsArea.IsVisible = true;

        MaterialFrame.IsEnabled = true;
        MaterialEntry.Focus();
    }

    private async void OnMaterialCompleted(object? sender, EventArgs e)
    {
        var matCode = MaterialEntry.Text?.Trim();
        if (string.IsNullOrEmpty(matCode) || _currentSheet == null) return;

        var item = _currentSheet.FindItem(_currentLocation, matCode);

        if (item == null)
        {
            bool isUnexpected = await DisplayAlertAsync("未找到物料",
                $"库位 {_currentLocation} 的清单中没有物料：{matCode}\n\n是否作为【盘盈】进行记录？",
                "是，记录盘盈", "否，取消");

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
                Description = "盘盈",
                ExpectedQuantity = 0,
                Unit = "",
                IsUnexpected = true
            };
            _currentSheet.Items.Add(item);

            ScanItemList.ItemsSource = null;
            ScanItemList.ItemsSource = _currentSheet.GetItemsByLocation(_currentLocation);
        }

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

        ItemDescLabel.Text = item.Description;
        ItemCodeLabel.Text = $"编码: {item.MaterialCode} | 单位: {item.Unit}";
        ItemQtyLabel.Text = item.IsUnexpected ? "系统数量: 0 (盘盈)" : $"系统数量: {item.ExpectedQuantity}";

        ItemInfoFrame.IsVisible = true;
        ActionGrid.IsVisible = true;
        MaterialEntry.IsEnabled = false;

        if (item.IsUnexpected) ShowUnexpectedPopup();
    }

    private async void OnChangeLocationClicked(object? sender, EventArgs e)
    {
        if (_currentSheet == null || string.IsNullOrEmpty(_currentLocation)) return;

        var prevItems = _currentSheet.GetItemsByLocation(_currentLocation);
        var unscannedItems = prevItems.Where(i => i.State == ConfirmState.NotScanned).ToList();
        int unscannedCount = unscannedItems.Count;

        if (unscannedCount > 0)
        {
            const string keepUnscannedAction = "我扫错库位了";
            string action = await DisplayActionSheetAsync(
                $"当前库位 {_currentLocation} 还有 {unscannedCount} 个物料未盘点！\n请选择如何处理这些物料：",
                "取消切换",
                "标记为盘亏并切换",
                keepUnscannedAction);

            if (action == "取消切换" || string.IsNullOrEmpty(action))
            {
                return;
            }
            else if (action == "标记为盘亏并切换")
            {
                foreach (var item in unscannedItems)
                {
                    item.State = ConfirmState.Missing;
                    item.ScannedAt = DateTime.Now;
                }
                RefreshListAndStatus();
                ScheduleAutoSave();
                await ShowToast($"已标记 {unscannedCount} 个物料为盘亏");
            }
            else if (action != keepUnscannedAction)
            {
                return;
            }
        }

        _currentLocation = "";
        LocationEntry.Text = "";
        LocationEntry.IsEnabled = true;
        LocationEntry.Focus();

        BtnChangeLocation.IsVisible = false;
        LocationStatusLabel.Text = "当前步骤：扫描库位";
        LocationStatusLabel.TextColor = Color.FromArgb("#d9534f");

        MaterialFrame.IsEnabled = false;
        LocationItemsArea.IsVisible = false;
        ItemInfoFrame.IsVisible = false;
        ActionGrid.IsVisible = false;

        MaterialEntry.Text = "";
        _currentItem = null;
    }

    // ================= 4. 确认操作逻辑 =================

    private async Task ShowToast(string message)
    {
        var toast = Toast.Make(message, ToastDuration.Short, 14);
        await toast.Show();
    }

    private async void OnOkClicked(object? sender, EventArgs e)
    {
        if (_currentItem == null) return;

        string message;
        if (!ConfirmQuantitySwitch.IsToggled)
        {
            _currentItem.State = ConfirmState.Ok;
            if (!_currentItem.IsUnexpected) _currentItem.ActualQuantity = null;
            _currentItem.ScannedAt = DateTime.Now;
            message = "已确认该物料存在！";
        }
        else
        {
            _currentItem.State = ConfirmState.Ok;
            _currentItem.ActualQuantity = _currentItem.ExpectedQuantity;
            _currentItem.ScannedAt = DateTime.Now;
            message = "盘点一致，已记录！";
        }

        RefreshListAndStatus();
        ScheduleAutoSave();
        await ShowToast(message);
        MoveToNextMaterial();
    }

    private async void OnNcClicked(object? sender, EventArgs e)
    {
        if (_currentItem != null && await UpdateNcQuantityAsync(_currentItem))
        {
            MoveToNextMaterial();
        }
    }

    private async void OnItemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is BindableObject { BindingContext: InventoryItem item })
        {
            await UpdateNcQuantityAsync(item);
        }
    }

    private async Task<bool> UpdateNcQuantityAsync(InventoryItem item)
    {
        string? result = await DisplayPromptAsync("数量不符",
            $"请输入物料 {item.MaterialCode} 的实际数量 (单位: {item.Unit})：",
            "确认", "取消",
            keyboard: Keyboard.Numeric,
            initialValue: item.ExpectedQuantity.ToString());

        if (!decimal.TryParse(result, out decimal actualQty)) return false;

        item.State = ConfirmState.NotOk;
        item.ActualQuantity = actualQty;
        item.ScannedAt = DateTime.Now;

        RefreshListAndStatus();
        ScheduleAutoSave();
        await ShowToast($"已记录差异：实际数量 {actualQty}");
        return true;
    }

    private void MoveToNextMaterial()
    {
        _currentItem = null;
        MaterialEntry.Text = "";
        MaterialEntry.IsEnabled = true;
        MaterialEntry.Focus();

        ItemInfoFrame.IsVisible = false;
        ActionGrid.IsVisible = false;
    }

    private void RefreshListAndStatus()
    {
        if (_currentSheet != null)
        {
            var items = _currentSheet.GetItemsByLocation(_currentLocation);
            ScanItemList.ItemsSource = null;
            ScanItemList.ItemsSource = items;
        }
        UpdateStatus();
    }

    private void OnSelectAllItemsClicked(object? sender, EventArgs e)
    {
        UpdateLocationItemSelection(invertSelection: false);
    }

    private void OnInvertItemSelectionClicked(object? sender, EventArgs e)
    {
        UpdateLocationItemSelection(invertSelection: true);
    }

    private void UpdateLocationItemSelection(bool invertSelection)
    {
        if (_currentSheet == null || string.IsNullOrEmpty(_currentLocation)) return;

        var items = _currentSheet.GetItemsByLocation(_currentLocation);
        foreach (var item in items)
        {
            item.IsSelected = invertSelection ? !item.IsSelected : true;
        }

        ScanItemList.ItemsSource = null;
        ScanItemList.ItemsSource = items;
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

    // ================= 5. 设置与单位配置逻辑 =================

    private void LoadSettings()
    {
        var unitsStr = Preferences.Default.Get("UnitList", "pc,pcs,kg,L,m,m2");
        _unitList = unitsStr.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(u => u.Trim()).ToList();
    }

    private async void OnSettingsClicked(object? sender, EventArgs e)
    {
        string currentMode = ConfirmQuantitySwitch.IsToggled ? "关闭数量确认模式 (只确认有无)" : "开启数量确认模式 (需核对数量)";

        string action = await DisplayActionSheetAsync("系统设置", "取消", null,
            currentMode,
            "⚙️ 配置单位选项",
            "查看当前区域数据统计");

        if (action == "⚙️ 配置单位选项")
        {
            string currentUnits = string.Join(",", _unitList);
            string result = await DisplayPromptAsync("配置单位",
                "请输入单位，用英文逗号隔开 (如: kg,L,m,pc)：",
                "保存", "取消",
                initialValue: currentUnits);

            if (!string.IsNullOrEmpty(result))
            {
                _unitList = result.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(u => u.Trim()).ToList();
                Preferences.Default.Set("UnitList", string.Join(",", _unitList));
                await ShowToast("单位配置已更新！");
            }
        }
        else if (action == "关闭数量确认模式 (只确认有无)")
        {
            ConfirmQuantitySwitch.IsToggled = false;
        }
        else if (action == "开启数量确认模式 (需核对数量)")
        {
            ConfirmQuantitySwitch.IsToggled = true;
        }
        else if (action == "查看当前区域数据统计")
        {
            if (_currentSheet == null) { await ShowToast("当前没有加载任何数据"); return; }
            await DisplayAlertAsync("数据统计", $"区域: {_currentSheet.AreaName}\n\n物料总数: {_currentSheet.TotalCount}\n已盘点数: {_currentSheet.ConfirmedCount}\n未盘点数: {_currentSheet.TotalCount - _currentSheet.ConfirmedCount}", "确定");
        }
    }

    // ================= 6. 盘盈弹窗逻辑 =================

    private void ShowUnexpectedPopup()
    {
        if (_currentItem == null) return;

        PopMatCode.Text = _currentItem.MaterialCode;
        PopQtyEntry.Text = "1";
        PopPoEntry.Text = "";

        PopUnitPicker.ItemsSource = _unitList;
        PopUnitPicker.SelectedIndex = 0;

        UnexpectedPopup.IsVisible = true;
    }

    private void OnPopupCancelClicked(object? sender, EventArgs e)
    {
        UnexpectedPopup.IsVisible = false;

        // 用户取消输入，把刚才强行塞进清单的盘盈物料删掉
        if (_currentItem != null && _currentItem.IsUnexpected)
        {
            _currentSheet?.Items.Remove(_currentItem);
            ScanItemList.ItemsSource = null;
            ScanItemList.ItemsSource = _currentSheet?.GetItemsByLocation(_currentLocation);
        }
        MoveToNextMaterial();
    }

    private async void OnPopupConfirmClicked(object? sender, EventArgs e)
    {
        if (_currentItem == null) return;

        if (!decimal.TryParse(PopQtyEntry.Text, out decimal qty))
        {
            await ShowToast("请输入有效的数量！");
            return;
        }

        string unitStr = PopUnitPicker.SelectedItem?.ToString() ?? "";
        if (string.IsNullOrEmpty(unitStr))
        {
            await ShowToast("请选择单位！");
            return;
        }

        string poStr = PopPoEntry.Text?.Trim() ?? "";

        _currentItem.State = ConfirmState.NotOk;
        _currentItem.ActualQuantity = qty;
        _currentItem.Unit = unitStr;
        _currentItem.PoNumber = poStr;
        _currentItem.ScannedAt = DateTime.Now;

        UnexpectedPopup.IsVisible = false;

        RefreshListAndStatus();
        ScheduleAutoSave();
        await ShowToast($"已记录盘盈物料：{qty} {unitStr}");
        MoveToNextMaterial();
    }

    // ================= 7. 批量确认与保存 =================

    private async void OnConfirmAllClicked(object? sender, EventArgs e)
    {
        if (_currentSheet == null || string.IsNullOrEmpty(_currentLocation)) return;

        var selectedItems = _currentSheet.GetItemsByLocation(_currentLocation)
            .Where(item => item.IsSelected)
            .ToList();

        if (selectedItems.Count == 0)
        {
            await ShowToast("请先选择要确认的物料");
            return;
        }

        bool confirm = await DisplayAlertAsync("一键确认",
            $"确定要将库位 {_currentLocation} 下选中的 {selectedItems.Count} 个物料全部标记为 OK 吗？",
            "确定", "取消");

        if (confirm)
        {
            foreach (var item in selectedItems)
            {
                item.State = ConfirmState.Ok;
                item.ActualQuantity = ConfirmQuantitySwitch.IsToggled ? item.ExpectedQuantity : null;
                item.ScannedAt = DateTime.Now;
            }
            RefreshListAndStatus();
            ScheduleAutoSave();
            await ShowToast($"已批量确认 {selectedItems.Count} 个物料");
        }
    }

    private void UpdateStatus()
    {
        if (_currentSheet == null) return;
        int total = _currentSheet.TotalCount;
        int confirmed = _currentSheet.ConfirmedCount;
        StatusLabel.Text = $"区域: {_currentSheet.AreaName} | 总计: {total} | 已盘: {confirmed}";
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        await SaveDataAsync();
    }

    private async Task<bool> SaveDataAsync(bool showSuccess = true)
    {
        if (_allSheets.Count == 0) return false;

        try
        {
            var saved = false;
            while (_allSheets.Count > 0)
            {
                var version = Interlocked.Read(ref _dataVersion);
                var snapshot = CreateDataSnapshot(_allSheets);
                if (await PersistDataAsync(snapshot, version, CancellationToken.None))
                {
                    saved = true;
                    break;
                }
            }

            if (!saved) return false;
            if (showSuccess)
            {
                await ShowToast("✅ 进度已成功保存到手机！");
            }
            return true;
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("保存失败", $"盘点数据未能写入本地: {ex.Message}", "确定");
            return false;
        }
    }

    private void ScheduleAutoSave()
    {
        if (_allSheets.Count == 0) return;

        Interlocked.Increment(ref _dataVersion);
        if (_autoSaveCancellation != null) return;

        var cancellation = new CancellationTokenSource();
        _autoSaveCancellation = cancellation;
        _ = SavePendingChangesAsync(cancellation);
    }

    private async Task SavePendingChangesAsync(CancellationTokenSource cancellation)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellation.Token);
                var version = Interlocked.Read(ref _dataVersion);
                var snapshot = CreateDataSnapshot(_allSheets);
                await PersistDataAsync(snapshot, version, cancellation.Token);

                if (version == Interlocked.Read(ref _dataVersion)) return;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("自动保存失败", $"盘点数据未能写入本地: {ex.Message}", "确定");
        }
        finally
        {
            if (ReferenceEquals(_autoSaveCancellation, cancellation))
            {
                _autoSaveCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void CancelPendingAutoSave()
    {
        var cancellation = _autoSaveCancellation;
        _autoSaveCancellation = null;
        if (cancellation == null) return;

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task<bool> PersistDataAsync(List<InventorySheet> sheets, long version, CancellationToken cancellationToken)
    {
        await _saveLock.WaitAsync(cancellationToken);
        try
        {
            if (version < _lastSavedVersion) return true;
            if (version < Interlocked.Read(ref _dataVersion)) return false;

            var json = await Task.Run(() => JsonSerializer.Serialize(sheets), cancellationToken);
            if (version < Interlocked.Read(ref _dataVersion)) return false;

            var temporaryPath = _savePath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (version < Interlocked.Read(ref _dataVersion)) return false;

            File.Move(temporaryPath, _savePath, overwrite: true);

            _lastSavedVersion = version;
            if (_webServer != null)
            {
                _webServer.CurrentSheets = sheets;
            }
            return true;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private static List<InventorySheet> CreateDataSnapshot(IEnumerable<InventorySheet> sheets)
    {
        return sheets.Select(sheet => new InventorySheet
        {
            AreaName = sheet.AreaName,
            Items = sheet.Items.Select(item => new InventoryItem
            {
                Area = item.Area,
                Location = item.Location,
                MaterialCode = item.MaterialCode,
                Description = item.Description,
                Unit = item.Unit,
                PoNumber = item.PoNumber,
                ExpectedQuantity = item.ExpectedQuantity,
                ActualQuantity = item.ActualQuantity,
                State = item.State,
                ScannedAt = item.ScannedAt,
                IsUnexpected = item.IsUnexpected,
                IsSelected = item.IsSelected
            }).ToList()
        }).ToList();
    }

    private List<InventorySheet> LoadSavedData()
    {
        if (!File.Exists(_savePath)) return new List<InventorySheet>();

        var json = File.ReadAllText(_savePath);
        return JsonSerializer.Deserialize<List<InventorySheet>>(json) ?? new List<InventorySheet>();
    }
}