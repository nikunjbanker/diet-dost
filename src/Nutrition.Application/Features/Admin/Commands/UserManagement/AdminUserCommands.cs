/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Nutrition.Application.Common;
using Nutrition.Application.Common.CQRS;
using Nutrition.Application.Common.Interfaces;
using Nutrition.Application.Common.Models;
using Nutrition.Application.Features.Admin.DTOs;
using Nutrition.Domain.Model.Identity;
using Nutrition.Domain.Model.Profile;

namespace Nutrition.Application.Features.Admin.Commands.UserManagement;

public record UpdateUserTierCommand(
    string TargetUserId,
    UserTier NewTier,
    string AdminUserId
) : ICommand<Result<UpdateUserTierResultDto>>;

public record UpdateUserTierResultDto(
    string Message,
    string UserId,
    UserTier Tier
);

public class UpdateUserTierCommandHandler : ICommandHandler<UpdateUserTierCommand, Result<UpdateUserTierResultDto>>
{
    private readonly IRepository<ApplicationUser> _userRepo;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<UpdateUserTierCommandHandler> _logger;

    public UpdateUserTierCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IUnitOfWork uow,
        ILogger<UpdateUserTierCommandHandler> logger)
    {
        _userRepo = userRepo;
        _uow = uow;
        _logger = logger;
    }

    public async Task<Result<UpdateUserTierResultDto>> HandleAsync(UpdateUserTierCommand request, CancellationToken ct = default)
    {
        var targetUser = await _userRepo.GetByIdAsync(request.TargetUserId, ct);
        if (targetUser == null)
            return Result<UpdateUserTierResultDto>.NotFound("User not found.");

        if (targetUser.Role == UserRole.SuperAdmin && request.NewTier != UserTier.SuperAdmin)
        {
            return Result<UpdateUserTierResultDto>.Failure("Cannot demote the SuperAdmin tier.", "CannotDemoteSuperAdmin", 400);
        }

        if (request.NewTier == UserTier.SuperAdmin)
        {
            var adminUser = await _userRepo.GetByIdAsync(request.AdminUserId, ct);
            if (adminUser?.Role != UserRole.SuperAdmin)
            {
                return Result<UpdateUserTierResultDto>.Failure(
                    "Only the root SuperAdmin can assign the SuperAdmin tier.",
                    "ForbiddenSuperAdminElevation",
                    403);
            }
        }

        targetUser.Tier = request.NewTier;
        await _userRepo.UpdateAsync(targetUser, ct);
        await _uow.SaveChangesAsync(ct);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Admin {AdminId} changed tier of User {TargetId} to {NewTier}",
                request.AdminUserId, request.TargetUserId, request.NewTier);
        }

        return Result<UpdateUserTierResultDto>.Success(new UpdateUserTierResultDto(
            $"User tier updated to {request.NewTier}.",
            request.TargetUserId,
            targetUser.Tier
        ));
    }
}

public record UpdateUserRoleCommand(
    string TargetUserId,
    UserRole NewRole,
    string AdminUserId,
    string CurrentUserRole
) : ICommand<Result<UpdateUserRoleResultDto>>;

public record UpdateUserRoleResultDto(
    string Message,
    string UserId,
    UserRole Role
);

public class UpdateUserRoleCommandHandler : ICommandHandler<UpdateUserRoleCommand, Result<UpdateUserRoleResultDto>>
{
    private readonly IRepository<ApplicationUser> _userRepo;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<UpdateUserRoleCommandHandler> _logger;

    public UpdateUserRoleCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IUnitOfWork uow,
        ILogger<UpdateUserRoleCommandHandler> logger)
    {
        _userRepo = userRepo;
        _uow = uow;
        _logger = logger;
    }

    public async Task<Result<UpdateUserRoleResultDto>> HandleAsync(UpdateUserRoleCommand request, CancellationToken ct = default)
    {
        if (request.CurrentUserRole != nameof(UserRole.SuperAdmin) && request.NewRole == UserRole.SuperAdmin)
        {
            return Result<UpdateUserRoleResultDto>.Forbidden("Only SuperAdmin can assign SuperAdmin role.");
        }

        var targetUser = await _userRepo.GetByIdAsync(request.TargetUserId, ct);
        if (targetUser == null)
            return Result<UpdateUserRoleResultDto>.NotFound("User not found.");

        if (targetUser.Role == UserRole.SuperAdmin && request.NewRole != UserRole.SuperAdmin)
        {
            return Result<UpdateUserRoleResultDto>.Failure("Cannot demote the SuperAdmin role.", "CannotDemoteSuperAdmin", 400);
        }

        targetUser.Role = request.NewRole;
        await _userRepo.UpdateAsync(targetUser, ct);
        await _uow.SaveChangesAsync(ct);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Admin {AdminId} changed role of User {TargetId} to {NewRole}",
                request.AdminUserId, request.TargetUserId, request.NewRole);
        }

        return Result<UpdateUserRoleResultDto>.Success(new UpdateUserRoleResultDto(
            $"User role updated to {request.NewRole}.",
            request.TargetUserId,
            targetUser.Role
        ));
    }
}

public record UpdateUserStatusCommand(
    string TargetUserId,
    bool IsActive,
    string AdminUserId
) : ICommand<Result<UpdateUserStatusResultDto>>;

public record UpdateUserStatusResultDto(
    string Message,
    string UserId,
    bool IsActive
);

public class UpdateUserStatusCommandHandler : ICommandHandler<UpdateUserStatusCommand, Result<UpdateUserStatusResultDto>>
{
    private readonly IRepository<ApplicationUser> _userRepo;
    private readonly IUnitOfWork _uow;
    private readonly IInAppNotificationService? _notificationService;
    private readonly ILogger<UpdateUserStatusCommandHandler> _logger;

    public UpdateUserStatusCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IUnitOfWork uow,
        ILogger<UpdateUserStatusCommandHandler> logger)
        : this(userRepo, uow, null, logger)
    {
    }

    public UpdateUserStatusCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IUnitOfWork uow,
        IInAppNotificationService? notificationService,
        ILogger<UpdateUserStatusCommandHandler> logger)
    {
        _userRepo = userRepo;
        _uow = uow;
        _notificationService = notificationService;
        _logger = logger;
    }

    public async Task<Result<UpdateUserStatusResultDto>> HandleAsync(UpdateUserStatusCommand request, CancellationToken ct = default)
    {
        var targetUser = await _userRepo.GetByIdAsync(request.TargetUserId, ct);
        if (targetUser == null)
            return Result<UpdateUserStatusResultDto>.NotFound("User not found.");

        if (targetUser.Role == UserRole.SuperAdmin && !request.IsActive)
        {
            return Result<UpdateUserStatusResultDto>.Failure("Cannot deactivate or lock the SuperAdmin account.", "CannotLockSuperAdmin", 400);
        }

        // When locked, immediately invalidate active tokens & sessions
        if (!request.IsActive)
        {
            targetUser.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        var wasInactive = !targetUser.IsActive;
        var registrationTicket = wasInactive && request.IsActive ? targetUser.RegistrationTicket : null;
        targetUser.IsActive = request.IsActive;
        if (request.IsActive)
        {
            targetUser.IsEmailVerified = true;
            targetUser.RegistrationTicket = null;
        }
        await _userRepo.UpdateAsync(targetUser, ct);
        await _uow.SaveChangesAsync(ct);

        if (wasInactive && request.IsActive && _notificationService != null)
        {
            try
            {
                await _notificationService.NotifyUserAccountActivatedAsync(targetUser.Id, targetUser.Email, registrationTicket, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[NOTIFICATIONS] Failed to dispatch account activation notification for UserId: {UserId}", targetUser.Id);
            }
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Admin {AdminId} changed active status of User {TargetId} to {IsActive}",
                request.AdminUserId, request.TargetUserId, request.IsActive);
        }

        return Result<UpdateUserStatusResultDto>.Success(new UpdateUserStatusResultDto(
            $"User status updated to {(request.IsActive ? "Active" : "Locked")}.",
            request.TargetUserId,
            targetUser.IsActive
        ));
    }
}

public record AdminCreateUserCommand(
    string Email,
    string? Name,
    string MobileNumber,
    string Password,
    UserRole Role,
    UserTier Tier,
    bool IsActive,
    bool IsEmailVerified,
    string AdminUserId,
    string CurrentAdminRole
) : ICommand<Result<AdminUserSummaryDto>>;

public class AdminCreateUserCommandHandler : ICommandHandler<AdminCreateUserCommand, Result<AdminUserSummaryDto>>
{
    private readonly IRepository<ApplicationUser> _userRepo;
    private readonly IRepository<UserProfile> _profileRepo;
    private readonly IUnitOfWork _uow;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ILogger<AdminCreateUserCommandHandler> _logger;

    public AdminCreateUserCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IRepository<UserProfile> profileRepo,
        IUnitOfWork uow,
        IPasswordHasher passwordHasher,
        ILogger<AdminCreateUserCommandHandler> logger)
    {
        _userRepo = userRepo;
        _profileRepo = profileRepo;
        _uow = uow;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public async Task<Result<AdminUserSummaryDto>> HandleAsync(AdminCreateUserCommand request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
            return Result<AdminUserSummaryDto>.Failure("Email is mandatory.", "InvalidEmail", 400);

        if (string.IsNullOrWhiteSpace(request.MobileNumber))
            return Result<AdminUserSummaryDto>.Failure("Mobile phone number is mandatory.", "InvalidMobile", 400);

        if (string.IsNullOrWhiteSpace(request.Password))
            return Result<AdminUserSummaryDto>.Failure("Initial password is required.", "InvalidPassword", 400);

        if (!PasswordPolicy.IsValid(request.Password, out var pwdError))
            return Result<AdminUserSummaryDto>.Failure(pwdError ?? "Password violates strength requirements.", "WeakPassword", 400);

        if (request.CurrentAdminRole != nameof(UserRole.SuperAdmin) && request.Role == UserRole.SuperAdmin)
            return Result<AdminUserSummaryDto>.Forbidden("Only SuperAdmin can provision SuperAdmin accounts.");

        var normalizedEmail = ApplicationUser.NormalizeEmailAddress(request.Email);
        var existing = await _userRepo.FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, ct);
        if (existing != null)
            return Result<AdminUserSummaryDto>.Failure("A user with this email address already exists.", "EmailAlreadyExists", 409);

        var normalizedMobile = ApplicationUser.NormalizePhoneNumber(request.MobileNumber);

        var newUser = new ApplicationUser
        {
            Id = Guid.NewGuid().ToString(),
            Email = request.Email.Trim(),
            NormalizedEmail = normalizedEmail,
            MobileNumber = request.MobileNumber.Trim(),
            NormalizedMobileNumber = normalizedMobile,
            PasswordHash = _passwordHasher.HashPassword(request.Password),
            SecurityStamp = Guid.NewGuid().ToString("N"),
            Role = request.Role,
            Tier = request.Tier,
            IsActive = request.IsActive,
            IsEmailVerified = request.IsEmailVerified,
            IsMobileVerified = true,
            CreatedAtUtc = DateTime.UtcNow,
            TermsAcceptedAtUtc = DateTime.UtcNow,
            TermsVersionAccepted = "AdminProvisioned-v1.0",
            HealthConsentAcceptedAtUtc = DateTime.UtcNow,
            HealthConsentVersionAccepted = "AdminProvisioned-v1.0",
            ConsentIpAddress = "127.0.0.1",
            ConsentUserAgent = $"AdminProvisionedBy:{request.AdminUserId}"
        };

        await _userRepo.AddAsync(newUser, ct);

        var profile = new UserProfile
        {
            Id = newUser.Id,
            Name = string.IsNullOrWhiteSpace(request.Name) ? request.Email.Split('@')[0] : request.Name.Trim(),
            Sex = BiologicalSex.Male,
            Age = 30,
            HeightCm = 170,
            CurrentWeightKg = 70,
            TargetWeightKg = 65,
            DesiredPaceKgPerWeek = 0.5,
            ActivityLevel = ActivityLevel.Sedentary,
            DietaryPreference = DietaryPreference.LactoVeg,
            RegionalCuisine = "North Indian",
            Timezone = "Asia/Kolkata"
        };
        await _profileRepo.AddAsync(profile, ct);

        await _uow.SaveChangesAsync(ct);
 
        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Admin {AdminId} successfully created user {UserId} with role {Role} and tier {Tier}",
                request.AdminUserId, newUser.Id, newUser.Role, newUser.Tier);
        }

        return Result<AdminUserSummaryDto>.Success(new AdminUserSummaryDto(
            Id: newUser.Id,
            Email: newUser.Email,
            MobileNumber: newUser.MobileNumber,
            Role: newUser.Role,
            Tier: newUser.Tier,
            IsEmailVerified: newUser.IsEmailVerified,
            IsMobileVerified: newUser.IsMobileVerified,
            IsActive: newUser.IsActive,
            TermsAcceptedAtUtc: newUser.TermsAcceptedAtUtc,
            TermsVersionAccepted: newUser.TermsVersionAccepted,
            HealthConsentAcceptedAtUtc: newUser.HealthConsentAcceptedAtUtc,
            HealthConsentVersionAccepted: newUser.HealthConsentVersionAccepted,
            ConsentIpAddress: newUser.ConsentIpAddress,
            CreatedAtUtc: newUser.CreatedAtUtc,
            LastLoginAtUtc: null,
            TodayAiDetectionsCount: 0
        ));
    }
}

public record AdminUpdateUserCommand(
    string TargetUserId,
    string? MobileNumber,
    UserRole? Role,
    UserTier? Tier,
    bool? IsActive,
    bool? IsEmailVerified,
    string? NewPassword,
    string AdminUserId,
    string CurrentAdminRole,
    bool? IsOnboarded = null
) : ICommand<Result<AdminUserSummaryDto>>;

public class AdminUpdateUserCommandHandler : ICommandHandler<AdminUpdateUserCommand, Result<AdminUserSummaryDto>>
{
    private readonly IRepository<ApplicationUser> _userRepo;
    private readonly IRepository<UserProfile> _profileRepo;
    private readonly IUnitOfWork _uow;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AdminUpdateUserCommandHandler> _logger;

    public AdminUpdateUserCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IRepository<UserProfile> profileRepo,
        IUnitOfWork uow,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger<AdminUpdateUserCommandHandler> logger)
    {
        _userRepo = userRepo;
        _profileRepo = profileRepo;
        _uow = uow;
        _passwordHasher = passwordHasher;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<Result<AdminUserSummaryDto>> HandleAsync(AdminUpdateUserCommand request, CancellationToken ct = default)
    {
        var targetUser = await _userRepo.GetByIdAsync(request.TargetUserId, ct);
        if (targetUser == null)
            return Result<AdminUserSummaryDto>.NotFound("User not found.");

        if (request.IsOnboarded.HasValue)
        {
            var adminUser = await _userRepo.GetByIdAsync(request.AdminUserId, ct);
            var rootEmail = _configuration["Auth:SuperAdminEmail"]
                ?? _configuration["SUPER_ADMIN_EMAIL"]
                ?? _configuration["SuperAdminEmail"];
            if (request.CurrentAdminRole != nameof(UserRole.SuperAdmin)
                || adminUser is null
                || adminUser.Role != UserRole.SuperAdmin
                || string.IsNullOrWhiteSpace(rootEmail)
                || !string.Equals(adminUser.Email, rootEmail, StringComparison.OrdinalIgnoreCase))
            {
                return Result<AdminUserSummaryDto>.Forbidden("Only the root SuperAdmin can change a user's onboarding status.");
            }

            targetUser.IsOnboarded = request.IsOnboarded.Value;
            var targetProfile = await _profileRepo.GetByIdAsync(targetUser.Id, ct);
            if (targetProfile is not null)
            {
                targetProfile.IsOnboarded = request.IsOnboarded.Value;
                targetProfile.UpdatedAtUtc = DateTime.UtcNow;
                await _profileRepo.UpdateAsync(targetProfile, ct);
            }
        }

        // Guard SuperAdmin demotion/deactivation
        if (targetUser.Role == UserRole.SuperAdmin)
        {
            if (request.Role.HasValue && request.Role.Value != UserRole.SuperAdmin)
                return Result<AdminUserSummaryDto>.Failure("Cannot demote the SuperAdmin role.", "CannotDemoteSuperAdmin", 400);

            if (request.Tier.HasValue && request.Tier.Value != UserTier.SuperAdmin)
                return Result<AdminUserSummaryDto>.Failure("Cannot demote the SuperAdmin tier.", "CannotDemoteSuperAdmin", 400);

            if (request.IsActive.HasValue && !request.IsActive.Value)
                return Result<AdminUserSummaryDto>.Failure("Cannot lock or deactivate the SuperAdmin account.", "CannotLockSuperAdmin", 400);
        }

        // Only SuperAdmin can assign SuperAdmin role or tier
        if (request.Role.HasValue && request.Role.Value == UserRole.SuperAdmin && request.CurrentAdminRole != nameof(UserRole.SuperAdmin))
        {
            return Result<AdminUserSummaryDto>.Forbidden("Only SuperAdmin can assign SuperAdmin role.");
        }

        if (request.Tier.HasValue && request.Tier.Value == UserTier.SuperAdmin && request.CurrentAdminRole != nameof(UserRole.SuperAdmin))
        {
            return Result<AdminUserSummaryDto>.Forbidden("Only SuperAdmin can assign SuperAdmin tier.");
        }

        if (!string.IsNullOrWhiteSpace(request.MobileNumber))
        {
            targetUser.MobileNumber = request.MobileNumber.Trim();
            targetUser.NormalizedMobileNumber = ApplicationUser.NormalizePhoneNumber(request.MobileNumber);
        }

        if (request.Role.HasValue)
        {
            targetUser.Role = request.Role.Value;
        }

        if (request.Tier.HasValue)
        {
            targetUser.Tier = request.Tier.Value;
        }

        if (request.IsEmailVerified.HasValue)
        {
            targetUser.IsEmailVerified = request.IsEmailVerified.Value;
        }

        if (request.IsActive.HasValue)
        {
            if (targetUser.IsActive && !request.IsActive.Value)
            {
                // Invalidate all tokens immediately on lock
                targetUser.SecurityStamp = Guid.NewGuid().ToString("N");
            }
            targetUser.IsActive = request.IsActive.Value;
        }

        if (!string.IsNullOrWhiteSpace(request.NewPassword))
        {
            if (!PasswordPolicy.IsValid(request.NewPassword, out var pwdError))
                return Result<AdminUserSummaryDto>.Failure(pwdError ?? "Password violates strength requirements.", "WeakPassword", 400);

            targetUser.PasswordHash = _passwordHasher.HashPassword(request.NewPassword);
            targetUser.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        await _userRepo.UpdateAsync(targetUser, ct);
        await _uow.SaveChangesAsync(ct);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Admin {AdminId} updated user {TargetUserId}", request.AdminUserId, request.TargetUserId);
        }

        return Result<AdminUserSummaryDto>.Success(new AdminUserSummaryDto(
            Id: targetUser.Id,
            Email: targetUser.Email,
            MobileNumber: targetUser.MobileNumber,
            Role: targetUser.Role,
            Tier: targetUser.Tier,
            IsEmailVerified: targetUser.IsEmailVerified,
            IsMobileVerified: targetUser.IsMobileVerified,
            IsActive: targetUser.IsActive,
            TermsAcceptedAtUtc: targetUser.TermsAcceptedAtUtc,
            TermsVersionAccepted: targetUser.TermsVersionAccepted,
            HealthConsentAcceptedAtUtc: targetUser.HealthConsentAcceptedAtUtc,
            HealthConsentVersionAccepted: targetUser.HealthConsentVersionAccepted,
            ConsentIpAddress: targetUser.ConsentIpAddress,
            CreatedAtUtc: targetUser.CreatedAtUtc,
            LastLoginAtUtc: targetUser.LastLoginAtUtc,
            TodayAiDetectionsCount: 0,
            IsOnboarded: targetUser.IsOnboarded
        ));
    }
}

public record AdminLockUserCommand(
    string TargetUserId,
    bool IsLocked,
    string AdminUserId
) : ICommand<Result<UpdateUserStatusResultDto>>;

public class AdminLockUserCommandHandler : ICommandHandler<AdminLockUserCommand, Result<UpdateUserStatusResultDto>>
{
    private readonly IDispatcher _dispatcher;

    public AdminLockUserCommandHandler(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public async Task<Result<UpdateUserStatusResultDto>> HandleAsync(AdminLockUserCommand request, CancellationToken ct = default)
    {
        return await _dispatcher.SendAsync(new UpdateUserStatusCommand(request.TargetUserId, !request.IsLocked, request.AdminUserId), ct);
    }
}

public record AdminDeleteUserCommand(
    string TargetUserId,
    string AdminUserId,
    string CurrentAdminRole
) : ICommand<Result<AdminDeleteUserResultDto>>;

public record AdminDeleteUserResultDto(
    string Message,
    string UserId,
    string Email,
    DateTime DeletedAtUtc
);

public class AdminDeleteUserCommandHandler : ICommandHandler<AdminDeleteUserCommand, Result<AdminDeleteUserResultDto>>
{
    private readonly IRepository<ApplicationUser> _userRepo;
    private readonly IRepository<UserProfile> _profileRepo;
    private readonly IUnitOfWork _uow;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AdminDeleteUserCommandHandler> _logger;

    public AdminDeleteUserCommandHandler(
        IRepository<ApplicationUser> userRepo,
        IRepository<UserProfile> profileRepo,
        IUnitOfWork uow,
        IConfiguration configuration,
        ILogger<AdminDeleteUserCommandHandler> logger)
    {
        _userRepo = userRepo;
        _profileRepo = profileRepo;
        _uow = uow;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<Result<AdminDeleteUserResultDto>> HandleAsync(AdminDeleteUserCommand request, CancellationToken ct = default)
    {
        // 1. Role Authorization Guard: Only SuperAdmin can execute user deletion
        if (request.CurrentAdminRole != nameof(UserRole.SuperAdmin))
        {
            return Result<AdminDeleteUserResultDto>.Forbidden("Only SuperAdmin can delete users.");
        }

        // 2. Existence Check
        var targetUser = await _userRepo.GetByIdAsync(request.TargetUserId, ct);
        if (targetUser == null || targetUser.IsDeleted)
        {
            return Result<AdminDeleteUserResultDto>.NotFound("User not found.");
        }

        // 3. Self-Deletion Guard: SuperAdmin cannot delete their own account
        var adminUser = await _userRepo.GetByIdAsync(request.AdminUserId, ct);
        if (adminUser != null && (string.Equals(targetUser.Id, adminUser.Id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(targetUser.Email, adminUser.Email, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<AdminDeleteUserResultDto>.Failure("You cannot delete your own account.", "CannotDeleteSelf", 400);
        }

        if (string.Equals(targetUser.Id, request.AdminUserId, StringComparison.OrdinalIgnoreCase))
        {
            return Result<AdminDeleteUserResultDto>.Failure("You cannot delete your own account.", "CannotDeleteSelf", 400);
        }

        // 4. Immutable Root SuperAdmin Protection Guard: nikunj_banker@hotmail.com cannot be deleted by anyone
        var configuredRootEmail = _configuration["Auth:SuperAdminEmail"] ?? "nikunj_banker@hotmail.com";
        if (string.Equals(targetUser.Email, configuredRootEmail, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(targetUser.Email, "nikunj_banker@hotmail.com", StringComparison.OrdinalIgnoreCase))
        {
            return Result<AdminDeleteUserResultDto>.Failure(
                "The root SuperAdmin account (nikunj_banker@hotmail.com) cannot be deleted by anyone.",
                "CannotDeleteRootSuperAdmin",
                403);
        }

        // 5. Tier Hierarchy Guard: Lower tier user cannot delete upper tier user
        if (adminUser != null && (int)adminUser.Tier < (int)targetUser.Tier)
        {
            return Result<AdminDeleteUserResultDto>.Failure(
                "A lower tier user is not allowed to delete a user with a higher tier.",
                "CannotDeleteHigherTierUser",
                403);
        }

        // 6. Logical Soft-Delete execution
        var deletedAtUtc = DateTime.UtcNow;
        targetUser.IsDeleted = true;
        targetUser.DeletedAtUtc = deletedAtUtc;
        targetUser.IsActive = false;
        targetUser.SecurityStamp = Guid.NewGuid().ToString("N"); // Revoke all active sessions/tokens immediately

        await _userRepo.UpdateAsync(targetUser, ct);

        // Cascade soft-delete profile if present
        var profile = await _profileRepo.GetByIdAsync(targetUser.Id, ct);
        if (profile != null)
        {
            profile.IsDeleted = true;
            profile.DeletedAtUtc = deletedAtUtc;
            await _profileRepo.UpdateAsync(profile, ct);
        }

        await _uow.SaveChangesAsync(ct);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("SuperAdmin {AdminId} successfully soft-deleted user {UserId} ({Email})",
                request.AdminUserId, targetUser.Id, targetUser.Email);
        }

        return Result<AdminDeleteUserResultDto>.Success(new AdminDeleteUserResultDto(
            $"User {targetUser.Email} deleted successfully.",
            targetUser.Id,
            targetUser.Email,
            deletedAtUtc
        ));
    }
    }
