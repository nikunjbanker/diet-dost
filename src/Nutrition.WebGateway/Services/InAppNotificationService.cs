/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nutrition.Application.Common;
using Nutrition.Application.Common.Interfaces;
using Nutrition.Domain.Model.Security;
using Nutrition.Infrastructure.Persistence;
using Nutrition.WebGateway.Hubs;

namespace Nutrition.WebGateway.Services;

/// <summary>
/// Production implementation of IInAppNotificationService.
/// Persists notifications via IRepository and broadcasts real-time events via SignalR.
/// Decoupled from EF Core via IRepository and IUnitOfWork abstractions (Clean Architecture & DIP).
/// </summary>
public class InAppNotificationService : IInAppNotificationService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IHubContext<NotificationHub> _hubContext;
    private readonly ILogger<InAppNotificationService> _logger;

    public InAppNotificationService(
        IServiceProvider serviceProvider,
        IHubContext<NotificationHub> hubContext,
        ILogger<InAppNotificationService> logger)
    {
        _serviceProvider = serviceProvider;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task NotifySuperAdminNewRegistrationAsync(
        string userId,
        string name,
        string email,
        string mobile,
        DateTime createdAtUtc,
        CancellationToken ct = default)
    {
        using var scope = _serviceProvider.CreateScope();
        var repo = scope.ServiceProvider.GetService<IRepository<AppNotification>>();
        var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

        var notification = new AppNotification
        {
            Id = Guid.NewGuid().ToString("N"),
            RecipientRole = "SuperAdmin",
            Title = "New Alpha User Registration",
            Message = $"Applicant {name} ({email}, {mobile}) created an account awaiting approval.",
            Type = "NewRegistration",
            MetadataJson = JsonSerializer.Serialize(new
            {
                userId,
                name,
                email,
                mobile,
                createdAtUtc
            }),
            IsRead = false,
            CreatedAtUtc = createdAtUtc
        };

        if (repo != null && uow != null)
        {
            await repo.AddAsync(notification, ct);
            await uow.SaveChangesAsync(ct);
        }
        else
        {
            var db = scope.ServiceProvider.GetService<DietTrackerDbContext>();
            if (db != null)
            {
                await db.Notifications.AddAsync(notification, ct);
                await db.SaveChangesAsync(ct);
            }
        }

        _logger.LogInformation("[NOTIFICATIONS] Persisted NewRegistration notification {NotificationId} for applicant {Email}", notification.Id, email);

        // Push real-time SignalR alert to connected SuperAdmins
        try
        {
            await _hubContext.Clients.Group("SuperAdmins").SendAsync("NewRegistration", new
            {
                id = notification.Id,
                title = notification.Title,
                message = notification.Message,
                userId,
                name,
                email,
                mobile,
                createdAtUtc = notification.CreatedAtUtc
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[NOTIFICATIONS] SignalR broadcast to SuperAdmins failed for applicant {Email}", email);
        }
    }

    public Task NotifyUserAccountActivatedAsync(
        string userId,
        string email,
        CancellationToken ct = default)
        => NotifyUserAccountActivatedAsync(userId, email, registrationTicket: null, ct);

    public async Task NotifyUserAccountActivatedAsync(
        string userId,
        string email,
        string? registrationTicket,
        CancellationToken ct = default)
    {
        using var scope = _serviceProvider.CreateScope();
        var repo = scope.ServiceProvider.GetService<IRepository<AppNotification>>();
        var uow = scope.ServiceProvider.GetService<IUnitOfWork>();

        var notification = new AppNotification
        {
            Id = Guid.NewGuid().ToString("N"),
            RecipientUserId = userId,
            Title = "Diet-Dost Account Activated",
            Message = $"Your Diet-Dost account ({email}) has been activated by the application owner. You can now log in.",
            Type = "AccountActivated",
            MetadataJson = JsonSerializer.Serialize(new
            {
                userId,
                email,
                activatedAtUtc = DateTime.UtcNow
            }),
            IsRead = false,
            CreatedAtUtc = DateTime.UtcNow
        };

        if (repo != null && uow != null)
        {
            await repo.AddAsync(notification, ct);
            await uow.SaveChangesAsync(ct);
        }
        else
        {
            var db = scope.ServiceProvider.GetService<DietTrackerDbContext>();
            if (db != null)
            {
                await db.Notifications.AddAsync(notification, ct);
                await db.SaveChangesAsync(ct);
            }
        }

        _logger.LogInformation("[NOTIFICATIONS] Persisted AccountActivated notification {NotificationId} for user {Email}", notification.Id, email);

        // Push real-time SignalR event strictly to the applicant's single-use ticket group (unauthenticated pending screen)
        // and the authenticated user identifier (never Clients.All, preventing cross-user email/userId leakage).
        try
        {
            var payload = new
            {
                userId,
                email,
                message = "Your Diet-Dost account has been approved and activated! You can now log in."
            };

            if (!string.IsNullOrWhiteSpace(registrationTicket))
            {
                await _hubContext.Clients.Group($"applicant_{registrationTicket}").SendAsync("AccountApproved", payload, ct);
            }

            await _hubContext.Clients.User(userId).SendAsync("AccountApproved", payload, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[NOTIFICATIONS] SignalR push for AccountApproved failed for user {Email}", email);
        }
    }
}

