using CourtBookingManagement.Application.Admin.Branches.Interfaces;
using CourtBookingManagement.Api.Common.Responses;
using CourtBookingManagement.Api.Common.Constants;
using CourtBookingManagement.Application.Branches.UpdateBranch;
using CourtBookingManagement.Application.Branches.DTOs;
using CourtBookingManagement.Application.Branches.DTOs.Admin;
using CourtBookingManagement.Application.Branches.DTOs.Requests;
using CourtBookingManagement.Application.Branches.GetBranchDetails;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Application.Branches.DTOs.Responses;
using CourtBookingManagement.Application.Branches.Services;
using CourtBookingManagement.Infrastructure.Auth;
using Microsoft.AspNetCore.Authorization;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace CourtBookingManagement.Api.Controllers;

[ApiController]
[Route("api/branches")]
public sealed class BranchesController(
    ISender sender,
    IBranchService branchService,
    ICurrentUserService currentUserService,
    IAdminBranchService adminBranchService) : ApiControllerBase
{
    [Authorize(Policy = Permissions.BranchCreate)]
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<CreateBranchResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateBranchRequest request,
        CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not Guid userId)
        {
            return Unauthorized();
        }

        var result = await branchService.CreateAsync(request, userId, cancellationToken);
        return CreatedAtAction(
            nameof(GetById),
            new { id = result.Id },
            ApiResponse<CreateBranchResponse>.Create(
                result,
                "Branch created successfully.",
                HttpContext.TraceIdentifier));
    }

    [Authorize(Policy = Permissions.BranchUpdate)]
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<CreateBranchResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] CreateBranchRequest request,
        CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not Guid userId)
        {
            return Unauthorized();
        }

        if (!await adminBranchService.CanAccessBranchAsync(id, cancellationToken)) return NotFound();

        var result = await sender.Send(new UpdateBranchCommand(id, request, userId), cancellationToken);
        return FromResult(result, "Branch updated successfully");
    }

    [Permission(Permissions.BranchView)]
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get([FromQuery] BranchAdminSearchRequest request, CancellationToken ct)
    {
        var result = await branchService.SearchAsync(request, ct);
        return Success(result.Items, "Success", result.Metadata);
    }

    [HttpGet("my-branches")]
    [Permission(Permissions.BranchView)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<BranchLookupResponse>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetMyBranches(CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not Guid userId || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await branchService.GetMyBranchesAsync(userId, cancellationToken);
        return Success(result, "Success");
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<BranchAdminResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetBranchDetailsQuery(id), cancellationToken);
        return FromResult(result, "Success");
    }

    [HttpDelete("{id:guid}")]
    [Permission("branch.delete")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not Guid userId)
        {
            return Unauthorized();
        }

        if (!await adminBranchService.CanAccessBranchAsync(id, cancellationToken)) return NotFound();

        var result = await branchService.DeleteAsync(id, userId, cancellationToken);
        return FromResult(result, "Branch deleted successfully.");
    }
}