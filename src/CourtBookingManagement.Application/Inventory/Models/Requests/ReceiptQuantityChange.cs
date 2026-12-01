namespace CourtBookingManagement.Application.Inventory.Models.Requests;

public sealed record ReceiptQuantityChange(Guid ProductId, decimal Quantity);
