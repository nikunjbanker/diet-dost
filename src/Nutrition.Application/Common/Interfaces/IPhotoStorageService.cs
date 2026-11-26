/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
namespace Nutrition.Application.Common.Interfaces;

/// <summary>
/// Port abstraction for photo persistence (local disk, cloud storage bucket),
/// completely decoupling controllers and domain handlers from direct file system I/O.
/// </summary>
public interface IPhotoStorageService
{
    Task<string> SaveMealPhotoAsync(string? userId, Stream fileStream, string originalFileName, string contentType, CancellationToken ct = default);
    Task<string> SaveMealPhotoAsync(Stream fileStream, string originalFileName, string contentType, CancellationToken ct = default)
        => SaveMealPhotoAsync(null, fileStream, originalFileName, contentType, ct);

    Task<string> SaveProgressPhotoAsync(string? userId, Stream fileStream, string originalFileName, string contentType, CancellationToken ct = default);
    Task<string> SaveProgressPhotoAsync(Stream fileStream, string originalFileName, string contentType, CancellationToken ct = default)
        => SaveProgressPhotoAsync(null, fileStream, originalFileName, contentType, ct);

    Task<bool> DeletePhotoAsync(string relativePathOrUrl, CancellationToken ct = default);

    /// <summary>
    /// Physically removes an expired user-owned photo strictly inside uploads/users/{sanitizedUserId}/.
    /// Invoked exclusively by the automated tier retention worker; rejects symlinks, traversal,
    /// cross-user references, and shared demo/seed assets.
    /// </summary>
    Task<bool> PurgeExpiredPhotoAsync(string userId, string relativePathOrUrl, CancellationToken ct = default)
        => Task.FromResult(false);

    /// <summary>
    /// Physically erases a user's isolated upload directory under uploads/users/{sanitizedUserId}/ for DPDPA 2023 self-service erasure.
    /// </summary>
    Task<bool> DeleteUserDirectoryAsync(string userId, CancellationToken ct = default);
}
