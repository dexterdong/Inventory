using System;
using System.Text.Json.Serialization;

namespace InventoryVerification.Shared.Models;

public enum ConfirmState { NotScanned = 0, Ok = 1, NotOk = 2, Missing = 3 }

public class InventoryItem
{
    public string Area { get; set; } = "";
    public string Location { get; set; } = "";
    public string MaterialCode { get; set; } = "";
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "";
    public string PoNumber { get; set; } = "";

    public decimal ExpectedQuantity { get; set; }
    public decimal? ActualQuantity { get; set; }

    public ConfirmState State { get; set; } = ConfirmState.NotScanned;
    public DateTime? ScannedAt { get; set; }
    public bool IsUnexpected { get; set; } = false;

    [JsonIgnore]
    public bool IsSelected { get; set; }

    public string StateText => IsUnexpected ? "账外" : State switch
    {
        ConfirmState.Ok => "OK",
        ConfirmState.NotOk => "NC",
        ConfirmState.Missing => "缺失", 
        _ => ""
    };
}