/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using Microsoft.Extensions.Logging;
using Nutrition.Application.Common;
using Nutrition.Application.Common.CQRS;
using Nutrition.Application.Common.Models;
using Nutrition.Application.Features.Admin.DTOs;
using Nutrition.Application.Services;
using Nutrition.Domain.Model.Identity;

namespace Nutrition.Application.Features.Admin.Commands.TierConfiguration;

public record GetTierConfigsQuery : IQuery<Result<List<TierFeatureConfigurationDto>>>;

public class GetTierConfigsQueryHandler : IQueryHandler<GetTierConfigsQuery, Result<List<TierFeatureConfigurationDto>>>
{
    private readonly ITierConfigurationService _tierConfigService;

    public GetTierConfigsQueryHandler(ITierConfigurationService tierConfigService)
    {
        _tierConfigService = tierConfigService;
    }

    public async Task<Result<List<TierFeatureConfigurationDto>>> HandleAsync(GetTierConfigsQuery request, CancellationToken ct = default)
    {
        var configs = await _tierConfigService.GetAllConfigurationsAsync(ct);
        return Result<List<TierFeatureConfigurationDto>>.Success(configs.Select(c => c.ToDto()).ToList());
    }
}

public record UpdateTierConfigCommand(
    UserTier Tier,
    int DailyAiDetectionLimit,
    bool AllowPhotoCompare,
    bool AllowDataExport,
    int AnalyticsHistoryDays,
    string Description,
    string? AdminUserId,
    string? CurrentUserRole = null,
    int? PhotoRetentionDays = null
) : ICommand<Result<UpdateTierConfigResultDto>>;

public record UpdateTierConfigResultDto(
    string Message,
    TierFeatureConfigurationDto Configuration
);

public class UpdateTierConfigCommandHandler : ICommandHandler<UpdateTierConfigCommand, Result<UpdateTierConfigResultDto>>
{
    private readonly ITierConfigurationService _tierConfigService;
    private readonly ILogger<UpdateTierConfigCommandHandler> _logger;

    public UpdateTierConfigCommandHandler(
        ITierConfigurationService tierConfigService,
        ILogger<UpdateTierConfigCommandHandler> logger)
    {
        _tierConfigService = tierConfigService;
        _logger = logger;
    }

    public async Task<Result<UpdateTierConfigResultDto>> HandleAsync(UpdateTierConfigCommand request, CancellationToken ct = default)
    {
        if (request.CurrentUserRole != nameof(UserRole.SuperAdmin))
        {
            _logger.LogWarning("Unauthorized tier configuration update attempt by {AdminId} with role {Role} on tier {Tier}",
                request.AdminUserId, request.CurrentUserRole, request.Tier);
            return Result<UpdateTierConfigResultDto>.Forbidden("Only SuperAdmin accounts are authorized to update tier configurations.");
        }

        var config = await _tierConfigService.GetConfigurationAsync(request.Tier, ct);
        config.DailyAiDetectionLimit = request.DailyAiDetectionLimit;
        config.AllowPhotoCompare = request.AllowPhotoCompare;
        config.AllowDataExport = request.AllowDataExport;
        config.AnalyticsHistoryDays = request.AnalyticsHistoryDays;
        if (request.PhotoRetentionDays.HasValue)
        {
            config.PhotoRetentionDays = request.PhotoRetentionDays.Value;
        }
        config.Description = request.Description;
        config.UpdatedByUserId = request.AdminUserId;

        var updated = await _tierConfigService.UpdateConfigurationAsync(config, ct);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("SuperAdmin {AdminId} updated tier config for {Tier}",
                request.AdminUserId, request.Tier);
        }

        return Result<UpdateTierConfigResultDto>.Success(new UpdateTierConfigResultDto(
            $"Tier configuration for {request.Tier} updated successfully.",
            updated.ToDto()
        ));
    }
}

public record GetAiLogsQuery(
    string? UserId,
    int Limit
) : IQuery<Result<List<AiUsageLogDto>>>;

public class GetAiLogsQueryHandler : IQueryHandler<GetAiLogsQuery, Result<List<AiUsageLogDto>>>
{
    private readonly IRepository<AiUsageLog> _aiLogRepo;

    public GetAiLogsQueryHandler(IRepository<AiUsageLog> aiLogRepo)
    {
        _aiLogRepo = aiLogRepo;
    }

    public async Task<Result<List<AiUsageLogDto>>> HandleAsync(GetAiLogsQuery request, CancellationToken ct = default)
    {
        var take = Math.Clamp(request.Limit <= 0 ? 50 : request.Limit, 1, 100);
        var logs = await _aiLogRepo.FindAsync(new QuerySpec<AiUsageLog>(
            Filter: !string.IsNullOrWhiteSpace(request.UserId) ? l => l.UserId == request.UserId : null,
            OrderBy: l => l.TimestampUtc,
            Descending: true,
            Take: take), ct);

        return Result<List<AiUsageLogDto>>.Success(logs.Select(l => l.ToDto()).ToList());
    }
}
