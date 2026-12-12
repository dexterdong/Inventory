using System.Collections.Generic;

namespace InventoryVerification.Shared.Models;

public class AppSettings
{
    // 默认单位列表
    public List<string> UnitList { get; set; } = new() { "kg", "L", "m", "m2", "pc", "pcs" };
}