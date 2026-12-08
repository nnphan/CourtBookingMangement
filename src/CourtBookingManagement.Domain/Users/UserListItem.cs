namespace CourtBookingManagement.Domain.Users;

public sealed record UserListItem(
    Guid Id,
    string? FullName,
    string Email,
    string? PhoneNumber,
    bool IsActive,
    IReadOnlyList<UserListRole> Roles,
    IReadOnlyList<UserListRole> BranchRoles);

public sealed record UserListPage(
    IReadOnlyList<UserListItem> Items,
    long TotalCount);

public sealed record UserListRole(
    Guid Id,
    string Code,
    string Name);
