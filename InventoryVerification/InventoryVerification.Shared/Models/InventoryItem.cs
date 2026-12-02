using System;

namespace InventoryVerification.Shared.Models;

public enum ConfirmState { NotScanned = 0, Ok = 1, NotOk = 2 }

public class InventoryItem
{
    public string Area { get; set; } = "";          // 区域（Sheet名）
    public string Location { get; set; } = "";      // 库位
    public string MaterialCode { get; set; } = "";  // 物料编码
    public string Description { get; set; } = "";   // 物料描述
    public string Unit { get; set; } = "";          // 单位 (新增)
    public string PoNumber { get; set; } = "";      // PO号 (新增)

    // 改用 decimal 支持小数
    public decimal ExpectedQuantity { get; set; }   // 预期数量
    public decimal? ActualQuantity { get; set; }    // 实际数量
    public ConfirmState State { get; set; } = ConfirmState.NotScanned;
    public DateTime? ScannedAt { get; set; }
    public bool IsUnexpected { get; set; } = false; // 账外

    public string StateText => IsUnexpected ? "账外" : State switch
    {
        ConfirmState.Ok => "OK",
        ConfirmState.NotOk => "NC",
        _ => ""
    };
}