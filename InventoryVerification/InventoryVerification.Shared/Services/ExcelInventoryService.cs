using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using InventoryVerification.Shared.Models;

namespace InventoryVerification.Shared.Services;

public class ExcelInventoryService
{
    // ================= 真实列号配置区 =================
    private const int ColLocation = 7;  // G列
    private const int ColMaterial = 10; // J列
    private const int ColDescription = 11; // K列
    private const int ColQuantity = 23; // W列 (数量)
    private const int ColUnit = 24; // X列 (单位)
    private const int ColPoNumber = 34; // AH列 (PO号)
    // ==================================================

    /// <summary>
    /// 从 Excel 流读取所有区域及盘点物料数据。
    /// </summary>
    /// <param name="excelStream">包含盘点清单的 Excel 文件流。</param>
    /// <returns>读取到的盘点工作表列表。</returns>
    public List<InventorySheet> ReadAll(Stream excelStream)
    {
        var sheets = new List<InventorySheet>();
        using var wb = new XLWorkbook(excelStream);

        foreach (var ws in wb.Worksheets)
        {
            var sheet = new InventorySheet { AreaName = ws.Name };
            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 10;

            int headerRowIndex = 0;
            for (int i = 1; i <= Math.Min(10, maxRow); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("Item", StringComparison.OrdinalIgnoreCase) ||
                                  t.Contains("Location", StringComparison.OrdinalIgnoreCase)))
                {
                    headerRowIndex = i;
                    break;
                }
            }

            if (headerRowIndex == 0) continue;

            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(headerRowIndex).CellsUsed())
                headers[cell.GetString().Trim()] = cell.Address.ColumnNumber;

            int colState = FindCol(headers, "已确认", "Confirm Status");

            string currentLoc = "";
            string currentMat = "";

            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(ColLocation).GetString().Trim();
                var mat = row.Cell(ColMaterial).GetString().Trim();

                if (!string.IsNullOrEmpty(loc)) currentLoc = loc;
                if (!string.IsNullOrEmpty(mat)) currentMat = mat;

                if (string.IsNullOrEmpty(currentLoc) && string.IsNullOrEmpty(currentMat)) continue;
                if (currentLoc.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                    currentMat.Equals("Item", StringComparison.OrdinalIgnoreCase)) continue;

                var item = new InventoryItem
                {
                    Area = ws.Name,
                    Location = currentLoc,
                    MaterialCode = currentMat,
                    Description = row.Cell(ColDescription).GetString().Trim(),
                    Unit = row.Cell(ColUnit).GetString().Trim(),
                    PoNumber = row.Cell(ColPoNumber).GetString().Trim(),
                    ExpectedQuantity = decimal.TryParse(row.Cell(ColQuantity).GetString(), out var q) ? q : 0
                };

                if (colState > 0)
                {
                    var s = row.Cell(colState).GetString().Trim().ToUpperInvariant();
                    item.State = s == "OK" ? ConfirmState.Ok : s == "NC" ? ConfirmState.NotOk : ConfirmState.NotScanned;
                }

                sheet.Items.Add(item);
            }

            if (sheet.Items.Any()) sheets.Add(sheet);
        }
        return sheets;
    }

    /// <summary>
    /// 将盘点结果写回 Excel，并追加账外物料。
    /// </summary>
    /// <param name="originalExcel">原始 Excel 模板流。</param>
    /// <param name="outputExcel">写入盘点结果的输出流。</param>
    /// <param name="sheets">包含盘点状态的区域工作表列表。</param>
    public void WriteAll(Stream originalExcel, Stream outputExcel, List<InventorySheet> sheets)
    {
        using var wb = new XLWorkbook(originalExcel);

        // 规范化辅助函数：去空格、转大写、去除 "-"
        static string NormKey(string s) => (s ?? "").Trim().ToUpperInvariant().Replace("-", "");

        foreach (var sheetData in sheets)
        {
            var ws = wb.Worksheet(sheetData.AreaName);
            if (ws == null) continue;

            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 10;
            int headerRowIndex = 0;
            for (int i = 1; i <= Math.Min(10, maxRow); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("Item", StringComparison.OrdinalIgnoreCase))) { headerRowIndex = i; break; }
            }
            if (headerRowIndex == 0) continue;

            // 查找表头
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(headerRowIndex).CellsUsed())
                headers[cell.GetString().Trim()] = cell.Address.ColumnNumber;

            // 1. 确保有“已确认”列
            int colState = FindCol(headers, "已确认", "Confirm Status");
            if (colState < 0)
            {
                colState = ws.LastColumnUsed()!.ColumnNumber() + 1;
                ws.Cell(headerRowIndex, colState).Value = "已确认";
            }

            // 2. 确保有“实际数量”列
            int colActual = FindCol(headers, "实际数量", "Actual Quantity");
            if (colActual < 0)
            {
                colActual = ws.LastColumnUsed()!.ColumnNumber() + 1;
                ws.Cell(headerRowIndex, colActual).Value = "实际数量";
            }

            // 建立索引字典，方便快速匹配
            var lookup = sheetData.Items
                .Where(i => i.State != ConfirmState.NotScanned || i.IsUnexpected)
                .GroupBy(i => $"{NormKey(i.Location)}|{NormKey(i.MaterialCode)}")
                .ToDictionary(g => g.Key, g => g.First());

            string currentLoc = "";
            string currentMat = "";

            // 遍历原表行，更新状态和实际数量
            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(ColLocation).GetString().Trim();
                var mat = row.Cell(ColMaterial).GetString().Trim();

                if (!string.IsNullOrEmpty(loc)) currentLoc = loc;
                if (!string.IsNullOrEmpty(mat)) currentMat = mat;

                if (string.IsNullOrEmpty(currentLoc) && string.IsNullOrEmpty(currentMat)) continue;
                if (currentLoc.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                    currentMat.Equals("Item", StringComparison.OrdinalIgnoreCase)) continue;

                var locKey = NormKey(currentLoc);
                var matKey = NormKey(currentMat);

                if (lookup.TryGetValue($"{locKey}|{matKey}", out var item))
                {
                    row.Cell(colState).Value = item.StateText;

                    // 👇 新增：只在 NC 时写入实际数量 👇
                    if (item.State == ConfirmState.NotOk && item.ActualQuantity.HasValue)
                    {
                        row.Cell(colActual).Value = item.ActualQuantity.Value;
                    }
                }
            }

            // 追加账外物料
            var unexpectedItems = sheetData.Items.Where(i => i.IsUnexpected && i.State != ConfirmState.NotScanned).ToList();
            if (unexpectedItems.Any())
            {
                int nextRow = ws.LastRowUsed()!.RowNumber() + 1;
                foreach (var item in unexpectedItems)
                {
                    var row = ws.Row(nextRow);
                    row.Cell(ColLocation).Value = item.Location;
                    row.Cell(ColMaterial).Value = item.MaterialCode;
                    row.Cell(ColDescription).Value = item.Description;
                    row.Cell(ColQuantity).Value = item.ActualQuantity ?? 0;
                    row.Cell(ColUnit).Value = item.Unit;
                    row.Cell(ColPoNumber).Value = item.PoNumber;

                    // 账外物料状态写“账外”，实际数量列也写上它的实际数量
                    row.Cell(colState).Value = "账外";
                    row.Cell(colActual).Value = item.ActualQuantity ?? 0;

                    nextRow++;
                }
            }
        }

        wb.SaveAs(outputExcel);
    }

    /// <summary>
    /// 根据多个候选名称查找 Excel 表头列号。
    /// </summary>
    /// <param name="headers">表头名称与列号的映射。</param>
    /// <param name="keys">用于匹配的候选表头名称。</param>
    /// <returns>匹配到的列号；未找到时返回 -1。</returns>
    private int FindCol(Dictionary<string, int> headers, params string[] keys)
    {
        foreach (var h in headers)
        {
            if (keys.Any(k => h.Key.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return h.Value;
        }
        return -1;
    }
}