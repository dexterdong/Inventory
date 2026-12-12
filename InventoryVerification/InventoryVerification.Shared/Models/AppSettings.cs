using System.Collections.Generic;

namespace InventoryVerification.Shared.Models;

public class AppSettings
{
    // 默认单位列表
    public List<string> UnitList { get; set; } = new() { "pc", "pcs","kg", "L", "m", "m2" };
}