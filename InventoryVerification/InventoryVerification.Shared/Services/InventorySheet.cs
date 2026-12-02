using System.Collections.Generic;
using System.Linq;

namespace InventoryVerification.Shared.Models;

public class InventorySheet
{
    public string AreaName { get; set; } = ""; // 对应 Excel Sheet 名
    public List<InventoryItem> Items { get; } = new();

    public IReadOnlyList<InventoryItem> GetItemsByLocation(string loc)
    {
        var key = Norm(loc);
        return Items.Where(i => Norm(i.Location) == key).ToList();
    }

    // 自动剔除条码中的 "-" 匹配
    public InventoryItem? FindItem(string location, string materialCode)
    {
        var loc = Norm(location);
        var mat = Norm(materialCode).Replace("-", ""); // 清理条码中的 "-"
        return Items.FirstOrDefault(i =>
            Norm(i.Location) == loc &&
            Norm(i.MaterialCode).Replace("-", "") == mat);
    }

    private static string Norm(string s) => (s ?? "").Trim().ToUpperInvariant();

    public int TotalCount => Items.Count;
    public int ConfirmedCount => Items.Count(i => i.State != ConfirmState.NotScanned || i.IsUnexpected);
}