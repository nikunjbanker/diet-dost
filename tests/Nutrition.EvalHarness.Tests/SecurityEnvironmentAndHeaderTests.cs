/*
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
 */
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Nutrition.WebGateway.Middleware;
using Xunit;

namespace Nutrition.EvalHarness.Tests;

public class SecurityEnvironmentAndHeaderTests
{
    private class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Nutrition.WebGateway";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public async Task HostGating_Production_PermitsDevDietDostIn()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("dev.diet-dost.in");
        context.Request.Path = "/api/test";

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task HostGating_Production_PermitsDietDostIn()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("diet-dost.in");
        context.Request.Path = "/api/test";

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("evil.attacker.com")]
    [InlineData("app-dietdost-web.azurecontainerapps.io")]
    [InlineData("unauthorized.diet-dost.in")]
    [InlineData("192.168.1.100")]
    public async Task HostGating_Production_BlocksUnauthorizedHost_With403Forbidden(string unauthorizedHost)
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(unauthorizedHost);
        context.Request.Path = "/api/test";
        var memStream = new MemoryStream();
        context.Response.Body = memStream;

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal("application/json", context.Response.ContentType);

        memStream.Position = 0;
        using var reader = new StreamReader(memStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        Assert.Contains("ForbiddenHost", body);
        Assert.Contains("dev.diet-dost.in", body);
    }

    [Fact]
    public async Task HostGating_Production_AllowsAzureContainerAppsHost_WhenDemoUsersEnabled()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:AllowDemoUsers"] = "true"
            })
            .Build();

        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env, config);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("app-dietdost-web.internal.azurecontainerapps.io");
        context.Request.Path = "/api/test";

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task HostGating_Production_BlocksOtherUnauthorizedHosts_EvenWhenDemoUsersEnabled()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:AllowDemoUsers"] = "true"
            })
            .Build();

        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env, config);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("evil.attacker.com");
        context.Request.Path = "/api/test";
        var memStream = new MemoryStream();
        context.Response.Body = memStream;

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal("application/json", context.Response.ContentType);
    }

    [Fact]
    public async Task HostGating_Production_AllowsHealthProbes_FromAnyHost()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("10.0.0.5");
        context.Request.Path = "/health";

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task HostGating_Development_AllowsAnyHost()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Development };
        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env);

        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("any-host.local");
        context.Request.Path = "/api/test";

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task SecurityHeaders_AppendsAllOwaspTop10Headers()
    {
        var middleware = new SecurityHeadersMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext();
        await middleware.InvokeAsync(context);

        Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions);
        Assert.Equal("DENY", context.Response.Headers.XFrameOptions);
        Assert.Equal("strict-origin-when-cross-origin", context.Response.Headers["Referrer-Policy"]);
        Assert.Contains("geolocation=(self)", context.Response.Headers["Permissions-Policy"].ToString());
        Assert.Contains("camera=(self)", context.Response.Headers["Permissions-Policy"].ToString());
        Assert.Contains("microphone=()", context.Response.Headers["Permissions-Policy"].ToString());
        Assert.Contains("default-src 'self'", context.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.Contains("dev.diet-dost.in", context.Response.Headers.ContentSecurityPolicy.ToString());
    }

    [Fact]
    public void DeploymentWorkflows_MustBeStrictlyRestrictedToNikunjBanker()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var appWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-app-deploy.yml");
        var infraWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-infra-deploy.yml");

        Assert.True(File.Exists(appWorkflowPath), $"Expected workflow file at {appWorkflowPath}");
        Assert.True(File.Exists(infraWorkflowPath), $"Expected workflow file at {infraWorkflowPath}");

        var appContent = File.ReadAllText(appWorkflowPath);
        var infraContent = File.ReadAllText(infraWorkflowPath);

        Assert.Contains("github.actor == 'nikunjbanker'", appContent);
        Assert.Contains("github.actor == 'nikunjbanker'", infraContent);
    }

    [Fact]
    public void CodeOwners_MustStrictlyProtectWorkflowsDirectory()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var codeownersPath = Path.Combine(repoRoot, ".github", "CODEOWNERS");

        Assert.True(File.Exists(codeownersPath), $"Expected CODEOWNERS file at {codeownersPath}");

        var codeownersContent = File.ReadAllText(codeownersPath);

        Assert.Contains("/.github/   @nikunjbanker", codeownersContent);
        Assert.Contains("/.github/workflows/                             @nikunjbanker", codeownersContent);
        Assert.Contains("/.github/workflows/azure-app-deploy.yml         @nikunjbanker", codeownersContent);
        Assert.Contains("/.github/workflows/azure-infra-deploy.yml        @nikunjbanker", codeownersContent);
        Assert.Contains("/.github/workflows/security-scan.yml             @nikunjbanker", codeownersContent);
        Assert.Contains("/.github/workflows/quality-test-gate.yml         @nikunjbanker", codeownersContent);
        Assert.Contains("* @nikunjbanker", codeownersContent);
    }

    [Fact]
    public void SecretAndEnvironmentVariableGovernance_MustBeStrictlyRestrictedToNikunjBanker()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var appWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-app-deploy.yml");
        var infraWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-infra-deploy.yml");
        var agentsMdPath = Path.Combine(repoRoot, "AGENTS.md");

        Assert.True(File.Exists(appWorkflowPath), $"Expected workflow file at {appWorkflowPath}");
        Assert.True(File.Exists(infraWorkflowPath), $"Expected workflow file at {infraWorkflowPath}");
        Assert.True(File.Exists(agentsMdPath), $"Expected AGENTS.md at {agentsMdPath}");

        var appContent = File.ReadAllText(appWorkflowPath);
        var infraContent = File.ReadAllText(infraWorkflowPath);
        var agentsContent = File.ReadAllText(agentsMdPath);

        // Authoritative job-level actor guard asserting @nikunjbanker across all deployment pipelines
        Assert.Contains("github.actor == 'nikunjbanker'", appContent);
        Assert.Contains("github.actor == 'nikunjbanker'", infraContent);

        // AGENTS.md rule 17 governance assertion
        Assert.Contains("Mandatory Secret & Environment Variable Governance Rule (Sole Authority: @nikunjbanker)", agentsContent);
        Assert.Contains("Strictly and exclusively `@nikunjbanker`", agentsContent);
    }

    [Fact]
    public void DeploymentWorkflows_MustGateOnSecurityScan_AndPinActionCommitHashes()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var appWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-app-deploy.yml");
        var infraWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-infra-deploy.yml");
        var secScanWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "security-scan.yml");

        Assert.True(File.Exists(appWorkflowPath), $"Expected workflow file at {appWorkflowPath}");
        Assert.True(File.Exists(infraWorkflowPath), $"Expected workflow file at {infraWorkflowPath}");
        Assert.True(File.Exists(secScanWorkflowPath), $"Expected workflow file at {secScanWorkflowPath}");

        var appContent = File.ReadAllText(appWorkflowPath);
        var infraContent = File.ReadAllText(infraWorkflowPath);
        var secScanContent = File.ReadAllText(secScanWorkflowPath);

        // Pre-deployment and pre-provisioning security-scan gating assertion
        Assert.Contains("uses: ./.github/workflows/security-scan.yml", appContent);
        Assert.Contains("pre-deployment-security-scan", appContent);
        Assert.Contains("uses: ./.github/workflows/security-scan.yml", infraContent);
        Assert.Contains("pre-provisioning-security-scan", infraContent);

        // Security gate summary PR comment assertion
        Assert.Contains("gh pr comment", secScanContent);
        Assert.Contains("pull-requests: write", secScanContent);

        // Supply chain security assertion: All actions in security-scan must be pinned to 40-character commit SHAs
        Assert.Contains("actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1", secScanContent);
        Assert.Contains("actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68", secScanContent);
        Assert.Contains("github/codeql-action/upload-sarif@24c54180a607b1449ed407dd24f251e4e9147c8d", secScanContent);
        Assert.Contains("TRIVY_VERSION=", secScanContent);
        Assert.Contains("trivy fs", secScanContent);
        Assert.Contains("bridgecrewio/checkov-action@b406dfe80a3d33640d5b5deb4341f2475cc016a0", secScanContent);
        Assert.Contains("soft_fail: false", secScanContent);
        Assert.Contains("Execute SecurityCodeScan Analysis (All Projects)", secScanContent);

        // AGENTS.md Rule 18 governance assertion
        var agentsMdPath = Path.Combine(repoRoot, "AGENTS.md");
        Assert.True(File.Exists(agentsMdPath));
        var agentsContent = File.ReadAllText(agentsMdPath);
        Assert.Contains("Immutable Security-Scan Pipeline & Mandatory Pre-Execution Security Gating Rule", agentsContent);
        Assert.Contains("PERMANENT AND IMMUTABLE", agentsContent);
    }

    [Fact]
    public void DeploymentWorkflows_MustGateOnQualityTestGates_AndEnforceThresholds()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var appWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-app-deploy.yml");
        var infraWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "azure-infra-deploy.yml");
        var qualityWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "quality-test-gate.yml");

        Assert.True(File.Exists(appWorkflowPath), $"Expected workflow file at {appWorkflowPath}");
        Assert.True(File.Exists(infraWorkflowPath), $"Expected workflow file at {infraWorkflowPath}");
        Assert.True(File.Exists(qualityWorkflowPath), $"Expected workflow file at {qualityWorkflowPath}");

        var appContent = File.ReadAllText(appWorkflowPath);
        var infraContent = File.ReadAllText(infraWorkflowPath);
        var qualityContent = File.ReadAllText(qualityWorkflowPath);

        // Pre-deployment and pre-provisioning quality-test-gate gating assertion
        Assert.Contains("uses: ./.github/workflows/quality-test-gate.yml", appContent);
        Assert.Contains("pre-deployment-quality-gate", appContent);
        Assert.Contains("uses: ./.github/workflows/quality-test-gate.yml", infraContent);
        Assert.Contains("pre-provisioning-quality-gate", infraContent);

        // Quality gate thresholds assertion across all 4 tiers:
        // Unit: 44% (Line Coverage), Integration: 40% (Line Coverage), System: 75% (Pass Rate), E2E: 70% (Pass Rate)
        Assert.Contains("UNIT_TEST_THRESHOLD: 44", qualityContent);
        Assert.Contains("INTEGRATION_TEST_THRESHOLD: 40", qualityContent);
        Assert.Contains("SYSTEM_TEST_THRESHOLD: 75", qualityContent);
        Assert.Contains("E2E_TEST_THRESHOLD: 70", qualityContent);

        // Multi-tier job definitions
        Assert.Contains("unit-tests:", qualityContent);
        Assert.Contains("integration-tests:", qualityContent);
        Assert.Contains("system-tests:", qualityContent);
        Assert.Contains("e2e-tests:", qualityContent);
        Assert.Contains("quality-gate-summary:", qualityContent);

        // Automated PR commenting and failure blocking
        Assert.Contains("gh pr comment", qualityContent);
        Assert.Contains("exit 1", qualityContent);

        // Supply chain security assertion: All actions in quality-test-gate must be pinned to 40-character commit SHAs
        Assert.Contains("actions/checkout@11bd71901bbe5b1630ceea73d27597364c9af683", qualityContent);
        Assert.Contains("actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68", qualityContent);

        // AGENTS.md Rule 23 governance assertion
        var agentsMdPath = Path.Combine(repoRoot, "AGENTS.md");
        Assert.True(File.Exists(agentsMdPath));
        var agentsContent = File.ReadAllText(agentsMdPath);
        Assert.Contains("Mandatory Pre-Deployment Quality & Multi-Tier Test Gating Rule", agentsContent);
        Assert.Contains("PERMANENT AND MANDATORY", agentsContent);
        Assert.Contains("minimum 44% code line coverage threshold", agentsContent);
        Assert.Contains("minimum 40% code line coverage threshold", agentsContent);
        Assert.Contains("minimum 75% threshold", agentsContent);
        Assert.Contains("minimum 70% threshold", agentsContent);
    }

    [Fact]
    public async Task HostGating_Production_AllowsAzureWebsites_OnlyWhenDemoUsersEnabled()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var demoConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Security:AllowDemoUsers"] = "true" })
            .Build();

        var demoMiddleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env, demoConfig);

        var ctxAllowed = new DefaultHttpContext();
        ctxAllowed.Request.Host = new HostString("app-dietdost-web-dev.azurewebsites.net");
        ctxAllowed.Request.Path = "/api/test";
        await demoMiddleware.InvokeAsync(ctxAllowed);
        Assert.Equal(StatusCodes.Status200OK, ctxAllowed.Response.StatusCode);

        var prodMiddleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env);

        var ctxBlocked = new DefaultHttpContext();
        ctxBlocked.Request.Host = new HostString("app-dietdost-web-dev.azurewebsites.net");
        ctxBlocked.Request.Path = "/api/test";
        ctxBlocked.Response.Body = new MemoryStream();
        await prodMiddleware.InvokeAsync(ctxBlocked);
        Assert.Equal(StatusCodes.Status403Forbidden, ctxBlocked.Response.StatusCode);
    }

    [Fact]
    public async Task HostGating_Production_Enforces_OriginVerifySecret_WhenConfigured()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:AllowDemoUsers"] = "true",
                ["Security:OriginVerifySecret"] = "s3cr3t-edge-origin-verify-value-32chars"
            })
            .Build();

        var middleware = new HostGatingMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, env, config);

        // Missing header blocked
        var ctxMissing = new DefaultHttpContext();
        ctxMissing.Request.Host = new HostString("dev.diet-dost.in");
        ctxMissing.Request.Path = "/api/test";
        ctxMissing.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctxMissing);
        Assert.Equal(StatusCodes.Status403Forbidden, ctxMissing.Response.StatusCode);

        // Wrong header blocked
        var ctxWrong = new DefaultHttpContext();
        ctxWrong.Request.Host = new HostString("dev.diet-dost.in");
        ctxWrong.Request.Path = "/api/test";
        ctxWrong.Request.Headers["X-Origin-Verify"] = "wrong-secret";
        ctxWrong.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(ctxWrong);
        Assert.Equal(StatusCodes.Status403Forbidden, ctxWrong.Response.StatusCode);

        // Matching header allowed
        var ctxValid = new DefaultHttpContext();
        ctxValid.Request.Host = new HostString("dev.diet-dost.in");
        ctxValid.Request.Path = "/api/test";
        ctxValid.Request.Headers["X-Origin-Verify"] = "s3cr3t-edge-origin-verify-value-32chars";
        await middleware.InvokeAsync(ctxValid);
        Assert.Equal(StatusCodes.Status200OK, ctxValid.Response.StatusCode);

        // Health probe exempt
        var ctxHealth = new DefaultHttpContext();
        ctxHealth.Request.Host = new HostString("10.0.0.5");
        ctxHealth.Request.Path = "/healthz";
        await middleware.InvokeAsync(ctxHealth);
        Assert.Equal(StatusCodes.Status200OK, ctxHealth.Response.StatusCode);
    }

    [Fact]
    public void ValidateRequiredDeployedSecrets_FailsClosed_WhenSuperAdminPasswordMissing_InProduction()
    {
        var env = new TestHostEnvironment { EnvironmentName = Environments.Production };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "A_Very_Strong_Random_Test_Key_At_Least_32_Bytes_Long!",
                ["Auth:SuperAdminEmail"] = "admin@example.com"
            })
            .Build();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            Nutrition.WebGateway.Extensions.ConfigurationExtensions.ValidateRequiredDeployedSecrets(config, env));
        Assert.Contains("Auth:SuperAdminPassword", ex.Message);
    }
}

