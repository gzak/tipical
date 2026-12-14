using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Tipical.Core.DTOs;
using Tipical.Core.Repositories;
using Tipical.Core.Models;
using Tipical.Core.Services;
using Tipical.Infrastructure.Data;

namespace Tipical.Infrastructure.Services;

public class TippingService(
    ITippingVoteRepository tippingVoteRepository,
    IBusinessRepository businessRepository,
    IGooglePlacesService googlePlacesService,
    ApplicationDbContext context) : ITippingService
{
    public async Task<TippingVoteResponse?> SubmitReportAsync(string googlePlaceId, string userId, TippingPolicy policy)
    {
        var business = await businessRepository.GetByGooglePlaceIdAsync(googlePlaceId);
        if (business is not null)
            return MapReport(googlePlaceId, await tippingVoteRepository.UpsertAsync(business.Id, userId, policy));

        // Look up the new business's location before opening the transaction to avoid holding it across a network call.
        Point location;
        try { location = (await googlePlacesService.GetPlaceLocationAsync(googlePlaceId)).Location.ToPoint(); }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument) { return null; }

        await using var tx = await context.Database.BeginTransactionAsync();
        business = await businessRepository.GetOrCreateAsync(googlePlaceId, location);
        var report = await tippingVoteRepository.UpsertAsync(business.Id, userId, policy);
        await tx.CommitAsync();
        return MapReport(googlePlaceId, report);
    }

    public async Task<TippingVotesAggregateResponse> GetReportsAggregateAsync(string googlePlaceId)
    {
        var business = await businessRepository.GetByGooglePlaceIdAsync(googlePlaceId);

        var reportCounts = business?.TippingVotes
            .GroupBy(v => v.TippingPolicy)
            .ToDictionary(g => g.Key, g => g.Count())
            ?? new Dictionary<TippingPolicy, int>();

        TippingPolicy? winningPolicy = null;
        int? winningPolicyVoteCount = null;
        var totalReports = reportCounts.Sum(kvp => kvp.Value);

        if (reportCounts.Count != 0)
        {
            var winner = reportCounts.OrderByDescending(kvp => kvp.Value).First();
            winningPolicy = winner.Key;
            winningPolicyVoteCount = winner.Value;
        }

        return new TippingVotesAggregateResponse
        {
            GooglePlaceId = googlePlaceId,
            WinningPolicy = winningPolicy,
            WinningPolicyVoteCount = winningPolicyVoteCount,
            VotesByPolicy = reportCounts,
            TotalVotes = totalReports
        };
    }

    public async Task<TippingVoteResponse?> GetUserReportAsync(string googlePlaceId, string userId)
    {
        var business = await businessRepository.GetByGooglePlaceIdAsync(googlePlaceId);
        if (business == null) return null;

        var report = business.TippingVotes.FirstOrDefault(v => v.UserId == userId);
        if (report == null) return null;

        return MapReport(googlePlaceId, report);
    }

    private static TippingVoteResponse MapReport(string googlePlaceId, TippingVote report) =>
        new()
        {
            Id = report.Id,
            GooglePlaceId = googlePlaceId,
            TippingPolicy = report.TippingPolicy,
            CreatedAt = report.CreatedAt,
            UpdatedAt = report.UpdatedAt
        };
}
