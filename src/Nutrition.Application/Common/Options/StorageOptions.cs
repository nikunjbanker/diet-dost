/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
namespace Nutrition.Application.Common.Options;

/// <summary>
/// Strongly-typed Options for media and photo filesystem storage paths.
/// Bound to configuration section "Storage".
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public string WebRootPath { get; set; } = string.Empty;

    public PhotoRetentionOptions PhotoRetention { get; set; } = new();
}

/// <summary>
/// Options controlling automated tier-based photo retention cleanup for tiers below Premium.
/// </summary>
public sealed class PhotoRetentionOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// When true, logs eligible candidates without deleting files or clearing database references.
    /// Recommended true for the initial 7 days after rollout.
    /// </summary>
    public bool DryRun { get; set; } = true;

    /// <summary>
    /// Extra buffer days after tier retention expiration before physical removal
    /// (protects users from accidental/temporary subscription downgrades).
    /// </summary>
    public int GracePeriodDays { get; set; } = 7;

    /// <summary>
    /// Maximum number of physical files deleted per execution cycle to cap cold-start CPU/IO bursts.
    /// </summary>
    public int MaxFilesPerRun { get; set; } = 100;

    public int CheckIntervalHours { get; set; } = 24;

    public int InitialDelayMinutes { get; set; } = 5;
}
