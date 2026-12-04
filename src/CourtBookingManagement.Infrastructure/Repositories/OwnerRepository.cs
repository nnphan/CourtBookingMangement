using System.Data;
using System.Text;
using CourtBookingManagement.Application.Abstractions.Data;
using CourtBookingManagement.Application.Matching.Models;
using CourtBookingManagement.Application.Owners.Models;
using CourtBookingManagement.Application.Owners.Repositories;
using Dapper;
using Npgsql;

namespace CourtBookingManagement.Infrastructure.Repositories;

public sealed class OwnerRepository(ISqlConnectionFactory sqlConnectionFactory) : IOwnerRepository
{
    private const string SelectColumns = """
        o.id AS Id,
        o.user_id AS UserId,
        u.full_name AS FullName,
        u.email AS Email,
        u.phone_number AS PhoneNumber,
        o.business_name AS BusinessName,
        o.tax_id AS TaxId,
        o.is_active AS IsActive,
        o.created_at AS CreatedAt,
        o.updated_at AS UpdatedAt
        """;

    public async Task<PagedResult<OwnerResponse>> SearchAsync(
        OwnerSearchRequest request,
        CancellationToken cancellationToken)
    {
        using var connection = sqlConnectionFactory.CreateConnection();

        var where = new StringBuilder("""
            WHERE u.deleted_at IS NULL AND (o.id IS NOT NULL OR (
                @IncludeUnlinked AND NOT EXISTS (
                    SELECT 1 FROM core.owners previous_owner WHERE previous_owner.user_id = u.id
                ) AND EXISTS (
                    SELECT 1 FROM auth.user_roles assignment
                    JOIN auth.roles role ON role.id = assignment.role_id
                    WHERE assignment.user_id = u.id AND role.code = 'BRANCH_OWNER'
                      AND role.is_active AND role.deleted_at IS NULL
                )
            ))
            """);
        var parameters = new DynamicParameters();
        parameters.Add("IncludeUnlinked", request.IncludeUnlinked);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            where.Append(" AND (o.business_name ILIKE @Keyword ESCAPE '\\' OR o.tax_id ILIKE @Keyword ESCAPE '\\'"
                + " OR u.email ILIKE @Keyword ESCAPE '\\' OR u.full_name ILIKE @Keyword ESCAPE '\\'"
                + " OR u.phone_number ILIKE @Keyword ESCAPE '\\')");
            parameters.Add("Keyword", $"%{EscapeLike(request.Keyword)}%");
        }

        if (request.IsActive.HasValue)
        {
            where.Append(" AND COALESCE(o.is_active, u.is_active) = @IsActive");
            parameters.Add("IsActive", request.IsActive.Value);
        }

        var orderBy = request.SortBy switch
        {
            "oldest" => "ORDER BY CreatedAt ASC, UserId ASC",
            "name_asc" => "ORDER BY BusinessName ASC, UserId ASC",
            "name_desc" => "ORDER BY BusinessName DESC, UserId DESC",
            _ => "ORDER BY CreatedAt DESC, UserId DESC"
        };

        const string from = "FROM auth.users u LEFT JOIN core.owners o ON o.user_id = u.id AND o.deleted_at IS NULL";
        const string listColumns = """
            o.id AS Id, u.id AS UserId, u.full_name AS FullName, u.email AS Email, u.phone_number AS PhoneNumber,
            COALESCE(o.business_name, '') AS BusinessName, o.tax_id AS TaxId,
            COALESCE(o.is_active, u.is_active) AS IsActive, COALESCE(o.created_at, u.created_at) AS CreatedAt,
            COALESCE(o.updated_at, u.updated_at) AS UpdatedAt
            """;

        var totalCount = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT COUNT(*) {from} {where};", parameters, cancellationToken: cancellationToken));

        parameters.Add("PageSize", request.PageSize);
        parameters.Add("Offset", ((long)request.PageNumber - 1) * request.PageSize);

        var items = (await connection.QueryAsync<OwnerResponse>(new CommandDefinition(
            $"SELECT {listColumns} {from} {where} {orderBy} LIMIT @PageSize OFFSET @Offset;",
            parameters,
            cancellationToken: cancellationToken))).AsList();

        return PagedResult<OwnerResponse>.Create(items, request.PageNumber, request.PageSize, totalCount);
    }

    public async Task<OwnerResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {SelectColumns}
            FROM core.owners o
            JOIN auth.users u ON u.id = o.user_id
            WHERE o.id = @Id AND o.deleted_at IS NULL;
            """;

        using var connection = sqlConnectionFactory.CreateConnection();
        return await connection.QuerySingleOrDefaultAsync<OwnerResponse>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<(OwnerWriteStatus Status, Guid Id)> CreateAsync(
        CreateOwnerRequest request,
        Guid? actorId,
        CancellationToken cancellationToken,
        NewOwnerAccount? account = null)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        EnsureOpen(connection);
        using var transaction = connection.BeginTransaction();

        if (account is null)
        {
            // Locking the user row serializes concurrent creates for the same user.
            var userExists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                """
                SELECT EXISTS (
                    SELECT 1 FROM auth.users WHERE id = @UserId AND deleted_at IS NULL AND is_active = TRUE FOR UPDATE);
                """,
                new { request.UserId },
                transaction,
                cancellationToken: cancellationToken));
            if (!userExists)
            {
                return (OwnerWriteStatus.UserNotFound, Guid.Empty);
            }

            var userHasOwner = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM core.owners WHERE user_id = @UserId AND deleted_at IS NULL);",
                new { request.UserId },
                transaction,
                cancellationToken: cancellationToken));
            if (userHasOwner)
            {
                return (OwnerWriteStatus.UserAlreadyOwner, Guid.Empty);
            }
        }

        if (account is not null && await PhoneTakenAsync(connection, transaction, account.PhoneNumber, null, cancellationToken))
            return (OwnerWriteStatus.PhoneTaken, Guid.Empty);

        if (request.TaxId is not null && await TaxIdExistsAsync(connection, transaction, request.TaxId, null, cancellationToken))
        {
            return (OwnerWriteStatus.TaxIdTaken, Guid.Empty);
        }

        try
        {
            var userId = request.UserId;
            if (account is not null)
            {
                var roleId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                    SELECT id FROM auth.roles
                    WHERE code = 'BRANCH_OWNER' AND is_active AND deleted_at IS NULL;
                    """, transaction: transaction, cancellationToken: cancellationToken));
                if (roleId is null) return (OwnerWriteStatus.OwnerRoleUnavailable, Guid.Empty);

                userId = Guid.NewGuid();
                await connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO auth.users
                        (id, email, full_name, phone_number, password_hash, is_active, is_email_verified,
                         created_at, created_by, updated_at, updated_by)
                    VALUES
                        (@UserId, @Email, @FullName, @PhoneNumber, @PasswordHash, TRUE, FALSE,
                         now(), @ActorId, now(), @ActorId);
                    INSERT INTO auth.user_roles (user_id, role_id, assigned_at, assigned_by)
                    VALUES (@UserId, @RoleId, now(), @ActorId);
                    """, new { UserId = userId, account.Email, account.FullName, account.PhoneNumber,
                        account.PasswordHash, RoleId = roleId.Value, ActorId = actorId },
                    transaction, cancellationToken: cancellationToken));
            }

            var id = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                """
                INSERT INTO core.owners
                    (user_id, business_name, tax_id, is_active, created_at, created_by, updated_at, updated_by)
                VALUES
                    (@UserId, @BusinessName, @TaxId, @IsActive, NOW(), @ActorId, NOW(), @ActorId)
                RETURNING id;
                """,
                new { UserId = userId, request.BusinessName, request.TaxId, request.IsActive, ActorId = actorId },
                transaction,
                cancellationToken: cancellationToken));

            transaction.Commit();
            return (OwnerWriteStatus.Success, id);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            var status = exception.ConstraintName switch
            {
                "ux_users_email" or "ux_users_normalized_email" => OwnerWriteStatus.EmailTaken,
                "ux_users_active_phone_number" => OwnerWriteStatus.PhoneTaken,
                var name when name?.Contains("tax", StringComparison.OrdinalIgnoreCase) == true => OwnerWriteStatus.TaxIdTaken,
                _ => OwnerWriteStatus.UserAlreadyOwner
            };
            return (status, Guid.Empty);
        }
    }

    public async Task<OwnerWriteStatus> UpdateAsync(
        Guid id,
        UpdateOwnerRequest request,
        Guid? actorId,
        CancellationToken cancellationToken,
        string? passwordHash = null)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        EnsureOpen(connection);
        using var transaction = connection.BeginTransaction();

        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.owners WHERE id = @Id AND deleted_at IS NULL FOR UPDATE);",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken));
        if (!exists)
        {
            return OwnerWriteStatus.NotFound;
        }

        if (!string.IsNullOrWhiteSpace(request.PhoneNumber)
            && await PhoneTakenAsync(connection, transaction, request.PhoneNumber, id, cancellationToken))
            return OwnerWriteStatus.PhoneTaken;

        if (request.TaxId is not null && await TaxIdExistsAsync(connection, transaction, request.TaxId, id, cancellationToken))
        {
            return OwnerWriteStatus.TaxIdTaken;
        }

        if (!request.IsActive && await HasActiveBranchesAsync(connection, transaction, id, cancellationToken))
        {
            return OwnerWriteStatus.HasActiveBranches;
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE core.owners
                SET business_name = @BusinessName,
                    tax_id = @TaxId,
                    is_active = @IsActive,
                    updated_at = NOW(),
                    updated_by = @ActorId
                WHERE id = @Id AND deleted_at IS NULL;

                UPDATE auth.users u
                SET full_name = COALESCE(@FullName, u.full_name),
                    email = COALESCE(@Email, u.email),
                    phone_number = CASE WHEN @PhoneNumber::text IS NULL THEN u.phone_number ELSE NULLIF(@PhoneNumber, '') END,
                    is_email_verified = u.is_email_verified AND (@Email IS NULL OR LOWER(u.email) = @Email),
                    password_hash = COALESCE(@PasswordHash, u.password_hash),
                    updated_at = NOW(), updated_by = @ActorId
                FROM core.owners o
                WHERE o.id = @Id AND u.id = o.user_id
                  AND (@FullName::text IS NOT NULL OR @Email::text IS NOT NULL
                       OR @PhoneNumber::text IS NOT NULL OR @PasswordHash::text IS NOT NULL);

                UPDATE auth.refresh_tokens t SET revoked_at = NOW()
                FROM core.owners o
                WHERE o.id = @Id AND t.user_id = o.user_id AND t.revoked_at IS NULL
                  AND @PasswordHash::text IS NOT NULL;
                """,
                new { Id = id, request.BusinessName, request.TaxId, request.IsActive, ActorId = actorId,
                    request.FullName, request.Email, request.PhoneNumber, PasswordHash = passwordHash },
                transaction,
                cancellationToken: cancellationToken));

            transaction.Commit();
            return OwnerWriteStatus.Success;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return exception.ConstraintName switch
            {
                "ux_users_email" or "ux_users_normalized_email" => OwnerWriteStatus.EmailTaken,
                "ux_users_active_phone_number" => OwnerWriteStatus.PhoneTaken,
                _ => OwnerWriteStatus.TaxIdTaken
            };
        }
    }

    public async Task<OwnerWriteStatus> DeleteAsync(Guid id, Guid? actorId, CancellationToken cancellationToken)
    {
        using var connection = sqlConnectionFactory.CreateConnection();
        EnsureOpen(connection);
        using var transaction = connection.BeginTransaction();

        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.owners WHERE id = @Id AND deleted_at IS NULL FOR UPDATE);",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken));
        if (!exists)
        {
            return OwnerWriteStatus.NotFound;
        }

        if (await HasActiveBranchesAsync(connection, transaction, id, cancellationToken))
        {
            return OwnerWriteStatus.HasActiveBranches;
        }

        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE core.owners
            SET deleted_at = NOW(),
                deleted_by = @ActorId,
                is_active = FALSE,
                updated_at = NOW(),
                updated_by = @ActorId
            WHERE id = @Id AND deleted_at IS NULL;
            """,
            new { Id = id, ActorId = actorId },
            transaction,
            cancellationToken: cancellationToken));

        transaction.Commit();
        return OwnerWriteStatus.Success;
    }

    private static Task<bool> TaxIdExistsAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        string taxId,
        Guid? excludeOwnerId,
        CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT EXISTS (
                SELECT 1 FROM core.owners
                WHERE deleted_at IS NULL
                  AND lower(tax_id) = lower(@TaxId)
                  AND (@ExcludeId::uuid IS NULL OR id <> @ExcludeId::uuid));
            """,
            new { TaxId = taxId, ExcludeId = excludeOwnerId },
            transaction,
            cancellationToken: cancellationToken));

    private static Task<bool> HasActiveBranchesAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid ownerId,
        CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.branches WHERE owner_id = @OwnerId AND deleted_at IS NULL);",
            new { OwnerId = ownerId },
            transaction,
            cancellationToken: cancellationToken));

    private static void EnsureOpen(IDbConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static async Task<bool> PhoneTakenAsync(
        System.Data.IDbConnection connection, System.Data.IDbTransaction transaction,
        string phone, Guid? ownerId, CancellationToken ct)
    {
        var canonical = phone.Trim().TrimStart('+');
        if (canonical.StartsWith("84", StringComparison.Ordinal)) canonical = "0" + canonical[2..];
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0));",
            new { Key = "customer-phone:" + canonical }, transaction, cancellationToken: ct));
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            WITH self AS (SELECT user_id FROM core.owners WHERE id = @OwnerId),
            phones AS (
                SELECT id AS user_id, phone_number FROM auth.users WHERE deleted_at IS NULL
                UNION ALL
                SELECT user_id, phone_number FROM customer.customers WHERE deleted_at IS NULL
            )
            SELECT EXISTS (
                SELECT 1 FROM phones p
                WHERE NOT EXISTS (SELECT 1 FROM self WHERE self.user_id = p.user_id)
                  AND regexp_replace(ltrim(p.phone_number, '+'), '^84', '0') = @Canonical
            );
            """, new { OwnerId = ownerId, Canonical = canonical }, transaction, cancellationToken: ct));
    }
}
