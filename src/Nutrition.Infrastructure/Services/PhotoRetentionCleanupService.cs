/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nutrition.Application.Common;
using Nutrition.Application.Common.Interfaces;
using Nutrition.Application.Common.Options;
using Nutrition.Domain.Model.Identity;
using Nutrition.Domain.Model.Meal;
using Nutrition.Domain.Model.Progress;

namespace Nutrition.Infrastructure.Services;

public sealed record PhotoRetentionCleanupReport(int EligibleCandidates, int PurgedFiles, int UsersEvaluated, bool WasDryRun);

/// <summary>
/// Periodic background worker enforcing tier-aware photo retention (default: 90 days + 7-day grace window
/// for tiers below Premium). Operates strictly through IRepository/IUnitOfWork/IPhotoStorageService abstractions,
/// works identically across DocumentDB, Azure SQL, and SQLite, preserves all MealLog nutrition/macro history
/// and ProgressPhoto weight snapshots, and emits zero-PII audit summary logs.
/// </summary>
public sealed class PhotoRetentionCleanupService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IOptions<StorageOptions> _storageOptions;
    private readonly ILogger<PhotoRetentionCleanupService> _logger;

    public PhotoRetentionCleanupService(
        IServiceProvider serviceProvider,
        IOptions<StorageOptions> storageOptions,
        ILogger<PhotoRetentionCleanupService> logger)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _storageOptions.Value.PhotoRetention ?? new PhotoRetentionOptions();
        if (!opts.Enabled)
        {
            _logger.LogInformation("[PHOTO_RETENTION] PhotoRetentionCleanupService is disabled by configuration.");
            return;
        }

        var initialDelay = TimeSpan.FromMinutes(Math.Max(0, opts.InitialDelayMinutes));
        var checkInterval = TimeSpan.FromHours(Math.Max(1, opts.CheckIntervalHours));

        _logger.LogInformation(
            "[PHOTO_RETENTION] Worker scheduled (DryRun={DryRun}, GracePeriodDays={GraceDays}, MaxFilesPerRun={MaxFiles}, IntervalHours={IntervalHours}).",
            opts.DryRun, opts.GracePeriodDays, opts.MaxFilesPerRun, checkInterval.TotalHours);

        if (initialDelay > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(initialDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunCleanupOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "[PHOTO_RETENTION] Error occurred during photo retention cleanup cycle.");
            }

            try
            {
                await Task.Delay(checkInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<PhotoRetentionCleanupReport> RunCleanupOnceAsync(CancellationToken ct = default)
    {
        var opts = _storageOptions.Value.PhotoRetention ?? new PhotoRetentionOptions();
        if (!opts.Enabled)
        {
            return new PhotoRetentionCleanupReport(0, 0, 0, opts.DryRun);
        }

        var graceDays = Math.Max(0, opts.GracePeriodDays);
        var maxFiles = Math.Max(1, opts.MaxFilesPerRun);

        using var scope = _serviceProvider.CreateScope();
        var userRepo = scope.ServiceProvider.GetService<IRepository<ApplicationUser>>();
        var mealRepo = scope.ServiceProvider.GetService<IRepository<MealLog>>();
        var photoRepo = scope.ServiceProvider.GetService<IRepository<ProgressPhoto>>();
        var tierRepo = scope.ServiceProvider.GetService<IRepository<TierFeatureConfiguration>>();
        var unitOfWork = scope.ServiceProvider.GetService<IUnitOfWork>();
        var photoStorage = scope.ServiceProvider.GetService<IPhotoStorageService>();

        if (userRepo is null || mealRepo is null || photoRepo is null || unitOfWork is null || photoStorage is null)
        {
            return new PhotoRetentionCleanupReport(0, 0, 0, opts.DryRun);
        }

        var tierConfigs = tierRepo != null ? await tierRepo.GetAllAsync(ct) : [];
        var retentionByTier = tierConfigs
            .GroupBy(t => t.Tier)
            .ToDictionary(g => g.Key, g => g.First().PhotoRetentionDays);

        var users = await userRepo.GetAllAsync(ct);
        var eligible = 0;
        var purged = 0;
        var usersEvaluated = 0;
        var dbMutated = false;

        foreach (var user in users)
        {
            if (ct.IsCancellationRequested) break;

            // Never expire photos belonging to Admin or SuperAdmin roles or Premium+ tiers
            if (user.Role is UserRole.Admin or UserRole.SuperAdmin || user.Tier is UserTier.Premium or UserTier.SuperAdmin)
            {
                continue;
            }

            var configuredDays = retentionByTier.TryGetValue(user.Tier, out var days) && days != 0
                ? days
                : TierFeatureConfiguration.GetDefaultPhotoRetentionDays(user.Tier);

            if (configuredDays <= 0)
            {
                continue;
            }

            usersEvaluated++;
            var cutoffUtc = DateTime.UtcNow.AddDays(-(configuredDays + graceDays));

            var userMeals = await mealRepo.FindAsync(m => m.UserId == user.Id && m.LoggedAt < cutoffUtc, ct);
            foreach (var meal in userMeals)
            {
                if (purged >= maxFiles && !opts.DryRun) break;
                if (string.IsNullOrWhiteSpace(meal.PhotoUri) || !meal.PhotoUri.Contains("/uploads/users/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                eligible++;
                if (opts.DryRun) continue;

                if (await photoStorage.PurgeExpiredPhotoAsync(user.Id, meal.PhotoUri, ct))
                {
                    meal.PhotoUri = string.Empty;
                    await mealRepo.UpdateAsync(meal, ct);
                    purged++;
                    dbMutated = true;
                }
            }

            var userPhotos = await photoRepo.FindAsync(p => p.UserId == user.Id && p.CapturedAtUtc < cutoffUtc, ct);
            foreach (var photo in userPhotos)
            {
                if (purged >= maxFiles && !opts.DryRun) break;
                if (string.IsNullOrWhiteSpace(photo.PhotoUri) || !photo.PhotoUri.Contains("/uploads/users/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                eligible++;
                if (opts.DryRun) continue;

                if (await photoStorage.PurgeExpiredPhotoAsync(user.Id, photo.PhotoUri, ct))
                {
                    // Preserve ProgressPhoto row and weight snapshot history; only remove physical file reference
                    photo.PhotoUri = string.Empty;
                    await photoRepo.UpdateAsync(photo, ct);
                    purged++;
                    dbMutated = true;
                }
            }

            if (purged >= maxFiles && !opts.DryRun)
            {
                break;
            }
        }

        if (dbMutated && !opts.DryRun)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        _logger.LogInformation(
            "[PHOTO_RETENTION] Cleanup cycle completed (DryRun={DryRun}, UsersEvaluated={UsersEvaluated}, EligibleCandidates={Eligible}, PurgedFiles={Purged}).",
            opts.DryRun, usersEvaluated, eligible, purged);

        return new PhotoRetentionCleanupReport(eligible, purged, usersEvaluated, opts.DryRun);
    }
}
