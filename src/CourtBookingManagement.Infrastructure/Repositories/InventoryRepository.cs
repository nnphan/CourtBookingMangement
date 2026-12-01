using System.Data;
using CourtBookingManagement.Application.Abstractions.Data;
using CourtBookingManagement.Application.Inventory.Models.Requests;
using CourtBookingManagement.Application.Inventory.Models.Responses;
using CourtBookingManagement.Application.Inventory.Repositories;
using CourtBookingManagement.Application.Matching.Models;
using Dapper;

namespace CourtBookingManagement.Infrastructure.Repositories;

public sealed class InventoryRepository(ISqlConnectionFactory connectionFactory) : IInventoryRepository
{
    public async Task<IReadOnlyDictionary<Guid, string>> GetProductSuppliersAsync(Guid branchId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var suppliers = await connection.QueryAsync<(Guid ProductId, string SupplierName)>(new CommandDefinition("""
            SELECT DISTINCT ON (item.product_id) item.product_id, receipt.supplier_name
            FROM inventory.goods_receipts receipt
            JOIN inventory.goods_receipt_items item ON item.goods_receipt_id = receipt.id
            WHERE receipt.branch_id = @BranchId AND receipt.status = 'POSTED'
              AND NULLIF(btrim(receipt.supplier_name), '') IS NOT NULL
            ORDER BY item.product_id, COALESCE(receipt.posted_at, receipt.created_at) DESC, receipt.id DESC;
            """, new { BranchId = branchId }, cancellationToken: cancellationToken));
        return suppliers.ToDictionary(row => row.ProductId, row => row.SupplierName);
    }

    public async Task<InventoryOperationResult> UpdateReceiptQuantitiesAsync(Guid branchId, Guid receiptId,
        IReadOnlyList<ReceiptQuantityChange> items, Guid actorId, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var receipt = new { BranchId = branchId, ReceiptId = receiptId, ActorId = actorId };
        var status = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT status FROM inventory.goods_receipts
            WHERE branch_id = @BranchId AND id = @ReceiptId
            FOR UPDATE;
            """, receipt, transaction, cancellationToken: cancellationToken));
        if (status is null)
            return new(InventoryOperationStatus.NotFound);
        if (status is not ("DRAFT" or "POSTED"))
            return new(InventoryOperationStatus.InvalidState);

        var originalItems = (await connection.QueryAsync<ReceiptPostingItem>(new CommandDefinition("""
            SELECT product_id AS ProductId, quantity AS Quantity
            FROM inventory.goods_receipt_items
            WHERE goods_receipt_id = @ReceiptId;
            """, receipt, transaction, cancellationToken: cancellationToken))).ToDictionary(item => item.ProductId);

        foreach (var item in items.OrderBy(item => item.ProductId))
        {
            if (!originalItems.TryGetValue(item.ProductId, out var original))
                return new(InventoryOperationStatus.InvalidReceiptItems);
            var delta = item.Quantity - original.Quantity;
            if (delta == 0)
                continue;

            var change = new { BranchId = branchId, ReceiptId = receiptId, ActorId = actorId,
                item.ProductId, item.Quantity, Delta = delta };
            if (status == "POSTED")
            {
                var balance = await connection.QuerySingleOrDefaultAsync<LockedInventoryBalance>(new CommandDefinition("""
                    SELECT product_id AS ProductId, quantity_on_hand AS QuantityOnHand,
                           quantity_reserved AS QuantityReserved
                    FROM inventory.branch_inventory
                    WHERE branch_id = @BranchId AND product_id = @ProductId
                    FOR UPDATE;
                    """, change, transaction, cancellationToken: cancellationToken));
                if (balance is null)
                    return new(InventoryOperationStatus.ProductNotConfigured);
                var after = balance.QuantityOnHand + delta;
                if (after < balance.QuantityReserved)
                    return new(InventoryOperationStatus.InsufficientStock);
                if (after > 999_999_999.999m)
                    return new(InventoryOperationStatus.QuantityLimitExceeded);

                await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE inventory.branch_inventory
                    SET quantity_on_hand = quantity_on_hand + @Delta, updated_at = now(), updated_by = @ActorId
                    WHERE branch_id = @BranchId AND product_id = @ProductId;

                    INSERT INTO inventory.stock_movements
                        (branch_id, product_id, movement_type, quantity, quantity_before, quantity_after,
                         reference_type, reference_id, notes, created_by)
                    SELECT @BranchId, @ProductId,
                           CASE WHEN @Delta > 0 THEN 'ADJUSTMENT_IN' ELSE 'ADJUSTMENT_OUT' END,
                           @Delta, quantity_on_hand - @Delta, quantity_on_hand,
                           'GOODS_RECEIPT_CORRECTION', @ReceiptId, 'Goods receipt quantity corrected', @ActorId
                    FROM inventory.branch_inventory
                    WHERE branch_id = @BranchId AND product_id = @ProductId;
                    """, change, transaction, cancellationToken: cancellationToken));
            }

            var updated = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE inventory.goods_receipt_items
                SET quantity = @Quantity, line_total = round(@Quantity * unit_cost, 2)
                WHERE goods_receipt_id = @ReceiptId AND product_id = @ProductId
                  AND round(@Quantity * unit_cost, 2) <= 9999999999.99;
                """, change, transaction, cancellationToken: cancellationToken));
            if (updated == 0)
                return new(InventoryOperationStatus.QuantityLimitExceeded);
        }

        var receiptUpdated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE inventory.goods_receipts
            SET total_cost = totals.amount, updated_at = now(), updated_by = @ActorId
            FROM (SELECT sum(line_total) AS amount FROM inventory.goods_receipt_items
                  WHERE goods_receipt_id = @ReceiptId) totals
            WHERE id = @ReceiptId AND totals.amount <= 9999999999.99;
            """, receipt, transaction, cancellationToken: cancellationToken));
        if (receiptUpdated == 0)
            return new(InventoryOperationStatus.QuantityLimitExceeded);

        transaction.Commit();
        return new(InventoryOperationStatus.Succeeded, receiptId);
    }

    public async Task<bool> UpdatePostedReceiptSupplierAsync(Guid branchId, Guid receiptId, string? supplierName,
        Guid actorId, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE inventory.goods_receipts
            SET supplier_name = @SupplierName, updated_at = now(), updated_by = @ActorId
            WHERE branch_id = @BranchId AND id = @ReceiptId AND status = 'POSTED';
            """, new { BranchId = branchId, ReceiptId = receiptId, SupplierName = supplierName, ActorId = actorId },
            cancellationToken: cancellationToken)) == 1;
    }

    public async Task<IReadOnlyList<InventoryCategoryResponse>> GetCategoriesAsync(
        Guid branchId, CancellationToken cancellationToken, bool includeHistory = false)
    {
        const string sql = """
            SELECT DISTINCT c.id AS Id, c.name AS Name
            FROM catalog.branch_products bp
            JOIN catalog.products p ON p.id = bp.product_id
            JOIN catalog.product_categories c ON c.id = p.category_id
            WHERE bp.branch_id = @BranchId AND p.track_inventory
              AND p.is_active AND p.deleted_at IS NULL
              AND c.is_active AND c.deleted_at IS NULL
            UNION
            SELECT c.id, c.name
            FROM catalog.product_categories c
            JOIN catalog.products p ON p.category_id = c.id
            WHERE @IncludeHistory AND (
                EXISTS (SELECT 1 FROM inventory.stock_movements sm
                        WHERE sm.branch_id = @BranchId AND sm.product_id = p.id
                          AND sm.movement_type IN ('GOODS_RECEIPT', 'SALE'))
                OR EXISTS (SELECT 1 FROM inventory.goods_receipt_items item
                           JOIN inventory.goods_receipts receipt ON receipt.id = item.goods_receipt_id
                           WHERE receipt.branch_id = @BranchId AND receipt.status = 'DRAFT' AND item.product_id = p.id)
            )
            ORDER BY Name, Id;
            """;
        using var connection = connectionFactory.CreateConnection();
        return (await connection.QueryAsync<InventoryCategoryResponse>(
            new CommandDefinition(sql, new { BranchId = branchId, IncludeHistory = includeHistory },
                cancellationToken: cancellationToken))).AsList();
    }

    public async Task<PagedResult<InventoryBalanceResponse>> SearchBalancesAsync(
        Guid branchId,
        InventoryBalanceSearchRequest request,
        CancellationToken cancellationToken)
    {
        const string filterSql = """
            FROM catalog.branch_products bp
            JOIN catalog.products p ON p.id = bp.product_id
            JOIN catalog.product_categories c ON c.id = p.category_id
            LEFT JOIN inventory.branch_inventory bi
                ON bi.branch_id = bp.branch_id AND bi.product_id = bp.product_id
            WHERE bp.branch_id = @BranchId
              AND p.track_inventory
              AND p.is_active
              AND p.deleted_at IS NULL
              AND c.is_active
              AND c.deleted_at IS NULL
              AND (@Search IS NULL OR p.name ILIKE @Search OR p.sku ILIKE @Search OR p.barcode ILIKE @Search)
              AND (NOT @LowStockOnly OR COALESCE(bi.quantity_on_hand, 0) <= COALESCE(bi.reorder_level, 0))
              AND (@CategoryId::uuid IS NULL OR p.category_id = @CategoryId)
              AND (@StockStatus::text IS NULL OR @StockStatus = CASE
                    WHEN COALESCE(bi.quantity_on_hand, 0) <= 0 THEN 'OUT_OF_STOCK'
                    WHEN bi.quantity_on_hand <= bi.reorder_level THEN 'LOW_STOCK'
                    ELSE 'IN_STOCK'
                  END)
            """;
        var parameters = new
        {
            BranchId = branchId,
            Search = string.IsNullOrWhiteSpace(request.Search) ? null : $"%{request.Search}%",
            request.LowStockOnly,
            request.CategoryId,
            request.StockStatus,
            request.PageSize,
            Offset = (long)(request.Page - 1) * request.PageSize
        };
        const string dataSql = $"""
            SELECT
                p.id AS ProductId,
                p.sku AS Sku,
                p.barcode AS Barcode,
                p.name AS ProductName,
                c.name AS CategoryName,
                p.unit AS Unit,
                COALESCE(bi.quantity_on_hand, 0) AS QuantityOnHand,
                COALESCE(bi.quantity_reserved, 0) AS QuantityReserved,
                COALESCE(bi.quantity_on_hand, 0) - COALESCE(bi.quantity_reserved, 0) AS AvailableQuantity,
                COALESCE(bi.reorder_level, 0) AS ReorderLevel,
                COALESCE(bi.updated_at, bp.updated_at) AS UpdatedAt
                {filterSql}
                ORDER BY
                    c.name,
                    p.name,
                    p.id
                LIMIT @PageSize
                OFFSET @Offset;
            """;

        using var connection = connectionFactory.CreateConnection();
        var items = (await connection.QueryAsync<InventoryBalanceResponse>(new CommandDefinition(
            dataSql,
            parameters,
            cancellationToken: cancellationToken))).AsList();
        var count = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) " + filterSql,
            parameters,
            cancellationToken: cancellationToken));
        return PagedResult<InventoryBalanceResponse>.Create(items, request.Page, request.PageSize, count);
    }

    public async Task<PagedResult<StockMovementResponse>> SearchMovementsAsync(
        Guid branchId,
        StockMovementSearchRequest request,
        CancellationToken cancellationToken)
    {
        const string filterSql = """
            FROM inventory.stock_movements sm
            JOIN catalog.products p ON p.id = sm.product_id
            JOIN catalog.product_categories c ON c.id = p.category_id
            LEFT JOIN inventory.goods_receipts gr
                ON sm.movement_type = 'GOODS_RECEIPT' AND sm.reference_id = gr.id AND gr.branch_id = sm.branch_id
            LEFT JOIN inventory.goods_receipt_items gri
                ON gri.goods_receipt_id = gr.id AND gri.product_id = sm.product_id
            LEFT JOIN sales.sales_orders so
                ON sm.movement_type = 'SALE' AND sm.reference_type = 'SALES_ORDER'
                AND so.id = sm.reference_id AND so.branch_id = sm.branch_id
            WHERE sm.branch_id = @BranchId
              AND (@ProductId::uuid IS NULL OR sm.product_id = @ProductId)
              AND (@CategoryId::uuid IS NULL OR p.category_id = @CategoryId)
              AND (@Search::text IS NULL OR p.name ILIKE @Search)
              AND (@MovementType IS NULL OR sm.movement_type = @MovementType)
              AND (@From::timestamptz IS NULL OR sm.created_at >= @From)
              AND (@To::timestamptz IS NULL OR sm.created_at <= @To)
              AND (@Month::date IS NULL OR (
                  sm.created_at >= (@Month::date::timestamp AT TIME ZONE 'Asia/Ho_Chi_Minh')
                  AND sm.created_at < ((@Month::date + interval '1 month') AT TIME ZONE 'Asia/Ho_Chi_Minh')))
            """;
        var parameters = new
        {
            BranchId = branchId,
            request.ProductId,
            request.CategoryId,
            request.Month,
            Search = string.IsNullOrWhiteSpace(request.Search) ? null : $"%{request.Search.Trim()}%",
            request.MovementType,
            request.IncludeDraftReceipts,
            request.From,
            request.To,
            request.PageSize,
            Offset = (long)(request.Page - 1) * request.PageSize
        };
        const string rowsSql = $"""
            SELECT
                sm.id AS Id,
                sm.product_id AS ProductId,
                p.sku AS Sku,
                p.name AS ProductName,
                sm.movement_type AS MovementType,
                CASE WHEN @IncludeDraftReceipts THEN COALESCE(gri.quantity, sm.quantity) ELSE sm.quantity END AS Quantity,
                sm.quantity_before AS QuantityBefore,
                sm.quantity_after AS QuantityAfter,
                sm.reference_type AS ReferenceType,
                sm.reference_id AS ReferenceId,
                sm.notes AS Notes,
                sm.created_at AS CreatedAt,
                sm.created_by AS CreatedBy,
                c.name AS CategoryName,
                gri.unit_cost AS UnitCost,
                p.unit AS Unit,
                FALSE AS IsDraft,
                gr.supplier_name AS SupplierName,
                p.product_code AS ProductCode,
                so.order_code AS OrderCode
                {filterSql}
            UNION ALL
            SELECT
                item.id, item.product_id, product.sku, product.name, 'GOODS_RECEIPT',
                item.quantity, 0, 0, 'GOODS_RECEIPT', receipt.id, receipt.notes,
                receipt.created_at, receipt.created_by, category.name, item.unit_cost,
                product.unit, TRUE, receipt.supplier_name, product.product_code, NULL::varchar
            FROM inventory.goods_receipts receipt
            JOIN inventory.goods_receipt_items item ON item.goods_receipt_id = receipt.id
            JOIN catalog.products product ON product.id = item.product_id
            JOIN catalog.product_categories category ON category.id = product.category_id
            WHERE @IncludeDraftReceipts AND @MovementType = 'GOODS_RECEIPT'
              AND receipt.branch_id = @BranchId AND receipt.status = 'DRAFT'
              AND (@ProductId::uuid IS NULL OR item.product_id = @ProductId)
              AND (@CategoryId::uuid IS NULL OR product.category_id = @CategoryId)
              AND (@Search::text IS NULL OR product.name ILIKE @Search)
              AND (@From::timestamptz IS NULL OR receipt.created_at >= @From)
              AND (@To::timestamptz IS NULL OR receipt.created_at <= @To)
              AND (@Month::date IS NULL OR (
                  receipt.created_at >= (@Month::date::timestamp AT TIME ZONE 'Asia/Ho_Chi_Minh')
                  AND receipt.created_at < ((@Month::date + interval '1 month') AT TIME ZONE 'Asia/Ho_Chi_Minh')))
            """;

        using var connection = connectionFactory.CreateConnection();
        var items = (await connection.QueryAsync<StockMovementResponse>(new CommandDefinition(
            $"SELECT * FROM ({rowsSql}) AS rows ORDER BY CreatedAt DESC, Id DESC LIMIT @PageSize OFFSET @Offset;",
            parameters,
            cancellationToken: cancellationToken))).AsList();
        var count = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT COUNT(*) FROM ({rowsSql}) AS rows;",
            parameters,
            cancellationToken: cancellationToken));
        return PagedResult<StockMovementResponse>.Create(items, request.Page, request.PageSize, count);
    }

    public async Task<PagedResult<GoodsReceiptResponse>> SearchReceiptsAsync(
        Guid branchId,
        GoodsReceiptSearchRequest request,
        CancellationToken cancellationToken)
    {
        const string filterSql = """
            FROM inventory.goods_receipts gr
            WHERE gr.branch_id = @BranchId
              AND (@Status IS NULL OR gr.status = @Status)
              AND (@Search IS NULL OR gr.receipt_code ILIKE @Search
                   OR gr.supplier_name ILIKE @Search OR gr.supplier_reference ILIKE @Search)
            """;
        var parameters = new
        {
            BranchId = branchId,
            request.Status,
            Search = string.IsNullOrWhiteSpace(request.Search) ? null : $"%{request.Search}%",
            request.PageSize,
            Offset = (long)(request.Page - 1) * request.PageSize
        };
        const string dataSql = $"""
            SELECT
                gr.id AS Id,
                gr.branch_id AS BranchId,
                gr.receipt_code AS ReceiptCode,
                gr.supplier_name AS SupplierName,
                gr.supplier_reference AS SupplierReference,
                gr.status AS Status,
                gr.total_cost AS TotalCost,
                gr.notes AS Notes,
                gr.created_at AS CreatedAt,
                gr.posted_at AS PostedAt,
                gr.posted_by AS PostedBy
                {filterSql}
                ORDER BY 
                    gr.created_at DESC, 
                    gr.id DESC LIMIT 
                @PageSize 
                OFFSET @Offset;

            """;

        using var connection = connectionFactory.CreateConnection();
        var items = (await connection.QueryAsync<GoodsReceiptResponse>(new CommandDefinition(
            dataSql,
            parameters,
            cancellationToken: cancellationToken))).AsList();
        var count = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) " + filterSql,
            parameters,
            cancellationToken: cancellationToken));
        return PagedResult<GoodsReceiptResponse>.Create(items, request.Page, request.PageSize, count);
    }

    public async Task<GoodsReceiptResponse?> GetReceiptAsync(
        Guid branchId,
        Guid receiptId,
        CancellationToken cancellationToken)
    {
        const string headerSql = """
            SELECT
                gr.id AS Id,
                gr.branch_id AS BranchId,
                gr.receipt_code AS ReceiptCode,
                gr.supplier_name AS SupplierName,
                gr.supplier_reference AS SupplierReference,
                gr.status AS Status,
                gr.total_cost AS TotalCost,
                gr.notes AS Notes,
                gr.created_at AS CreatedAt,
                gr.posted_at AS PostedAt,
                gr.posted_by AS PostedBy
            FROM inventory.goods_receipts gr
            WHERE gr.branch_id = @BranchId AND gr.id = @ReceiptId;
            """;
        using var connection = connectionFactory.CreateConnection();
        var receipt = await connection.QuerySingleOrDefaultAsync<GoodsReceiptResponse>(new CommandDefinition(
            headerSql,
            new { BranchId = branchId, ReceiptId = receiptId },
            cancellationToken: cancellationToken));
        if (receipt is null)
        {
            return null;
        }

        var items = await connection.QueryAsync<GoodsReceiptItemResponse>(new CommandDefinition("""
            SELECT
                gri.product_id AS ProductId,
                p.sku AS Sku,
                p.name AS ProductName,
                p.unit AS Unit,
                gri.quantity AS Quantity,
                gri.unit_cost AS UnitCost,
                gri.line_total AS LineTotal,
                category.name AS CategoryName,
                p.product_code AS ProductCode
            FROM inventory.goods_receipt_items gri
            JOIN catalog.products p ON p.id = gri.product_id
            JOIN catalog.product_categories category ON category.id = p.category_id
            WHERE gri.goods_receipt_id = @ReceiptId
            ORDER BY p.name, p.id;
            """,
            new { ReceiptId = receiptId },
            cancellationToken: cancellationToken));
        return receipt with { Items = items.AsList() };
    }

    public async Task<InventoryOperationResult> CreateReceiptDraftAsync(
        Guid branchId,
        GoodsReceiptDraftRequest request,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            if (!await InventoryProductsAreEligibleAsync(connection, transaction, null,
                    request.Items.Select(item => item.ProductId).ToArray(), cancellationToken))
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.ProductNotConfigured);
            }

            var receiptId = Guid.NewGuid();
            var receiptCode = $"GR-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}";
            var total = CalculateTotal(request.Items);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO inventory.goods_receipts
                    (id, receipt_code, branch_id, supplier_name, supplier_reference, status,
                     total_cost, notes, created_by, updated_by)
                VALUES
                    (@Id, @ReceiptCode, @BranchId, @SupplierName, @SupplierReference, 'DRAFT',
                     @TotalCost, @Notes, @ActorId, @ActorId);
                """,
                new
                {
                    Id = receiptId,
                    ReceiptCode = receiptCode,
                    BranchId = branchId,
                    request.SupplierName,
                    request.SupplierReference,
                    TotalCost = total,
                    request.Notes,
                    ActorId = actorId
                },
                transaction,
                cancellationToken: cancellationToken));
            await InsertReceiptItemsAsync(connection, transaction, receiptId, request.Items, cancellationToken);
            transaction.Commit();
            return new(InventoryOperationStatus.Succeeded, receiptId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<InventoryOperationResult> UpdateReceiptDraftAsync(
        Guid branchId,
        Guid receiptId,
        GoodsReceiptDraftRequest request,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var status = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
                SELECT status
                FROM inventory.goods_receipts
                WHERE id = @ReceiptId AND branch_id = @BranchId
                FOR UPDATE;
                """,
                new { ReceiptId = receiptId, BranchId = branchId },
                transaction,
                cancellationToken: cancellationToken));
            if (status is null)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.NotFound);
            }

            if (status != "DRAFT")
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.InvalidState);
            }

            if (!await InventoryProductsAreEligibleAsync(connection, transaction, null,
                    request.Items.Select(item => item.ProductId).ToArray(), cancellationToken))
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.ProductNotConfigured);
            }

            var updated = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE inventory.goods_receipts
                SET supplier_name = @SupplierName,
                    supplier_reference = @SupplierReference,
                    total_cost = @TotalCost,
                    notes = @Notes,
                    updated_at = now(),
                    updated_by = @ActorId
                WHERE id = @ReceiptId AND branch_id = @BranchId AND status = 'DRAFT';
                """,
                new
                {
                    ReceiptId = receiptId,
                    BranchId = branchId,
                    request.SupplierName,
                    request.SupplierReference,
                    TotalCost = CalculateTotal(request.Items),
                    request.Notes,
                    ActorId = actorId
                },
                transaction,
                cancellationToken: cancellationToken));
            if (updated != 1)
            {
                throw new InvalidOperationException("The locked goods receipt draft was not updated.");
            }

            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM inventory.goods_receipt_items WHERE goods_receipt_id = @ReceiptId;",
                new { ReceiptId = receiptId },
                transaction,
                cancellationToken: cancellationToken));
            await InsertReceiptItemsAsync(connection, transaction, receiptId, request.Items, cancellationToken);
            transaction.Commit();
            return new(InventoryOperationStatus.Succeeded, receiptId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<InventoryOperationResult> PostReceiptAsync(
        Guid branchId,
        Guid receiptId,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var status = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
                SELECT status
                FROM inventory.goods_receipts
                WHERE id = @ReceiptId AND branch_id = @BranchId
                FOR UPDATE;
                """,
                new { ReceiptId = receiptId, BranchId = branchId },
                transaction,
                cancellationToken: cancellationToken));
            if (status is null)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.NotFound);
            }

            if (status != "DRAFT")
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.InvalidState);
            }

            var items = (await connection.QueryAsync<ReceiptPostingItem>(new CommandDefinition("""
                SELECT product_id AS ProductId, quantity AS Quantity
                FROM inventory.goods_receipt_items
                WHERE goods_receipt_id = @ReceiptId
                ORDER BY product_id;
                """,
                new { ReceiptId = receiptId },
                transaction,
                cancellationToken: cancellationToken))).AsList();
            if (items.Count == 0)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.InvalidState);
            }

            var productIds = items.Select(item => item.ProductId).ToArray();
            if (!await InventoryProductsAreEligibleAsync(
                    connection,
                    transaction,
                    null,
                    productIds,
                    cancellationToken))
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.ProductNotConfigured);
            }

            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO catalog.branch_products
                    (branch_id, product_id, selling_price, cost_price, is_available_for_sale, created_by, updated_by)
                SELECT @BranchId, p.id, p.default_selling_price, p.default_cost_price, FALSE, @ActorId, @ActorId
                FROM catalog.products p
                WHERE p.id = ANY(@ProductIds)
                ORDER BY p.id
                ON CONFLICT (branch_id, product_id) DO NOTHING;
                """,
                new { BranchId = branchId, ProductIds = productIds, ActorId = actorId },
                transaction,
                cancellationToken: cancellationToken));

            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO inventory.branch_inventory
                    (branch_id, product_id, quantity_on_hand, quantity_reserved, reorder_level)
                SELECT @BranchId, p.id, 0, 0, 0
                FROM catalog.products p
                JOIN catalog.branch_products bp ON bp.product_id = p.id AND bp.branch_id = @BranchId
                WHERE p.id = ANY(@ProductIds) AND p.track_inventory
                ON CONFLICT (branch_id, product_id) DO NOTHING;
                """,
                new { BranchId = branchId, ProductIds = productIds },
                transaction,
                cancellationToken: cancellationToken));

            var balances = (await connection.QueryAsync<LockedInventoryBalance>(new CommandDefinition("""
                SELECT
                    product_id AS ProductId,
                    quantity_on_hand AS QuantityOnHand,
                    quantity_reserved AS QuantityReserved
                FROM inventory.branch_inventory
                WHERE branch_id = @BranchId AND product_id = ANY(@ProductIds)
                ORDER BY product_id
                FOR UPDATE;
                """,
                new { BranchId = branchId, ProductIds = productIds },
                transaction,
                cancellationToken: cancellationToken))).ToDictionary(balance => balance.ProductId);
            if (balances.Count != items.Count)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.ProductNotConfigured);
            }

            foreach (var item in items)
            {
                var before = balances[item.ProductId].QuantityOnHand;
                var after = before + item.Quantity;
                if (after > 999_999_999.999m)
                {
                    transaction.Rollback();
                    return new(InventoryOperationStatus.QuantityLimitExceeded);
                }

                var updated = await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE inventory.branch_inventory
                    SET quantity_on_hand = @After, updated_at = now(), updated_by = @ActorId
                    WHERE branch_id = @BranchId AND product_id = @ProductId;
                    """,
                    new
                    {
                        BranchId = branchId,
                        item.ProductId,
                        After = after,
                        ActorId = actorId
                    },
                    transaction,
                    cancellationToken: cancellationToken));
                if (updated != 1)
                {
                    throw new InvalidOperationException("The locked inventory row was not updated while posting the receipt.");
                }

                await connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO inventory.stock_movements
                        (branch_id, product_id, movement_type, quantity, quantity_before, quantity_after,
                         reference_type, reference_id, notes, created_by)
                    VALUES
                        (@BranchId, @ProductId, 'GOODS_RECEIPT', @Quantity, @Before, @After,
                         'GOODS_RECEIPT', @ReceiptId, 'Goods receipt posted', @ActorId);
                    """,
                    new
                    {
                        BranchId = branchId,
                        item.ProductId,
                        item.Quantity,
                        Before = before,
                        After = after,
                        ReceiptId = receiptId,
                        ActorId = actorId
                    },
                    transaction,
                    cancellationToken: cancellationToken));
            }

            var receiptUpdated = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE inventory.goods_receipts
                SET status = 'POSTED',
                    received_at = now(),
                    received_by = @ActorId,
                    posted_at = now(),
                    posted_by = @ActorId,
                    updated_at = now(),
                    updated_by = @ActorId
                WHERE id = @ReceiptId AND branch_id = @BranchId AND status = 'DRAFT';
                """,
                new { ReceiptId = receiptId, BranchId = branchId, ActorId = actorId },
                transaction,
                cancellationToken: cancellationToken));
            if (receiptUpdated != 1)
            {
                throw new InvalidOperationException("The locked goods receipt was not updated while posting.");
            }

            transaction.Commit();
            return new(InventoryOperationStatus.Succeeded, receiptId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<InventoryOperationResult> CancelReceiptAsync(
        Guid branchId,
        Guid receiptId,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var status = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
                SELECT status
                FROM inventory.goods_receipts
                WHERE id = @ReceiptId AND branch_id = @BranchId
                FOR UPDATE;
                """,
                new { ReceiptId = receiptId, BranchId = branchId },
                transaction,
                cancellationToken: cancellationToken));
            if (status is null)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.NotFound);
            }

            if (status != "DRAFT")
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.InvalidState);
            }

            var receiptUpdated = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE inventory.goods_receipts
                SET status = 'CANCELLED',
                    cancelled_at = now(),
                    cancelled_by = @ActorId,
                    updated_at = now(),
                    updated_by = @ActorId
                WHERE id = @ReceiptId AND branch_id = @BranchId AND status = 'DRAFT';
                """,
                new { ReceiptId = receiptId, BranchId = branchId, ActorId = actorId },
                transaction,
                cancellationToken: cancellationToken));
            if (receiptUpdated != 1)
            {
                throw new InvalidOperationException("The locked goods receipt draft was not cancelled.");
            }

            transaction.Commit();
            return new(InventoryOperationStatus.Succeeded, receiptId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<InventoryOperationResult> AdjustStockAsync(
        Guid branchId,
        StockAdjustmentRequest request,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            if (!await InventoryProductsAreEligibleAsync(
                    connection,
                    transaction,
                    branchId,
                    [request.ProductId],
                    cancellationToken))
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.ProductNotConfigured);
            }

            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO inventory.branch_inventory
                    (branch_id, product_id, quantity_on_hand, quantity_reserved, reorder_level)
                SELECT @BranchId, p.id, 0, 0, 0
                FROM catalog.products p
                JOIN catalog.branch_products bp ON bp.product_id = p.id AND bp.branch_id = @BranchId
                WHERE p.id = @ProductId AND p.track_inventory
                ON CONFLICT (branch_id, product_id) DO NOTHING;
                """,
                new { BranchId = branchId, request.ProductId },
                transaction,
                cancellationToken: cancellationToken));

            var balance = await connection.QuerySingleOrDefaultAsync<LockedInventoryBalance>(new CommandDefinition("""
                SELECT
                    product_id AS ProductId,
                    quantity_on_hand AS QuantityOnHand,
                    quantity_reserved AS QuantityReserved
                FROM inventory.branch_inventory
                WHERE branch_id = @BranchId AND product_id = @ProductId
                FOR UPDATE;
                """,
                new { BranchId = branchId, request.ProductId },
                transaction,
                cancellationToken: cancellationToken));
            if (balance is null)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.ProductNotConfigured);
            }

            var delta = request.MovementType == "ADJUSTMENT_IN" ? request.Quantity : -request.Quantity;
            var after = balance.QuantityOnHand + delta;
            if (after < balance.QuantityReserved)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.InsufficientStock);
            }

            if (after > 999_999_999.999m)
            {
                transaction.Rollback();
                return new(InventoryOperationStatus.QuantityLimitExceeded);
            }

            var updated = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE inventory.branch_inventory
                SET quantity_on_hand = @After, updated_at = now(), updated_by = @ActorId
                WHERE branch_id = @BranchId AND product_id = @ProductId;
                """,
                new
                {
                    BranchId = branchId,
                    request.ProductId,
                    After = after,
                    ActorId = actorId
                },
                transaction,
                cancellationToken: cancellationToken));
            if (updated != 1)
            {
                throw new InvalidOperationException("The locked inventory row was not updated while applying the adjustment.");
            }

            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO inventory.stock_movements
                    (branch_id, product_id, movement_type, quantity, quantity_before, quantity_after,
                     reference_type, notes, created_by)
                VALUES
                    (@BranchId, @ProductId, @MovementType, @Delta, @Before, @After,
                     'STOCK_ADJUSTMENT', @Notes, @ActorId);
                """,
                new
                {
                    BranchId = branchId,
                    request.ProductId,
                    request.MovementType,
                    Delta = delta,
                    Before = balance.QuantityOnHand,
                    After = after,
                    request.Notes,
                    ActorId = actorId
                },
                transaction,
                cancellationToken: cancellationToken));
            transaction.Commit();
            return new(InventoryOperationStatus.Succeeded, request.ProductId);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<InventoryOperationResult> SetReorderLevelAsync(
        Guid branchId,
        Guid productId,
        decimal reorderLevel,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO inventory.branch_inventory
                (branch_id, product_id, quantity_on_hand, quantity_reserved, reorder_level, updated_by)
            SELECT @BranchId, p.id, 0, 0, @ReorderLevel, @ActorId
            FROM catalog.products p
            JOIN catalog.branch_products bp ON bp.product_id = p.id AND bp.branch_id = @BranchId
            JOIN catalog.product_categories c ON c.id = p.category_id
            WHERE p.id = @ProductId
              AND p.track_inventory
              AND p.is_active
              AND p.deleted_at IS NULL
              AND c.is_active
              AND c.deleted_at IS NULL
            ON CONFLICT (branch_id, product_id) DO UPDATE
            SET reorder_level = EXCLUDED.reorder_level,
                updated_at = now(),
                updated_by = EXCLUDED.updated_by;
            """,
            new { BranchId = branchId, ProductId = productId, ReorderLevel = reorderLevel, ActorId = actorId },
            cancellationToken: cancellationToken));
        return new(affected == 1
            ? InventoryOperationStatus.Succeeded
            : InventoryOperationStatus.ProductNotConfigured,
            productId);
    }

    private static async Task<bool> InventoryProductsAreEligibleAsync(
        System.Data.IDbConnection connection,
        IDbTransaction transaction,
        Guid? configuredBranchId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
    {
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(DISTINCT p.id)
            FROM catalog.products p
            JOIN catalog.product_categories c ON c.id = p.category_id
            WHERE p.id = ANY(@ProductIds)
              AND (@ConfiguredBranchId::uuid IS NULL OR EXISTS (
                  SELECT 1 FROM catalog.branch_products bp
                  WHERE bp.product_id = p.id AND bp.branch_id = @ConfiguredBranchId))
              AND p.track_inventory
              AND p.is_active
              AND p.deleted_at IS NULL
              AND c.is_active
              AND c.deleted_at IS NULL;
            """,
            new { ConfiguredBranchId = configuredBranchId, ProductIds = productIds.ToArray() },
            transaction,
            cancellationToken: cancellationToken));
        return count == productIds.Distinct().Count();
    }

    private static async Task InsertReceiptItemsAsync(
        System.Data.IDbConnection connection,
        IDbTransaction transaction,
        Guid receiptId,
        IReadOnlyCollection<GoodsReceiptItemRequest> items,
        CancellationToken cancellationToken)
    {
        foreach (var item in items.OrderBy(item => item.ProductId))
        {
            var lineTotal = decimal.Round(item.Quantity * item.UnitCost, 2, MidpointRounding.AwayFromZero);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO inventory.goods_receipt_items
                    (goods_receipt_id, product_id, quantity, unit_cost, line_total)
                VALUES
                    (@ReceiptId, @ProductId, @Quantity, @UnitCost, @LineTotal);
                """,
                new
                {
                    ReceiptId = receiptId,
                    item.ProductId,
                    item.Quantity,
                    item.UnitCost,
                    LineTotal = lineTotal
                },
                transaction,
                cancellationToken: cancellationToken));
        }
    }

    private static decimal CalculateTotal(IReadOnlyCollection<GoodsReceiptItemRequest> items) =>
        decimal.Round(
            items.Sum(item => decimal.Round(item.Quantity * item.UnitCost, 2, MidpointRounding.AwayFromZero)),
            2,
            MidpointRounding.AwayFromZero);

    private sealed record ReceiptPostingItem(Guid ProductId, decimal Quantity);

    private sealed record LockedInventoryBalance(
        Guid ProductId,
        decimal QuantityOnHand,
        decimal QuantityReserved);
}
