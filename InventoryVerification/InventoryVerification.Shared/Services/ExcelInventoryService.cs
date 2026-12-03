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
    private const int ColLocation = 7;  // 库位 (G列)
    private const int ColMaterial = 10; // 物料编码 (J列)
    private const int ColDescription = 11; // 物料描述 (K列)
    private const int ColQuantity = 23; // 数量 (W列)
    private const int ColUnit = 24; // 单位 (X列)
    // ==================================================

    /// <summary>读取整个 Excel 文件，返回多 Sheet 列表</summary>
    public List<InventorySheet> ReadAll(Stream excelStream)
    {
        var sheets = new List<InventorySheet>();
        using var wb = new XLWorkbook(excelStream);

        foreach (var ws in wb.Worksheets)
        {
            var sheet = new InventorySheet { AreaName = ws.Name };
            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 10;

            // 1. 定位表头行（前10行找包含 Item 或 Location 的行）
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

            // 2. 查找动态状态列
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(headerRowIndex).CellsUsed())
                headers[cell.GetString().Trim()] = cell.Address.ColumnNumber;

            int colState = FindCol(headers, "已确认", "Confirm Status");
            int colActual = FindCol(headers, "实际数量", "Actual Quantity");

            // 3. 遍历数据行
            string currentLoc = "";
            string currentMat = "";

            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(ColLocation).GetString().Trim();
                var mat = row.Cell(ColMaterial).GetString().Trim();

                // 处理空白单元格向下继承（如一个库位跨越多个物料）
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
                    // 使用 decimal 支持小数
                    ExpectedQuantity = decimal.TryParse(row.Cell(ColQuantity).GetString(), out var q) ? q : 0
                };

                // 如果原表里存在状态列（说明是断点续盘或二次导入）
                if (colState > 0)
                {
                    var s = row.Cell(colState).GetString().Trim().ToUpperInvariant();
                    item.State = s == "OK" ? ConfirmState.Ok : s == "NC" ? ConfirmState.NotOk : ConfirmState.NotScanned;
                }
                if (colActual > 0 && decimal.TryParse(row.Cell(colActual).GetString(), out var a))
                    item.ActualQuantity = a;

                sheet.Items.Add(item);
            }

            if (sheet.Items.Any())
                sheets.Add(sheet);
        }
        return sheets;
    }

    /// <summary>将盘点结果写回 Excel</summary>
    public void WriteAll(Stream originalExcel, Stream outputExcel, List<InventorySheet> sheets)
    {
        using var wb = new XLWorkbook(originalExcel);

        // 规范化：去空格、转大写、去 "-" 以兼容条码扫码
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

            // 查找或追加状态列
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(headerRowIndex).CellsUsed())
                headers[cell.GetString().Trim()] = cell.Address.ColumnNumber;

            int colState = FindCol(headers, "已确认", "Confirm Status");
            if (colState < 0)
            {
                colState = ws.LastColumnUsed()!.ColumnNumber() + 1;
                ws.Cell(headerRowIndex, colState).Value = "已确认";
            }

            int colActual = FindCol(headers, "实际数量", "Actual Quantity");
            if (colActual < 0)
            {
                colActual = ws.LastColumnUsed()!.ColumnNumber() + 1;
                ws.Cell(headerRowIndex, colActual).Value = "实际数量";
            }

            // 建立内存快速索引
            var lookup = sheetData.Items
                .Where(i => i.State != ConfirmState.NotScanned || i.IsUnexpected)
                .GroupBy(i => $"{NormKey(i.Location)}|{NormKey(i.MaterialCode)}")
                .ToDictionary(g => g.Key, g => g.First());

            string currentLoc = "";
            string currentMat = "";

            // 更新原表行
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

                    if (item.State == ConfirmState.NotOk && item.ActualQuantity.HasValue)
                        row.Cell(colActual).Value = item.ActualQuantity.Value;
                    else if (item.IsUnexpected && item.ActualQuantity.HasValue)
                        row.Cell(colActual).Value = item.ActualQuantity.Value;
                }
            }

            // 追加账外物料
            var unexpectedItems = sheetData.Items
                .Where(i => i.IsUnexpected && i.State != ConfirmState.NotScanned)
                .ToList();

            if (unexpectedItems.Any())
            {
                int nextRow = ws.LastRowUsed()!.RowNumber() + 1;
                foreach (var item in unexpectedItems)
                {
                    var row = ws.Row(nextRow);

                    row.Cell(ColLocation).Value = item.Location;
                    row.Cell(ColMaterial).Value = item.MaterialCode;
                    row.Cell(ColDescription).Value = item.Description;
                    row.Cell(ColUnit).Value = item.Unit;
                    row.Cell(ColQuantity).Value = item.ExpectedQuantity;

                    row.Cell(colState).Value = "账外";
                    row.Cell(colActual).Value = item.ActualQuantity ?? 0;

                    nextRow++;
                }
            }
        }

        wb.SaveAs(outputExcel);
    }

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