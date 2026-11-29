namespace CourtBookingManagement.Application.Sales.Models.Responses;

public sealed record PosTransferStatus(string Status, SalesOrderResponse? Order = null);
