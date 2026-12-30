/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using System.Text.RegularExpressions;

using Nutrition.Domain.Common;

namespace Nutrition.Domain.Model.Identity;

/// <summary>
/// Root aggregate entity representing an authenticated, registered application user.
/// Maintains identity credentials, roles, subscription tier, and forensic legal consent audit records.
/// </summary>
public partial class ApplicationUser : ISoftDeletable, IAggregateRoot, IConcurrencyAware
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public long ConcurrencyVersion { get; set; }

    /// <summary>
    /// User's primary email address (mandatory for registration and verification).
    /// </summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// Upper-cased normalized email for case-insensitive indexing.
    /// </summary>
    public string NormalizedEmail { get; set; } = string.Empty;

    /// <summary>
    /// User's mobile phone number (mandatory field at registration).
    /// </summary>
    public string MobileNumber { get; set; } = string.Empty;

    /// <summary>
    /// Normalized phone digits for unique lookup.
    /// </summary>
    public string NormalizedMobileNumber { get; set; } = string.Empty;

    /// <summary>
    /// PBKDF2 HMAC-SHA512 password hash with embedded salt.
    /// </summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// Random cryptographic value updated whenever credentials or security properties change.
    /// Used to invalidate concurrent sessions on password reset.
    /// </summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Single-use 32-character hexadecimal ticket issued during Alpha registration so the
    /// unauthenticated pending-approval screen can receive its own SignalR AccountApproved event.
    /// Cleared upon account activation.
    /// </summary>
    public string? RegistrationTicket { get; set; }

    /// <summary>
    /// Authorization role (User, Admin, SuperAdmin).
    /// </summary>
    public UserRole Role { get; set; } = UserRole.User;

    /// <summary>
    /// Feature entitlement and AI quota tier (Free, Basic, Premium, SuperAdmin).
    /// </summary>
    public UserTier Tier { get; set; } = UserTier.Free;

    /// <summary>
    /// Whether email address has been verified via OTP. Mandatory to activate and log into account.
    /// </summary>
    public bool IsEmailVerified { get; set; }

    /// <summary>
    /// Whether mobile phone has been verified via SMS OTP (initially optional for cost management).
    /// </summary>
    public bool IsMobileVerified { get; set; }

    /// <summary>
    /// Whether this user account is active. Inactive/locked users cannot log in.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Whether this user account has been soft-deleted. Soft-deleted accounts cannot log in.
    /// </summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>
    /// Timestamp in UTC when this user account was soft-deleted.
    /// </summary>
    public DateTime? DeletedAtUtc { get; set; }

    /// <summary>
    /// Whether this user registered anonymously without email or phone number (zero-PII mode).
    /// </summary>
    public bool IsAnonymous { get; set; }
 
    /// <summary>
    /// Whether this user account has completed initial clinical onboarding.
    /// Default false on registration, marked true once clinical profile is saved.
    /// </summary>
    public bool IsOnboarded { get; set; } = false;

    /// <summary>
    /// Optional user display name chosen during anonymous or standard onboarding.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Deterministic 24-character public lookup index derived via RFC 5869 HKDF-Expand for O(1) disaster recovery indexing.
    /// </summary>
    public string? RecoveryLookupId { get; set; }

    /// <summary>
    /// PBKDF2-HMAC-SHA512 (250,000 iterations) hash of the 128-bit master recovery entropy.
    /// </summary>
    public string? RecoveryKeyHash { get; set; }

    /// <summary>
    /// Cryptographic 128-bit salt for recovery key PBKDF2 hashing.
    /// </summary>
    public string? RecoverySalt { get; set; }

    /// <summary>
    /// Timestamp in UTC when the current emergency recovery key was issued.
    /// </summary>
    public DateTime? RecoveryKeyCreatedAtUtc { get; set; }

    public string? PendingRecoveryLookupId { get; set; }
    public string? PendingRecoveryKeyHash { get; set; }
    public string? PendingRecoverySalt { get; set; }
    public DateTime? PendingRecoveryKeyCreatedAtUtc { get; set; }
    public DateTime? PendingRecoveryKeyExpiresAtUtc { get; set; }
    public string? PendingRecoveryIssueTokenHash { get; set; }
    public string? LastActivatedRecoveryIssueTokenHash { get; set; }

    // =========================================================================
    // Legal Compliance & Forensic Audit Properties (India DPDPA 2023 & GDPR)
    // =========================================================================

    /// <summary>
    /// Timestamp when General Terms, Privacy Policy & AI Model Training / Partner Sharing Agreement was accepted.
    /// </summary>
    public DateTime? TermsAcceptedAtUtc { get; set; }

    /// <summary>
    /// Specific version string of the Terms of Service accepted (e.g. "v1.0-202609").
    /// </summary>
    public string? TermsVersionAccepted { get; set; }

    /// <summary>
    /// Timestamp when explicit Sensitive Personal Health Data Processing Consent was granted.
    /// </summary>
    public DateTime? HealthConsentAcceptedAtUtc { get; set; }

    /// <summary>
    /// Specific version string of the Health Consent accepted (e.g. "v1.0-202609").
    /// </summary>
    public string? HealthConsentVersionAccepted { get; set; }

    /// <summary>
    /// Client IPv4/IPv6 address recorded at the registration transaction boundary for legal evidentiary defense.
    /// </summary>
    public string? ConsentIpAddress { get; set; }

    /// <summary>
    /// Client browser/device User-Agent string recorded at the time of legal consent.
    /// </summary>
    public string? ConsentUserAgent { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAtUtc { get; set; }
    public DateTime? LastActiveUtc { get; set; }

    /// <summary>
    /// Normalizes email address for consistent, case-insensitive indexing.
    /// </summary>
    public static string NormalizeEmailAddress(string email)
    {
        return email.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Normalizes mobile phone number by stripping whitespace, dashes, and parentheses.
    /// </summary>
    public static string NormalizePhoneNumber(string phone)
    {
        return PhoneNumberDigitsRegex().Replace(phone.Trim(), "");
    }

    /// <summary>
    /// Validates a plain-text password against the Diet Dost password policy
    /// before it is hashed and stored. Must be called in the registration and
    /// password-reset flows BEFORE <see cref="IPasswordHasher.HashPassword"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the password violates the policy.</exception>
    public static void ValidateRawPassword(string plainTextPassword)
    {
        PasswordPolicy.EnforceOrThrow(plainTextPassword);
    }

    /// <summary>
    /// Enforces domain invariants and mandatory legal consent rules upon registration.
    /// </summary>
    public void ValidateRegistration()
    {
        if (IsAnonymous)
        {
            if (string.IsNullOrWhiteSpace(RecoveryLookupId) || string.IsNullOrWhiteSpace(RecoveryKeyHash))
                throw new InvalidOperationException("An Emergency Recovery Key and Lookup ID must be generated for anonymous registration.");

            if (!TermsAcceptedAtUtc.HasValue || string.IsNullOrWhiteSpace(TermsVersionAccepted))
                throw new InvalidOperationException("DPDPA Compliance Violation: Terms of Service & AI Model Training Agreement must be accepted.");

            if (!HealthConsentAcceptedAtUtc.HasValue || string.IsNullOrWhiteSpace(HealthConsentVersionAccepted))
                throw new InvalidOperationException("DPDPA Compliance Violation: Explicit Sensitive Health Data Consent must be granted.");

            return;
        }

        if (string.IsNullOrWhiteSpace(Email) || !Email.Contains('@') || !Email.Contains('.'))
            throw new InvalidOperationException("A valid email address is mandatory for registration.");

        if (string.IsNullOrWhiteSpace(MobileNumber) || MobileNumber.Trim().Length < 8)
            throw new InvalidOperationException("A valid mobile phone number is mandatory for registration.");

        if (string.IsNullOrWhiteSpace(PasswordHash))
            throw new InvalidOperationException("Password hash must be generated before saving user.");

        if (!TermsAcceptedAtUtc.HasValue || string.IsNullOrWhiteSpace(TermsVersionAccepted))
            throw new InvalidOperationException("DPDPA Compliance Violation: Terms of Service & AI Model Training Agreement must be accepted.");

        if (!HealthConsentAcceptedAtUtc.HasValue || string.IsNullOrWhiteSpace(HealthConsentVersionAccepted))
            throw new InvalidOperationException("DPDPA Compliance Violation: Explicit Sensitive Health Data Consent must be granted.");
    }

    /// <summary>
    /// Determines whether the user is eligible to log in and access application data.
    /// </summary>
    public bool CanLogin(out string? rejectionReason)
    {
        if (IsDeleted || !IsActive)
        {
            rejectionReason = "Your account is deactivated or pending review and activation by the application owner for this Alpha Preview. Please check back shortly.";
            return false;
        }

        if (!IsEmailVerified)
        {
            rejectionReason = "Email verification is mandatory to access Diet Dost. Please verify your 6-digit OTP.";
            return false;
        }

        rejectionReason = null;
        return true;
    }

    /// <summary>
    /// Seeded end-user demo account email addresses (Free, Basic, Premium) permitted in showcase environments.
    /// </summary>
    public static readonly IReadOnlySet<string> EndUserDemoEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "free@dietdost.app",
        "basic@dietdost.app",
        "premium@dietdost.app"
    };

    /// <summary>
    /// Seeded privileged demo account email addresses (Admin, SuperAdmin) strictly prohibited in released versions.
    /// </summary>
    public static readonly IReadOnlySet<string> PrivilegedDemoEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "admin.demo@dietdost.app",
        "superadmin@dietdost.app",
        "admin@dietdost.app"
    };

    /// <summary>
    /// Combined seeded demo account email addresses strictly intended for development, testing, and evaluation.
    /// </summary>
    public static readonly IReadOnlySet<string> DemoEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "free@dietdost.app",
        "basic@dietdost.app",
        "premium@dietdost.app",
        "admin.demo@dietdost.app",
        "superadmin@dietdost.app",
        "admin@dietdost.app"
    };

    /// <summary>
    /// Indicates whether this user instance is a privileged demo account (Admin or SuperAdmin).
    /// Privileged demo accounts are strictly prohibited in released versions.
    /// </summary>
    public bool IsPrivilegedDemoAccount =>
        PrivilegedDemoEmails.Contains(Email) ||
        Id.StartsWith("user-admin", StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith("user-superadmin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indicates whether this user instance is a seeded demo account.
    /// </summary>
    public bool IsDemoAccount =>
        DemoEmails.Contains(Email) ||
        Id.StartsWith("user-free", StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith("user-basic", StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith("user-premium", StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith("user-admin", StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith("user-superadmin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Evaluates whether an email string belongs to an admin/superadmin privileged demo account.
    /// </summary>
    public static bool IsPrivilegedDemoEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && PrivilegedDemoEmails.Contains(email.Trim());

    /// <summary>
    /// Evaluates whether an email string belongs to a demo account.
    /// </summary>
    public static bool IsDemoEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && DemoEmails.Contains(email.Trim());

    [GeneratedRegex(@"[^\d+]")]
    private static partial Regex PhoneNumberDigitsRegex();
}
