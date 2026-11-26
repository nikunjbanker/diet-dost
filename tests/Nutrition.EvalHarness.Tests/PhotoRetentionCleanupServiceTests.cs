/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using System.Linq.Expressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nutrition.Application.Common;
using Nutrition.Application.Common.Interfaces;
using Nutrition.Application.Common.Options;
using Nutrition.Domain.Model.Identity;
using Nutrition.Domain.Model.Meal;
using Nutrition.Domain.Model.Progress;
using Nutrition.Infrastructure.Services;
using Xunit;

namespace Nutrition.EvalHarness.Tests;

/// <summary>
/// TDD tests verifying tier-aware 90-day photo retention cleanup (with grace period,
/// owner-scoped path validation, symlink protection, batch cap, and DryRun safety)
/// while keeping DeletePhotoAsync's zero-physical-delete policy intact.
/// </summary>
public sealed class PhotoRetentionCleanupServiceTests : IDisposable
{
    private readonly string _tempWebRoot;

    public PhotoRetentionCleanupServiceTests()
    {
        _tempWebRoot = Path.Combine(Path.GetTempPath(), $"dietdost_retention_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempWebRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempWebRoot))
        {
            try { Directory.Delete(_tempWebRoot, recursive: true); } catch { }
        }
    }

    private string CreateUserFile(string userId, string subFolder, string fileName)
    {
        var dir = Path.Combine(_tempWebRoot, "uploads", "users", userId, subFolder);
        Directory.CreateDirectory(dir);
        var fullPath = Path.Combine(dir, fileName);
        File.WriteAllBytes(fullPath, [0xFF, 0xD8, 0xFF, 0xE0]);
        return $"/uploads/users/{userId}/{subFolder}/{fileName}";
    }

    private string CreateSeedFile(string subFolder, string fileName)
    {
        var dir = Path.Combine(_tempWebRoot, "uploads", subFolder);
        Directory.CreateDirectory(dir);
        var fullPath = Path.Combine(dir, fileName);
        File.WriteAllBytes(fullPath, [0x89, 0x50, 0x4E, 0x47]);
        return $"/uploads/{subFolder}/{fileName}";
    }

    private LocalPhotoStorageService CreateStorageService()
        => new(Options.Create(new StorageOptions { WebRootPath = _tempWebRoot }), NullLogger<LocalPhotoStorageService>.Instance);

    private (ServiceProvider Provider, InMemoryRepo<ApplicationUser> Users, InMemoryRepo<MealLog> Meals, InMemoryRepo<ProgressPhoto> Photos, InMemoryRepo<TierFeatureConfiguration> Tiers, CountingUow Uow) BuildHarness(PhotoRetentionOptions retentionOptions)
    {
        var users = new InMemoryRepo<ApplicationUser>(u => u.Id);
        var meals = new InMemoryRepo<MealLog>(m => m.Id);
        var photos = new InMemoryRepo<ProgressPhoto>(p => p.Id);
        var tiers = new InMemoryRepo<TierFeatureConfiguration>(t => t.Id);
        var uow = new CountingUow();

        foreach (var cfg in TierFeatureConfiguration.GetDefaultConfigurations())
        {
            tiers.Items.Add(cfg);
        }

        var storageOpts = Options.Create(new StorageOptions
        {
            WebRootPath = _tempWebRoot,
            PhotoRetention = retentionOptions
        });

        var sc = new ServiceCollection();
        sc.AddSingleton<IRepository<ApplicationUser>>(users);
        sc.AddSingleton<IRepository<MealLog>>(meals);
        sc.AddSingleton<IRepository<ProgressPhoto>>(photos);
        sc.AddSingleton<IRepository<TierFeatureConfiguration>>(tiers);
        sc.AddSingleton<IUnitOfWork>(uow);
        sc.AddSingleton<IOptions<StorageOptions>>(storageOpts);
        sc.AddSingleton<IPhotoStorageService>(CreateStorageService());

        return (sc.BuildServiceProvider(), users, meals, photos, tiers, uow);
    }

    [Fact]
    public async Task DeletePhotoAsync_StillPreservesPhysicalFile_ForSingleItemSoftDelete()
    {
        var rel = CreateUserFile("u1", "meals", "keep.jpg");
        var diskPath = Path.Combine(_tempWebRoot, rel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        var storage = CreateStorageService();

        var result = await storage.DeletePhotoAsync(rel);

        Assert.True(result);
        Assert.True(File.Exists(diskPath));
    }

    [Fact]
    public async Task PurgeExpiredPhotoAsync_RejectsCrossUserPath_AndDemoAssets_AndTraversal()
    {
        var victimRel = CreateUserFile("victim", "meals", "private.jpg");
        var seedRel = CreateSeedFile("meals", "sample_lunch_thali.jpg");
        var victimDisk = Path.Combine(_tempWebRoot, victimRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        var seedDisk = Path.Combine(_tempWebRoot, seedRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        var storage = CreateStorageService();

        Assert.False(await storage.PurgeExpiredPhotoAsync("attacker", victimRel));
        Assert.False(await storage.PurgeExpiredPhotoAsync("attacker", seedRel));
        Assert.False(await storage.PurgeExpiredPhotoAsync("victim", "....//uploads/users/victim/meals/private.jpg"));
        Assert.False(await storage.PurgeExpiredPhotoAsync("victim", "/uploads/users/victim/../../seed.jpg"));

        Assert.True(File.Exists(victimDisk));
        Assert.True(File.Exists(seedDisk));
    }

    [Fact]
    public async Task PurgeExpiredPhotoAsync_DeletesValidOwnerScopedFile()
    {
        var rel = CreateUserFile("owner1", "meals", "old.jpg");
        var diskPath = Path.Combine(_tempWebRoot, rel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        var storage = CreateStorageService();

        var deleted = await storage.PurgeExpiredPhotoAsync("owner1", rel);

        Assert.True(deleted);
        Assert.False(File.Exists(diskPath));
    }

    [Fact]
    public async Task RunCleanupOnceAsync_PurgesNonPremiumOlderThan90PlusGraceDays_AndPreservesNutritionHistory()
    {
        var (sp, users, meals, photos, _, uow) = BuildHarness(new PhotoRetentionOptions
        {
            Enabled = true,
            DryRun = false,
            GracePeriodDays = 7,
            MaxFilesPerRun = 100
        });
        await using var _ = sp;

        var freeUser = new ApplicationUser { Id = "free-1", Tier = UserTier.Free };
        var basicUser = new ApplicationUser { Id = "basic-1", Tier = UserTier.Basic };
        users.Items.AddRange([freeUser, basicUser]);

        var freeOldMealRel = CreateUserFile("free-1", "meals", "old.jpg");
        var freeGraceMealRel = CreateUserFile("free-1", "meals", "grace.jpg");
        var basicOldProgressRel = CreateUserFile("basic-1", "progress", "old_face.jpg");

        var oldDate = DateTime.UtcNow.AddDays(-98);
        var graceDate = DateTime.UtcNow.AddDays(-93);

        meals.Items.Add(new MealLog { Id = "m-old", UserId = "free-1", DishName = "Dal Chawal", TotalCalories = 420, TotalProteinGrams = 14, PhotoUri = freeOldMealRel, LoggedAt = oldDate });
        meals.Items.Add(new MealLog { Id = "m-grace", UserId = "free-1", DishName = "Poha", TotalCalories = 280, PhotoUri = freeGraceMealRel, LoggedAt = graceDate });
        photos.Items.Add(new ProgressPhoto { Id = "p-old", UserId = "basic-1", WeightKg = 74.5, PhotoUri = basicOldProgressRel, CapturedAtUtc = oldDate });

        var svc = new PhotoRetentionCleanupService(sp, sp.GetRequiredService<IOptions<StorageOptions>>(), NullLogger<PhotoRetentionCleanupService>.Instance);
        var report = await svc.RunCleanupOnceAsync();

        Assert.Equal(2, report.PurgedFiles);
        Assert.False(File.Exists(Path.Combine(_tempWebRoot, freeOldMealRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
        Assert.False(File.Exists(Path.Combine(_tempWebRoot, basicOldProgressRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(_tempWebRoot, freeGraceMealRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));

        // MealLog preserves full clinical nutrition history; ProgressPhoto preserves weight snapshot row
        var oldMeal = meals.Items.Single(m => m.Id == "m-old");
        Assert.Equal(string.Empty, oldMeal.PhotoUri);
        Assert.Equal(420, oldMeal.TotalCalories);
        Assert.Equal(14, oldMeal.TotalProteinGrams);

        var oldPhoto = photos.Items.Single(p => p.Id == "p-old");
        Assert.Equal(string.Empty, oldPhoto.PhotoUri);
        Assert.Equal(74.5, oldPhoto.WeightKg);
        Assert.True(uow.SaveCount > 0);
    }

    [Fact]
    public async Task RunCleanupOnceAsync_NeverDeletes_Premium_Admin_SuperAdmin_OrDemoAssets()
    {
        var (sp, users, meals, photos, _, _) = BuildHarness(new PhotoRetentionOptions
        {
            Enabled = true,
            DryRun = false,
            GracePeriodDays = 7,
            MaxFilesPerRun = 100
        });
        await using var _ = sp;

        users.Items.AddRange([
            new ApplicationUser { Id = "prem-1", Tier = UserTier.Premium },
            new ApplicationUser { Id = "sa-1", Role = UserRole.SuperAdmin, Tier = UserTier.SuperAdmin },
            new ApplicationUser { Id = "adm-1", Role = UserRole.Admin, Tier = UserTier.Free },
            new ApplicationUser { Id = "free-2", Tier = UserTier.Free }
        ]);

        var premRel = CreateUserFile("prem-1", "meals", "p.jpg");
        var saRel = CreateUserFile("sa-1", "progress", "sa.jpg");
        var admRel = CreateUserFile("adm-1", "meals", "a.jpg");
        var seedRel = CreateSeedFile("meals", "sample_lunch_thali.jpg");
        var ancient = DateTime.UtcNow.AddDays(-500);

        meals.Items.Add(new MealLog { Id = "m-prem", UserId = "prem-1", PhotoUri = premRel, LoggedAt = ancient });
        photos.Items.Add(new ProgressPhoto { Id = "p-sa", UserId = "sa-1", PhotoUri = saRel, CapturedAtUtc = ancient });
        meals.Items.Add(new MealLog { Id = "m-adm", UserId = "adm-1", PhotoUri = admRel, LoggedAt = ancient });
        meals.Items.Add(new MealLog { Id = "m-seed", UserId = "free-2", PhotoUri = seedRel, LoggedAt = ancient });

        var svc = new PhotoRetentionCleanupService(sp, sp.GetRequiredService<IOptions<StorageOptions>>(), NullLogger<PhotoRetentionCleanupService>.Instance);
        var report = await svc.RunCleanupOnceAsync();

        Assert.Equal(0, report.PurgedFiles);
        Assert.True(File.Exists(Path.Combine(_tempWebRoot, premRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(_tempWebRoot, saRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(_tempWebRoot, admRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(_tempWebRoot, seedRel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public async Task RunCleanupOnceAsync_DryRun_DeletesZeroFiles_AndMakesZeroDbChanges()
    {
        var (sp, users, meals, _, _, uow) = BuildHarness(new PhotoRetentionOptions
        {
            Enabled = true,
            DryRun = true,
            GracePeriodDays = 7,
            MaxFilesPerRun = 100
        });
        await using var _ = sp;

        users.Items.Add(new ApplicationUser { Id = "free-dry", Tier = UserTier.Free });
        var rel = CreateUserFile("free-dry", "meals", "dry.jpg");
        var diskPath = Path.Combine(_tempWebRoot, rel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        meals.Items.Add(new MealLog { Id = "m-dry", UserId = "free-dry", PhotoUri = rel, LoggedAt = DateTime.UtcNow.AddDays(-120) });

        var svc = new PhotoRetentionCleanupService(sp, sp.GetRequiredService<IOptions<StorageOptions>>(), NullLogger<PhotoRetentionCleanupService>.Instance);
        var report = await svc.RunCleanupOnceAsync();

        Assert.Equal(1, report.EligibleCandidates);
        Assert.Equal(0, report.PurgedFiles);
        Assert.True(File.Exists(diskPath));
        Assert.Equal(rel, meals.Items[0].PhotoUri);
        Assert.Equal(0, uow.SaveCount);
    }

    [Fact]
    public async Task RunCleanupOnceAsync_Enforces_MaxFilesPerRun_BatchCap()
    {
        var (sp, users, meals, _, _, _) = BuildHarness(new PhotoRetentionOptions
        {
            Enabled = true,
            DryRun = false,
            GracePeriodDays = 0,
            MaxFilesPerRun = 2
        });
        await using var _ = sp;

        users.Items.Add(new ApplicationUser { Id = "free-cap", Tier = UserTier.Free });
        var ancient = DateTime.UtcNow.AddDays(-120);
        for (int i = 0; i < 4; i++)
        {
            var rel = CreateUserFile("free-cap", "meals", $"cap_{i}.jpg");
            meals.Items.Add(new MealLog { Id = $"m-{i}", UserId = "free-cap", PhotoUri = rel, LoggedAt = ancient });
        }

        var svc = new PhotoRetentionCleanupService(sp, sp.GetRequiredService<IOptions<StorageOptions>>(), NullLogger<PhotoRetentionCleanupService>.Instance);
        var report = await svc.RunCleanupOnceAsync();

        Assert.Equal(2, report.PurgedFiles);
        Assert.Equal(2, meals.Items.Count(m => string.IsNullOrEmpty(m.PhotoUri)));
        Assert.Equal(2, meals.Items.Count(m => !string.IsNullOrEmpty(m.PhotoUri)));
    }

    private sealed class CountingUow : IUnitOfWork
    {
        public int SaveCount { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            SaveCount++;
            return Task.FromResult(1);
        }
    }

    private sealed class InMemoryRepo<T>(Func<T, string> idSelector) : IRepository<T> where T : class
    {
        public List<T> Items { get; } = [];

        public Task<T?> GetByIdAsync(string id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(e => idSelector(e) == id));

        public Task<List<T>> GetAllAsync(CancellationToken ct = default)
            => Task.FromResult(Items.ToList());

        public Task<List<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
            => Task.FromResult(Items.Where(predicate.Compile()).ToList());

        public Task<List<T>> FindAsync(QuerySpec<T> spec, CancellationToken ct = default)
        {
            IEnumerable<T> query = Items;
            if (spec.Filter is not null) query = query.Where(spec.Filter.Compile());
            if (spec.OrderBy is not null)
            {
                var keySelector = spec.OrderBy.Compile();
                query = spec.Descending ? query.OrderByDescending(keySelector) : query.OrderBy(keySelector);
            }
            if (spec.Skip.HasValue) query = query.Skip(spec.Skip.Value);
            if (spec.Take.HasValue) query = query.Take(spec.Take.Value);
            return Task.FromResult(query.ToList());
        }

        public Task<List<TResult>> ProjectAsync<TResult>(QuerySpec<T> spec, Expression<Func<T, TResult>> selector, CancellationToken ct = default)
        {
            IEnumerable<T> query = Items;
            if (spec.Filter is not null) query = query.Where(spec.Filter.Compile());
            if (spec.OrderBy is not null)
            {
                var keySelector = spec.OrderBy.Compile();
                query = spec.Descending ? query.OrderByDescending(keySelector) : query.OrderBy(keySelector);
            }
            if (spec.Skip.HasValue) query = query.Skip(spec.Skip.Value);
            if (spec.Take.HasValue) query = query.Take(spec.Take.Value);
            return Task.FromResult(query.Select(selector.Compile()).ToList());
        }

        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(predicate.Compile()));

        public Task<bool> AnyAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
            => Task.FromResult(Items.Any(predicate.Compile()));

        public Task<int> CountAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
            => Task.FromResult(Items.Count(predicate.Compile()));

        public Task<List<T>> FindDeletedAsync(Expression<Func<T, bool>>? predicate = null, CancellationToken ct = default)
            => Task.FromResult(new List<T>());

        public Task<List<T>> FindDeletedAsync(QuerySpec<T> spec, CancellationToken ct = default)
            => Task.FromResult(new List<T>());

        public IQueryable<T> Query() => Items.AsQueryable();

        public Task AddAsync(T entity, CancellationToken ct = default)
        {
            Items.Add(entity);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(T entity, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(string id, CancellationToken ct = default)
        {
            Items.RemoveAll(e => idSelector(e) == id);
            return Task.CompletedTask;
        }
    }
}
