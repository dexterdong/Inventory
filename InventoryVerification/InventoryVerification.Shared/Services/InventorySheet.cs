using System;
using System.Collections.Generic;
using System.Linq;

namespace InventoryVerification.Shared.Models;

public class InventorySheet
{
    public string AreaName { get; set; } = "";
    public List<InventoryItem> Items { get; } = new();

    // 终极清理：去除所有空白字符、特殊空格、非可见字符，并转大写、去 "-"
    private static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        // 替换掉所有的空白字符（包括换行、制表符、半角/全角空格）
        var cleaned = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", "");
        // 去除 "-"
        cleaned = cleaned.Replace("-", "");
        return cleaned.ToUpperInvariant();
    }

    public IReadOnlyList<InventoryItem> GetItemsByLocation(string location)
    {
        var key = Norm(location);
        return Items.Where(i => Norm(i.Location) == key).ToList();
    }

    public InventoryItem? FindItem(string location, string materialCode)
    {
        var loc = Norm(location);
        var mat = Norm(materialCode);

        // 找到匹配的
        var item = Items.FirstOrDefault(i => Norm(i.Location) == loc && Norm(i.MaterialCode) == mat);

        // 👇 如果没找到，把当前库位所有的物料打印到 VS 的输出窗口，方便找“内鬼” 👇
        if (item == null)
        {
            var itemsInLoc = Items.Where(i => Norm(i.Location) == loc).ToList();
            System.Diagnostics.Debug.WriteLine($"\n================ [调试] 找不到物料 ================");
            System.Diagnostics.Debug.WriteLine($"扫描输入的库位: [{location}] -> 处理为: [{loc}]");
            System.Diagnostics.Debug.WriteLine($"扫描输入的物料: [{materialCode}] -> 处理为: [{mat}]");
            System.Diagnostics.Debug.WriteLine($"在该库位下找到 {itemsInLoc.Count} 个条目：");
            foreach (var i in itemsInLoc)
            {
                // 打印出原始的物料、原始长度、以及处理后的结果
                System.Diagnostics.Debug.WriteLine($"  - 原值: [{i.MaterialCode}] | 长度: {i.MaterialCode.Length} | 处理后: [{Norm(i.MaterialCode)}]");
            }
            System.Diagnostics.Debug.WriteLine($"===================================================\n");
        }

        return item;
    }

    public int TotalCount => Items.Count;
    public int ConfirmedCount => Items.Count(i => i.State != ConfirmState.NotScanned || i.IsUnexpected);
}