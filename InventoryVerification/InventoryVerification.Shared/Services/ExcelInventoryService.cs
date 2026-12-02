using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using InventoryVerification.Shared.Models;

namespace InventoryVerification.Shared.Services;

public class ExcelInventoryService
{
    // ================= 列号配置区 =================
    // 如果以后 Excel 的列发生了变化，只需要修改这里的数字即可
    private const int ColLocation = 6;  // F列：Location (库位)
    private const int ColMaterial = 10; // J列：Item (物料编码)
    private const int ColDescription = 11; // K列：物料描述 (无表头)
    private const int ColQuantity = 23; // W列：Inventory on Hand (数量)
    private const int ColUnit = 24; // X列：Unit (单位)
    private const int ColPoNumber = 0;  // 暂无PO列，设为0表示忽略
    // ==============================================

    /// <summary>读取整个 Excel 文件，返回多 Sheet 列表</summary>
    public List<InventorySheet> ReadAll(Stream excelStream)
    {
        var sheets = new List<InventorySheet>();
        using var wb = new XLWorkbook(excelStream);

        foreach (var ws in wb.Worksheets)
        {
            var sheet = new InventorySheet { AreaName = ws.Name };

            // 1. 定位表头行（寻找包含 "Warehouse" 或 "Item" 的行）
            IXLRow? headerRow = null;
            int headerRowIndex = 0;
            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 10;

            for (int i = 1; i <= Math.Min(10, maxRow); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("Warehouse", StringComparison.OrdinalIgnoreCase) ||
                                  t.Contains("Item", StringComparison.OrdinalIgnoreCase)))
                {
                    headerRow = row;
                    headerRowIndex = i;
                    break;
                }
            }

            if (headerRow == null) continue;

            // 2. 建立表头字典，用来寻找动态的“已确认”和“实际数量”（这两列是导出时追加的）
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in headerRow.CellsUsed())
            {
                var text = cell.GetString().Trim();
                if (!string.IsNullOrEmpty(text) && !headers.ContainsKey(text))
                    headers[text] = cell.Address.ColumnNumber;
            }

            int colState = FindCol(headers, "已确认", "Confirm Status");
            int colActual = FindCol(headers, "实际数量", "Actual Quantity");

            // 3. 遍历数据行
            string currentLoc = "";
            string currentMat = "";

            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(ColLocation).GetString().Trim();
                var mat = row.Cell(ColMaterial).GetString().Trim();

                // 空白单元格继承逻辑
                if (!string.IsNullOrEmpty(loc)) currentLoc = loc;
                if (!string.IsNullOrEmpty(mat)) currentMat = mat;

                // 跳过重复表头
                if (currentLoc.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                    currentMat.Equals("Item", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrEmpty(currentLoc) && string.IsNullOrEmpty(currentMat)) continue;

                var item = new InventoryItem
                {
                    Area = ws.Name,
                    Location = currentLoc,
                    MaterialCode = currentMat,
                    Description = row.Cell(ColDescription).GetString().Trim(),
                    Unit = row.Cell(ColUnit).GetString().Trim(),
                    PoNumber = ColPoNumber > 0 ? row.Cell(ColPoNumber).GetString().Trim() : "",
                    ExpectedQuantity = decimal.TryParse(row.Cell(ColQuantity).GetString(), out var q) ? q : 0
                };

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

        static string NormKey(string s) => (s ?? "").Trim().ToUpperInvariant().Replace("-", "");

        foreach (var sheetData in sheets)
        {
            var ws = wb.Worksheet(sheetData.AreaName);
            if (ws == null) continue;

            // 定位表头行
            IXLRow? headerRow = null;
            int headerRowIndex = 0;
            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 10;

            for (int i = 1; i <= Math.Min(10, maxRow); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("Warehouse", StringComparison.OrdinalIgnoreCase) ||
                                  t.Contains("Item", StringComparison.OrdinalIgnoreCase)))
                {
                    headerRow = row;
                    headerRowIndex = i;
                    break;
                }
            }
            if (headerRow == null) continue;

            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in headerRow.CellsUsed())
            {
                var text = cell.GetString().Trim();
                if (!string.IsNullOrEmpty(text) && !headers.ContainsKey(text))
                    headers[text] = cell.Address.ColumnNumber;
            }

            // 查找或追加状态列
            int colState = FindCol(headers, "已确认", "Confirm Status");
            if (colState < 0) { colState = ws.LastColumnUsed()!.ColumnNumber() + 1; headerRow.Cell(colState).Value = "已确认"; }

            int colActual = FindCol(headers, "实际数量", "Actual Quantity");
            if (colActual < 0) { colActual = ws.LastColumnUsed()!.ColumnNumber() + 1; headerRow.Cell(colActual).Value = "实际数量"; }

            // 建立快速索引
            var lookup = sheetData.Items
                .Where(i => i.State != ConfirmState.NotScanned || i.IsUnexpected)
                .GroupBy(i => $"{NormKey(i.Location)}|{NormKey(i.MaterialCode)}")
                .ToDictionary(g => g.Key, g => g.First());

            // 遍历原表行并写回状态
            string currentLoc = "";
            string currentMat = "";

            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(ColLocation).GetString().Trim();
                var mat = row.Cell(ColMaterial).GetString().Trim();

                if (!string.IsNullOrEmpty(loc)) currentLoc = loc;
                if (!string.IsNullOrEmpty(mat)) currentMat = mat;

                if (currentLoc.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                    currentMat.Equals("Item", StringComparison.OrdinalIgnoreCase))
                    continue;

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
                    if (ColPoNumber > 0) row.Cell(ColPoNumber).Value = item.PoNumber;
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