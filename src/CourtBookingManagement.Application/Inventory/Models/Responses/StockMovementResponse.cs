namespace CourtBookingManagement.Application.Inventory.Models.Responses;

public sealed record StockMovementResponse(
    Guid Id,
    Guid ProductId,
    string Sku,
    string ProductName,
    string MovementType,
    decimal Quantity,
    decimal QuantityBefore,
    decimal QuantityAfter,
    string? ReferenceType,
    Guid? ReferenceId,
    string? Notes,
    DateTime CreatedAt,
    Guid? CreatedBy,
    string CategoryName,
    decimal? UnitCost,
    string Unit,
    bool IsDraft,
    string? SupplierName,
    string ProductCode,
    string? OrderCode);
