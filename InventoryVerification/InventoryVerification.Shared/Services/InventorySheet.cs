using System;
using System.Collections.Generic;
using System.Linq;

namespace InventoryVerification.Shared.Models;

public class InventorySheet
{
    public string AreaName { get; set; } = "";
    public List<InventoryItem> Items { get; set; } = new();

    // 终极清理：去除所有空格、换行、回车、隐藏字符、制表符，以及 "-"
    /// <summary>
    /// 清理库位或物料编码中的空白字符，并统一为用于匹配的格式。
    /// </summary>
    /// <param name="s">需要规范化的原始文本。</param>
    /// <returns>规范化后的匹配文本。</returns>
    private static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";

        // 1. 替换掉所有空白字符
        var cleaned = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", "");
        // 2. 去 "-" 并且转大写
        cleaned = cleaned.Replace("-", "").ToUpperInvariant();

        return cleaned;
    }

    /// <summary>
    /// 获取指定库位下的全部盘点物料。
    /// </summary>
    /// <param name="location">要查询的库位。</param>
    /// <returns>位于指定库位的物料列表。</returns>
    public IReadOnlyList<InventoryItem> GetItemsByLocation(string location)
    {
        var key = Norm(location);
        return Items
            .Where(i => Norm(i.Location) == key)
            .OrderBy(i => i.State == ConfirmState.NotScanned && !i.IsUnexpected ? 0 : 1)
            .ToList();
    }

    /// <summary>
    /// 在指定库位中查找物料编码匹配的盘点物料。
    /// </summary>
    /// <param name="location">物料所在库位。</param>
    /// <param name="materialCode">要查找的物料编码。</param>
    /// <returns>匹配的物料；未找到时返回 null。</returns>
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