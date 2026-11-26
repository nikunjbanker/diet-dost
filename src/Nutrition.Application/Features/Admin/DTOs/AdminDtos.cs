/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using System.ComponentModel.DataAnnotations;
using Nutrition.Domain.Model.Identity;

namespace Nutrition.Application.Features.Admin.DTOs;

public record AdminUserSummaryDto(
    string Id,
    string Email,
    string MobileNumber,
    UserRole Role,
    UserTier Tier,
    bool IsEmailVerified,
    bool IsMobileVerified,
    bool IsActive,
    DateTime? TermsAcceptedAtUtc,
    string? TermsVersionAccepted,
    DateTime? HealthConsentAcceptedAtUtc,
    string? HealthConsentVersionAccepted,
    string? ConsentIpAddress,
    DateTime CreatedAtUtc,
    DateTime? LastLoginAtUtc,
    int TodayAiDetectionsCount,
    bool IsOnboarded = false,
    bool CanSetOnboarding = false
);

public sealed record TierFeatureConfigurationDto(
    string Id,
    UserTier Tier,
    int DailyAiDetectionLimit,
    bool AllowPhotoCompare,
    bool AllowDataExport,
    int AnalyticsHistoryDays,
    string Description,
    DateTime UpdatedAtUtc,
    string? UpdatedByUserId,
    int PhotoRetentionDays = 90
);

public sealed record AiUsageLogDto(
    string Id,
    string UserId,
    AiOperationType OperationType,
    string ModelId,
    int EstimatedTokensUsed,
    double LatencyMs,
    bool IsSuccess,
    string? ErrorReason,
    DateTime TimestampUtc
);

public static class AdminDtoMapper
{
    public static TierFeatureConfigurationDto ToDto(this TierFeatureConfiguration entity) => new(
        entity.Id,
        entity.Tier,
        entity.DailyAiDetectionLimit,
        entity.AllowPhotoCompare,
        entity.AllowDataExport,
        entity.AnalyticsHistoryDays,
        entity.Description,
        entity.UpdatedAtUtc,
        entity.UpdatedByUserId,
        entity.PhotoRetentionDays
    );

    public static AiUsageLogDto ToDto(this AiUsageLog entity) => new(
        entity.Id,
        entity.UserId,
        entity.OperationType,
        entity.ModelId,
        entity.EstimatedTokensUsed,
        entity.LatencyMs,
        entity.IsSuccess,
        entity.ErrorReason,
        entity.TimestampUtc
    );
}
