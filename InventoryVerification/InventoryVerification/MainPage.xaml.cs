using System.Globalization;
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

    /// <summary>
    /// 初始化主页面及初始控件状态。
    /// </summary>
    public MainPage()
    {
        InitializeComponent();
        StartBtn.IsEnabled = false;
    }

    /// <summary>
    /// 页面加载完成时，加载本地盘点数据并更新界面。
    /// </summary>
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

            if (_allSheets.Any())
            {
                EnterScanBtn.IsVisible = true;
                ClearDataBtn.IsVisible = true;
                UpdateStatus();
            }
            else
            {
                StatusLabel.Text = "服务未启动";
            }

            StartBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"本地数据加载失败: {ex.Message}";
        }
    }

    // ================= 1. 网络服务逻辑 =================
    /// <summary>
    /// 获取当前设备的局域网 IPv4 地址及网络服务地址。
    /// </summary>
    /// <returns>可访问的 HTTP 服务地址；无法获取时返回提示文本。</returns>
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

    /// <summary>
    /// 启动或停止局域网盘点服务。
    /// </summary>
    private void OnStartClicked(object? sender, EventArgs e)
    {
        if (_webServer == null)
        {
            try
            {
                _webServer = new WebServerService();
                _webServer.OnFileUploaded += (info) =>
                {
                    Dispatcher.Dispatch(async () =>
                    {
                        _allSheets = _webServer.CurrentSheets;
                        _currentSheet = _allSheets.FirstOrDefault();
                        UpdateStatus();
                        UploadPanel.IsVisible = true;
                        UploadInfoLabel.Text = $"✅ 已接收文件: {info}";
                        EnterScanBtn.IsVisible = true;
                        ClearDataBtn.IsVisible = true;
                        await SaveDataAsync();
                    });
                };

                _webServer.Start(8080);

                // 👇 核心：如果本地有数据，强行塞给刚启动的 WebServer，不让它去读旧内存 👇
                if (_allSheets != null && _allSheets.Any())
                {
                    _webServer.CurrentSheets = _allSheets;
                }

                StartBtn.Text = "停止网络服务";
                StartBtn.BackgroundColor = Colors.Red;
                StatusLabel.Text = "服务运行中...";

                // 刷新 UI
                if (_webServer.CurrentSheets != null && _webServer.CurrentSheets.Any())
                {
                    _allSheets = _webServer.CurrentSheets;
                    _currentSheet = _allSheets.FirstOrDefault();
                    UpdateStatus();
                    UploadPanel.IsVisible = true;
                    UploadInfoLabel.Text = $"✅ 已加载暂存的盘点数据";
                    EnterScanBtn.IsVisible = true;
                    ClearDataBtn.IsVisible = true;
                }
            }
            catch (Exception ex)
            {
                StatusLabel.Text = $"启动失败: {ex.Message}";
            }
        }
        else
        {
            // 👇 停止服务时，不做任何写文件的操作，防止覆盖刚存的盘点进度 👇
            _webServer.Stop();
            _webServer = null;
            StartBtn.Text = "启动网络服务";
            StartBtn.BackgroundColor = Color.FromArgb("#28a745");
            StatusLabel.Text = "服务已停止";
            UploadPanel.IsVisible = false;
            EnterScanBtn.IsVisible = false;
            ClearDataBtn.IsVisible = false;
        }
    }

    // 👇 新增：清除数据逻辑 👇
    /// <summary>
    /// 清除本地盘点进度、模板和临时数据。
    /// </summary>
    private async void OnClearDataClicked(object? sender, EventArgs e)
    {
        bool confirm = await DisplayAlertAsync("危险操作",
            "确定要清除手机端的所有盘点数据吗？\n（此操作不可恢复，请确保结果已下载！）",
            "确定清除", "取消");

        if (confirm)
        {
            string? password = await DisplayPromptAsync("密码确认",
                "请输入密码:",
                "确认", "取消",
                maxLength: 4,
                keyboard: Keyboard.Numeric);

            if (password == null) return;

            if (password != DateTime.Now.ToString("MMdd", CultureInfo.InvariantCulture))
            {
                await DisplayAlertAsync("密码错误", "请询问管理员获取正确密码", "确定");
                return;
            }

            try
            {
                _allSheets.Clear();
                _currentSheet = null;
                _currentLocation = "";
                _currentItem = null;

                if (File.Exists(_savePath)) File.Delete(_savePath);
                string templatePath = Path.Combine(FileSystem.AppDataDirectory, "template.xlsx");
                if (File.Exists(templatePath)) File.Delete(templatePath);

                if (_webServer != null)
                {
                    _webServer.CurrentSheets = new List<InventorySheet>();
                    _webServer.TemplateFilePath = "";

                    string webSavePath = Path.Combine(FileSystem.AppDataDirectory, "web_inventory_state.json");
                    if (File.Exists(webSavePath)) File.Delete(webSavePath);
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

                await ShowToast("✅ 所有盘点数据已彻底清除");
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("错误", $"清除失败: {ex.Message}", "确定");
            }
        }
    }

    // ================= 2. 界面切换与初始化 =================
    /// <summary>
    /// 切换到盘点扫描界面并重置扫描状态。
    /// </summary>
    private void OnEnterScanClicked(object? sender, EventArgs e)
    {
        ServerPanel.IsVisible = false;
        ScanPanel.IsVisible = true;

        if (_allSheets.Any() && _currentSheet == null) _currentSheet = _allSheets.FirstOrDefault();

        ResetScanState();
        LocationEntry.Focus();
    }

    /// <summary>
    /// 切换到网络服务界面并退出盘点界面。
    /// </summary>
    private void OnExitScanClicked(object? sender, EventArgs e)
    {
        ScanPanel.IsVisible = false;
        ServerPanel.IsVisible = true;
    }

    /// <summary>
    /// 重置库位、物料和操作界面的扫描状态。
    /// </summary>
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

    // 扫描库位完成 (回车触发)
    /// <summary>
    /// 处理库位扫描完成事件并锁定当前库位。
    /// </summary>
    private async void OnLocationCompleted(object? sender, EventArgs e)
    {
        var loc = LocationEntry.Text?.Trim();
        if (string.IsNullOrEmpty(loc) || _currentSheet == null) return;

        // 1. 校验新库位是否存在
        var items = _currentSheet.GetItemsByLocation(loc);
        if (items == null || !items.Any())
        {
            bool isUnexpected = await DisplayAlertAsync("未找到库位",
                $"当前区域清单中没有库位：{loc}\n\n是否将此库位作为【账外区域】进行扫描？",
                "是，开始扫描", "否，取消");

            if (!isUnexpected)
            {
                // 拒绝作为账外，清空输入框
                LocationEntry.Text = "";
                return;
            }
        }

        // 2. 锁定库位，加载数据
        _currentLocation = loc;
        LocationStatusLabel.Text = $"✅ 库位已锁定：{loc}";
        LocationStatusLabel.TextColor = Colors.Green;
        LocationEntry.IsEnabled = false;
        BtnChangeLocation.IsVisible = true;

        // 绑定并显示物料列表
        ScanItemList.ItemsSource = items;
        LocationItemsArea.IsVisible = true;

        MaterialFrame.IsEnabled = true;
        MaterialEntry.Focus();
    }

    /// <summary>
    /// 处理物料扫描完成事件并显示盘点操作。
    /// </summary>
    private async void OnMaterialCompleted(object? sender, EventArgs e)
    {
        var matCode = MaterialEntry.Text?.Trim();
        if (string.IsNullOrEmpty(matCode) || _currentSheet == null) return;

        var item = _currentSheet.FindItem(_currentLocation, matCode);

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
        ItemQtyLabel.Text = item.IsUnexpected ? "系统数量: 0 (账外)" : $"系统数量: {item.ExpectedQuantity}";

        ItemInfoFrame.IsVisible = true;
        ActionGrid.IsVisible = true;
        MaterialEntry.IsEnabled = false;

        if (item.IsUnexpected) ShowUnexpectedQuantityPrompt();
    }

    /// <summary>
    /// 切换库位，并在必要时处理当前库位的未盘点物料。
    /// </summary>
    private async void OnChangeLocationClicked(object? sender, EventArgs e)
    {
        if (_currentSheet == null || string.IsNullOrEmpty(_currentLocation)) return;

        var prevItems = _currentSheet.GetItemsByLocation(_currentLocation);
        var unscannedItems = prevItems.Where(i => i.State == ConfirmState.NotScanned).ToList();
        int unscannedCount = unscannedItems.Count;

        if (unscannedCount > 0)
        {
            string action = await DisplayActionSheetAsync(
                $"当前库位 {_currentLocation} 还有 {unscannedCount} 个物料未盘点！\n请选择如何处理这些物料：",
                "取消切换",
                "标记为缺失并切换",
                Array.Empty<string>());

            if (action == "取消切换" || string.IsNullOrEmpty(action))
            {
                return; // 留在当前库位
            }
            else if (action == "标记为缺失并切换")
            {
                foreach (var item in unscannedItems)
                {
                    item.State = ConfirmState.Missing;
                    item.ScannedAt = DateTime.Now;
                }
                RefreshListAndStatus();
                if (await SaveDataAsync())
                {
                    await ShowToast($"已标记 {unscannedCount} 个物料为缺失");
                }
            }
        }

        // 执行切换：清空状态，解锁输入框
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

    /// <summary>
    /// 显示短时提示消息。
    /// </summary>
    /// <param name="message">要显示的提示内容。</param>
    private async Task ShowToast(string message)
    {
        var toast = Toast.Make(message, ToastDuration.Short, 14);
        await toast.Show();
    }

    /// <summary>
    /// 确认当前物料存在并保存盘点状态。
    /// </summary>
    private async void OnOkClicked(object? sender, EventArgs e)
    {
        if (_currentItem == null) return;

        string successMessage;
        if (!ConfirmQuantitySwitch.IsToggled)
        {
            _currentItem.State = ConfirmState.Ok;
            if (!_currentItem.IsUnexpected) _currentItem.ActualQuantity = null;
            _currentItem.ScannedAt = DateTime.Now;
            successMessage = "已确认该物料存在！";
        }
        else
        {
            _currentItem.State = ConfirmState.Ok;
            _currentItem.ActualQuantity = _currentItem.ExpectedQuantity;
            _currentItem.ScannedAt = DateTime.Now;
            successMessage = "盘点一致，已记录！";
        }

        RefreshListAndStatus();
        if (await SaveDataAsync())
        {
            await ShowToast(successMessage);
        }
        MoveToNextMaterial();
    }

    /// <summary>
    /// 处理数量不符操作并记录实际数量。
    /// </summary>
    private async void OnNcClicked(object? sender, EventArgs e)
    {
        if (_currentItem != null && await UpdateNcQuantityAsync(_currentItem))
        {
            MoveToNextMaterial();
        }
    }

    /// <summary>
    /// 双击盘点列表项时处理数量不符操作。
    /// </summary>
    private async void OnItemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is BindableObject { BindingContext: InventoryItem item })
        {
            await UpdateNcQuantityAsync(item);
        }
    }

    /// <summary>
    /// 输入并保存指定物料的实际数量。
    /// </summary>
    /// <param name="item">需要更新数量的盘点物料。</param>
    /// <returns>数量更新并保存成功时返回 true；否则返回 false。</returns>
    private async Task<bool> UpdateNcQuantityAsync(InventoryItem item)
    {
        string? result = await DisplayPromptAsync("数量不符",
            $"请输入物料 {item.MaterialCode} 的实际数量 (单位: {item.Unit})：",
            "确认", "取消",
            keyboard: Keyboard.Numeric,
            initialValue: item.ExpectedQuantity.ToString());

        if (string.IsNullOrEmpty(result) || !decimal.TryParse(result, out decimal actualQty))
        {
            return false;
        }

        item.State = ConfirmState.NotOk;
        item.ActualQuantity = actualQty;
        item.ScannedAt = DateTime.Now;

        RefreshListAndStatus();
        if (!await SaveDataAsync()) return false;

        await ShowToast($"已记录差异：实际数量 {actualQty}");
        return true;
    }

    /// <summary>
    /// 依次收集账外物料的数量、单位和 PO 号。
    /// </summary>
    private async void ShowUnexpectedQuantityPrompt()
    {
        if (_currentItem == null) return;

        string qtyStr = await DisplayPromptAsync("记录账外数量",
            $"请输入物料 {_currentItem.MaterialCode} 的实际数量：",
            "下一步", "取消",
            keyboard: Keyboard.Numeric, initialValue: "1");

        if (string.IsNullOrEmpty(qtyStr) || !decimal.TryParse(qtyStr, out decimal qty))
        {
            RemoveUnexpectedAndReset();
            return;
        }

        string unitStr = await DisplayPromptAsync("记录账外单位",
            $"请输入物料 {_currentItem.MaterialCode} 的单位 (如 pcs, m)：",
            "下一步", "取消",
            keyboard: Keyboard.Text, initialValue: "pcs");

        if (string.IsNullOrEmpty(unitStr)) unitStr = "pcs";

        string poStr = await DisplayPromptAsync("记录PO号 (选填)",
            $"请输入物料 {_currentItem.MaterialCode} 的 PO 号：",
            "确认", "跳过",
            keyboard: Keyboard.Text, initialValue: "");

        _currentItem.State = ConfirmState.NotOk;
        _currentItem.ActualQuantity = qty;
        _currentItem.Unit = unitStr;
        _currentItem.PoNumber = poStr ?? "";
        _currentItem.ScannedAt = DateTime.Now;

        RefreshListAndStatus();
        if (await SaveDataAsync())
        {
            await ShowToast($"已记录账外物料：{qty} {unitStr}");
        }
        MoveToNextMaterial();
    }

    /// <summary>
    /// 移除取消确认的账外物料并恢复下一个物料的扫描状态。
    /// </summary>
    private void RemoveUnexpectedAndReset()
    {
        if (_currentItem != null && _currentItem.IsUnexpected)
        {
            _currentSheet?.Items.Remove(_currentItem);
            ScanItemList.ItemsSource = null;
            ScanItemList.ItemsSource = _currentSheet?.GetItemsByLocation(_currentLocation);
        }
        MoveToNextMaterial();
    }

    /// <summary>
    /// 清除当前物料信息并准备扫描下一个物料。
    /// </summary>
    private void MoveToNextMaterial()
    {
        _currentItem = null;
        MaterialEntry.Text = "";
        MaterialEntry.IsEnabled = true;
        MaterialEntry.Focus();

        ItemInfoFrame.IsVisible = false;
        ActionGrid.IsVisible = false;
    }

    /// <summary>
    /// 刷新当前库位列表和盘点统计状态。
    /// </summary>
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

    /// <summary>
    /// 选中当前库位下的全部物料。
    /// </summary>
    private void OnSelectAllItemsClicked(object? sender, EventArgs e)
    {
        UpdateLocationItemSelection(invertSelection: false);
    }

    /// <summary>
    /// 反转当前库位下物料的选择状态。
    /// </summary>
    private void OnInvertItemSelectionClicked(object? sender, EventArgs e)
    {
        UpdateLocationItemSelection(invertSelection: true);
    }

    /// <summary>
    /// 更新当前库位物料的选择状态。
    /// </summary>
    /// <param name="invertSelection">是否反转现有选择状态；为 false 时全部选中。</param>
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

    /// <summary>
    /// 数量确认模式切换后更新操作按钮。
    /// </summary>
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
    /// <summary>
    /// 打开系统设置并切换盘点确认模式。
    /// </summary>
    private async void OnSettingsClicked(object? sender, EventArgs e)
    {
        string currentMode = ConfirmQuantitySwitch.IsToggled ? "关闭数量确认模式 (只确认有无)" : "开启数量确认模式 (需核对数量)";
        string action = await DisplayActionSheetAsync("系统设置", "取消", null, currentMode);

        if (action == "关闭数量确认模式 (只确认有无)") ConfirmQuantitySwitch.IsToggled = false;
        else if (action == "开启数量确认模式 (需核对数量)") ConfirmQuantitySwitch.IsToggled = true;
    }

    // ================= 5. 批量确认逻辑 =================

    /// <summary>
    /// 将当前库位中选中的物料批量标记为确认存在。
    /// </summary>
    private async void OnConfirmAllClicked(object? sender, EventArgs e)
    {
        if (_currentSheet == null || string.IsNullOrEmpty(_currentLocation)) return;

        var selectedItems = _currentSheet.GetItemsByLocation(_currentLocation)
            .Where(item => item.IsSelected)
            .ToList();

        if (!selectedItems.Any())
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
            if (await SaveDataAsync())
            {
                await ShowToast($"已批量确认 {selectedItems.Count} 个物料");
            }
        }
    }

    // ================= 6. 数据持久化 =================

    /// <summary>
    /// 更新界面上的区域、物料总数和已盘点数量。
    /// </summary>
    private void UpdateStatus()
    {
        if (_currentSheet == null) return;
        int total = _currentSheet.TotalCount;
        int confirmed = _currentSheet.ConfirmedCount;
        StatusLabel.Text = $"区域: {_currentSheet.AreaName} | 总计: {total} | 已盘: {confirmed}";
    }

    /// <summary>
    /// 手动保存所有盘点进度。
    /// </summary>
    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if (_allSheets.Count == 0) return;

        if (await SaveDataAsync())
        {
            await ShowToast("✅ 进度已成功保存到手机！");
        }
    }

    /// <summary>
    /// 异步保存盘点数据，并同步更新网络服务中的数据。
    /// </summary>
    /// <returns>保存成功时返回 true；保存失败时返回 false。</returns>
    private async Task<bool> SaveDataAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(_allSheets);
            var temporaryPath = _savePath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, json);
            File.Move(temporaryPath, _savePath, overwrite: true);

            if (_webServer != null)
            {
                _webServer.CurrentSheets = _allSheets;
            }

            return true;
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("保存失败", $"盘点数据未能写入本地: {ex.Message}", "确定");
            return false;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>
    /// 从本地 JSON 文件加载已保存的盘点数据。
    /// </summary>
    /// <returns>读取到的盘点工作表；文件不存在或内容为空时返回空列表。</returns>
    private List<InventorySheet> LoadSavedData()
    {
        if (!File.Exists(_savePath)) return new List<InventorySheet>();

        var json = File.ReadAllText(_savePath);
        return JsonSerializer.Deserialize<List<InventorySheet>>(json) ?? new List<InventorySheet>();
    }
}