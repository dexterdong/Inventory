using ClosedXML.Excel;
using InventoryVerification.Shared.Models;

namespace InventoryVerification.Shared.Services;

public class ExcelTemplateService
{
    /// <summary>读取整个 Excel 文件，返回多 Sheet 列表（适配标准模板）</summary>
    public List<InventorySheet> ReadAll(Stream excelStream)
    {
        var sheets = new List<InventorySheet>();
        using var wb = new XLWorkbook(excelStream);

        foreach (var ws in wb.Worksheets)
        {
            var sheet = new InventorySheet { AreaName = ws.Name };
            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 10;

            // 1. 定位表头行（前10行找包含 "库位" 或 "物料" 的行）
            int headerRowIndex = 0;
            for (int i = 1; i <= Math.Min(10, maxRow); i++)
            {
                var row = ws.Row(i);
                var text = row.CellsUsed().Select(c => c.GetString().Trim()).ToList();
                if (text.Any(t => t.Contains("库位", StringComparison.OrdinalIgnoreCase) ||
                                  t.Contains("物料", StringComparison.OrdinalIgnoreCase)))
                {
                    headerRowIndex = i;
                    break;
                }
            }

            if (headerRowIndex == 0) continue;

            // 2. 动态查找表头对应的列号
            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(headerRowIndex).CellsUsed())
            {
                var text = cell.GetString().Trim();
                if (!string.IsNullOrEmpty(text) && !headers.ContainsKey(text))
                    headers[text] = cell.Address.ColumnNumber;
            }

            int colWarehouse = FindCol(headers, "仓库");
            int colLocation = FindCol(headers, "库位");
            int colMaterial = FindCol(headers, "物料");
            int colDesc = FindCol(headers, "描述");
            int colQty = FindCol(headers, "数量");
            int colUnit = FindCol(headers, "单位");
            int colRemark = FindCol(headers, "备注");
            int colState = FindCol(headers, "状态");
            int colActual = FindCol(headers, "实际数量");

            // 3. 遍历数据行
            string currentWarehouse = "";
            string currentLoc = "";
            string currentMat = "";

            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var warehouse = colWarehouse > 0 ? row.Cell(colWarehouse).GetString().Trim() : "";
                var loc = colLocation > 0 ? row.Cell(colLocation).GetString().Trim() : "";
                var mat = colMaterial > 0 ? row.Cell(colMaterial).GetString().Trim() : "";

                // 处理空白单元格向下继承（同一仓库、同一库位、同一物料可能合并或留空）
                if (!string.IsNullOrEmpty(warehouse)) currentWarehouse = warehouse;
                if (!string.IsNullOrEmpty(loc)) currentLoc = loc;
                if (!string.IsNullOrEmpty(mat)) currentMat = mat;

                if (string.IsNullOrEmpty(currentLoc) && string.IsNullOrEmpty(currentMat)) continue;
                if (currentLoc.Equals("库位", StringComparison.OrdinalIgnoreCase) ||
                    currentMat.Equals("物料", StringComparison.OrdinalIgnoreCase)) continue;

                var item = new InventoryItem
                {
                    Area = ws.Name,
                    Location = currentLoc,
                    MaterialCode = currentMat,
                    Description = colDesc > 0 ? row.Cell(colDesc).GetString().Trim() : "",
                    Unit = colUnit > 0 ? row.Cell(colUnit).GetString().Trim() : "",
                    ExpectedQuantity = colQty > 0 && decimal.TryParse(row.Cell(colQty).GetString(), out var q) ? q : 0
                };

                // 读取已有的盘点状态（支持断点续盘）
                if (colState > 0)
                {
                    var s = row.Cell(colState).GetString().Trim().ToUpperInvariant();
                    item.State = s == "OK" ? ConfirmState.Ok :
                                 s == "NC" ? ConfirmState.NotOk :
                                 s == "缺失" ? ConfirmState.Missing : ConfirmState.NotScanned;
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

    /// <summary>将盘点结果写回 Excel（适配标准模板，动态识别列）</summary>
    public void WriteAll(Stream originalExcel, Stream outputExcel, List<InventorySheet> sheets)
    {
        using var wb = new XLWorkbook(originalExcel);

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
                if (text.Any(t => t.Contains("物料", StringComparison.OrdinalIgnoreCase))) { headerRowIndex = i; break; }
            }
            if (headerRowIndex == 0) continue;

            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(headerRowIndex).CellsUsed())
                headers[cell.GetString().Trim()] = cell.Address.ColumnNumber;

            int colWarehouse = FindCol(headers, "仓库");
            int colLocation = FindCol(headers, "库位");
            int colMaterial = FindCol(headers, "物料");
            int colDesc = FindCol(headers, "描述");
            int colQty = FindCol(headers, "数量");
            int colUnit = FindCol(headers, "单位");
            int colRemark = FindCol(headers, "备注");

            // 状态和实际数量列若不存在，则自动在最后追加
            int colState = FindCol(headers, "状态");
            if (colState < 0)
            {
                colState = ws.LastColumnUsed()!.ColumnNumber() + 1;
                ws.Cell(headerRowIndex, colState).Value = "状态";
            }

            int colActual = FindCol(headers, "实际数量");
            if (colActual < 0)
            {
                colActual = ws.LastColumnUsed()!.ColumnNumber() + 1;
                ws.Cell(headerRowIndex, colActual).Value = "实际数量";
            }

            var lookup = sheetData.Items
                .Where(i => i.State != ConfirmState.NotScanned || i.IsUnexpected)
                .GroupBy(i => $"{NormKey(i.Location)}|{NormKey(i.MaterialCode)}")
                .ToDictionary(g => g.Key, g => g.First());

            string currentLoc = "";
            string currentMat = "";

            // 遍历原表行，更新状态和实际数量
            foreach (var row in ws.RowsUsed().Skip(headerRowIndex))
            {
                var loc = colLocation > 0 ? row.Cell(colLocation).GetString().Trim() : "";
                var mat = colMaterial > 0 ? row.Cell(colMaterial).GetString().Trim() : "";

                if (!string.IsNullOrEmpty(loc)) currentLoc = loc;
                if (!string.IsNullOrEmpty(mat)) currentMat = mat;

                if (string.IsNullOrEmpty(currentLoc) && string.IsNullOrEmpty(currentMat)) continue;
                if (currentLoc.Equals("库位", StringComparison.OrdinalIgnoreCase) ||
                    currentMat.Equals("物料", StringComparison.OrdinalIgnoreCase)) continue;

                var locKey = NormKey(currentLoc);
                var matKey = NormKey(currentMat);

                if (lookup.TryGetValue($"{locKey}|{matKey}", out var item))
                {
                    row.Cell(colState).Value = item.StateText;

                    // 只在 NC 时写入实际数量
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

                    if (colLocation > 0) row.Cell(colLocation).Value = item.Location;
                    if (colMaterial > 0) row.Cell(colMaterial).Value = item.MaterialCode;
                    if (colDesc > 0) row.Cell(colDesc).Value = item.Description;
                    if (colQty > 0) row.Cell(colQty).Value = item.ActualQuantity ?? 0;
                    if (colUnit > 0) row.Cell(colUnit).Value = item.Unit;

                    row.Cell(colState).Value = "账外";
                    row.Cell(colActual).Value = item.ActualQuantity ?? 0;

                    nextRow++;
                }
            }
        }
        wb.SaveAs(outputExcel);
    }

    /// <summary>动态列查找辅助方法</summary>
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
