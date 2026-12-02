using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using InventoryVerification.Shared.Models;

namespace InventoryVerification.Shared.Services;

public class ExcelInventoryService
{
    /// <summary>读取整个 Excel 文件，返回多 Sheet 列表</summary>
    public List<InventorySheet> ReadAll(Stream excelStream)
    {
        var sheets = new List<InventorySheet>();
        using var wb = new XLWorkbook(excelStream);

        foreach (var ws in wb.Worksheets)
        {
            var sheet = new InventorySheet { AreaName = ws.Name };

            // 1. 定位表头行（遍历前 10 行，寻找包含 "Location" 或 "Item" 的行）
            IXLRow? headerRow = null;
            int headerRowIndex = 0;
            for (int i = 1; i <= Math.Min(10, ws.LastRowUsed()?.RowNumber() ?? 10); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("Location", StringComparison.OrdinalIgnoreCase) ||
                                  t.Contains("Item", StringComparison.OrdinalIgnoreCase)))
                {
                    headerRow = row;
                    headerRowIndex = i;
                    break;
                }
            }

            if (headerRow == null) continue; // 没找到表头，跳过此 Sheet

            // 2. 建立表头字典（列名 -> 列号）
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in headerRow.CellsUsed())
            {
                var text = cell.GetString().Trim();
                if (!string.IsNullOrEmpty(text) && !headers.ContainsKey(text))
                    headers[text] = cell.Address.ColumnNumber;
            }

            // 3. 精准查找列号
            int colLoc = FindCol(headers, "Location", "库位");
            int colMat = FindCol(headers, "Item", "物料编码");
            int colDesc = FindCol(headers, "Description", "物料描述");
            int colQty = FindCol(headers, "Inventory on Hand", "数量", "库存数量");
            int colUnit = FindCol(headers, "Unit", "单位");
            int colPo = FindCol(headers, "PO", "PO号", "订单号", "Purchase Order");

            // 状态列（如果表里已经有了，支持断点续盘）
            int colState = FindCol(headers, "已确认", "Confirm Status");
            int colActual = FindCol(headers, "实际数量", "Actual Quantity");

            if (colLoc < 0 || colMat < 0) continue; // 缺少关键列，跳过

            // 4. 遍历数据行（从表头下一行开始）
            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(colLoc).GetString().Trim();
                var mat = row.Cell(colMat).GetString().Trim();
                if (string.IsNullOrEmpty(loc) && string.IsNullOrEmpty(mat)) continue;

                // 跳过可能重复的表头行（比如数据中间插入的表头）
                if (loc.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                    mat.Equals("Item", StringComparison.OrdinalIgnoreCase))
                    continue;

                var item = new InventoryItem
                {
                    Area = ws.Name,
                    Location = loc,
                    MaterialCode = mat,
                    Description = colDesc > 0 ? row.Cell(colDesc).GetString().Trim() : "",
                    Unit = colUnit > 0 ? row.Cell(colUnit).GetString().Trim() : "",
                    PoNumber = colPo > 0 ? row.Cell(colPo).GetString().Trim() : "",
                    // 解析数量（使用 decimal 兼容 1.25、0.5 等小数）
                    ExpectedQuantity = colQty > 0 && decimal.TryParse(row.Cell(colQty).GetString(), out var q) ? q : 0
                };

                // 恢复历史状态（断点续盘）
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

    /// <summary>将盘点结果写回 Excel（支持多 Sheet 和追加账外物料）</summary>
    public void WriteAll(Stream originalExcel, Stream outputExcel, List<InventorySheet> sheets)
    {
        using var wb = new XLWorkbook(originalExcel);

        foreach (var sheetData in sheets)
        {
            var ws = wb.Worksheet(sheetData.AreaName);
            if (ws == null) continue;

            // 重新定位表头行
            IXLRow? headerRow = null;
            int headerRowIndex = 0;
            for (int i = 1; i <= Math.Min(10, ws.LastRowUsed()?.RowNumber() ?? 10); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("Location", StringComparison.OrdinalIgnoreCase) ||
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

            int colLoc = FindCol(headers, "Location", "库位");
            int colMat = FindCol(headers, "Item", "物料编码");

            // 如果原表没有状态和实际数量列，自动在最后追加
            int colState = FindCol(headers, "已确认", "Confirm Status");
            if (colState < 0) { colState = ws.LastColumnUsed()!.ColumnNumber() + 1; headerRow.Cell(colState).Value = "已确认"; }

            int colActual = FindCol(headers, "实际数量", "Actual Quantity");
            if (colActual < 0) { colActual = ws.LastColumnUsed()!.ColumnNumber() + 1; headerRow.Cell(colActual).Value = "实际数量"; }

            // 建立快速索引
            var lookup = sheetData.Items
                .Where(i => i.State != ConfirmState.NotScanned || i.IsUnexpected)
                .GroupBy(i => $"{i.Location.Trim().ToUpperInvariant()}|{i.MaterialCode.Trim().ToUpperInvariant()}")
                .ToDictionary(g => g.Key, g => g.First());

            // 1. 更新原有行
            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = row.Cell(colLoc).GetString().Trim().ToUpperInvariant();
                var mat = row.Cell(colMat).GetString().Trim().ToUpperInvariant();
                if (lookup.TryGetValue($"{loc}|{mat}", out var item))
                {
                    row.Cell(colState).Value = item.StateText;
                    if (item.State == ConfirmState.NotOk && item.ActualQuantity.HasValue)
                        row.Cell(colActual).Value = item.ActualQuantity.Value;
                    else if (item.IsUnexpected && item.ActualQuantity.HasValue)
                        row.Cell(colActual).Value = item.ActualQuantity.Value;
                }
            }

            // 2. 追加账外物料
            var unexpectedItems = sheetData.Items.Where(i => i.IsUnexpected && i.State != ConfirmState.NotScanned).ToList();
            if (unexpectedItems.Any())
            {
                int nextRow = ws.LastRowUsed()!.RowNumber() + 1;
                foreach (var item in unexpectedItems)
                {
                    var row = ws.Row(nextRow);
                    if (colLoc > 0) row.Cell(colLoc).Value = item.Location;
                    if (colMat > 0) row.Cell(colMat).Value = item.MaterialCode;

                    int colDesc = FindCol(headers, "Description", "物料描述");
                    if (colDesc > 0) row.Cell(colDesc).Value = item.Description;

                    int colUnit = FindCol(headers, "Unit", "单位");
                    if (colUnit > 0) row.Cell(colUnit).Value = item.Unit;

                    int colPo = FindCol(headers, "PO", "PO号", "订单号");
                    if (colPo > 0) row.Cell(colPo).Value = item.PoNumber;

                    int colQty = FindCol(headers, "Inventory on Hand", "数量");
                    if (colQty > 0) row.Cell(colQty).Value = item.ExpectedQuantity;

                    row.Cell(colState).Value = "账外";
                    row.Cell(colActual).Value = item.ActualQuantity ?? 0;

                    nextRow++;
                }
            }
        }

        wb.SaveAs(outputExcel);
    }

    /// <summary>辅助方法：在表头字典中模糊查找匹配的列号</summary>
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