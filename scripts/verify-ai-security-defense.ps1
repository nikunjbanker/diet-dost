<#
 * Copyright (c) 2026 diet-dost and/or its contributors.
 * Licensed under the "GNU Affero General Public License v3.0 only" and
 * the "Server Side Public License, v 1"; you may not use this file except
 * in compliance with, at your election, the "GNU Affero General Public
 * License v3.0 only" or the "Server Side Public License, v 1".
#>
<#
.SYNOPSIS
    Automated AI-Based Development Defense & Security Best Practices Validator.
.DESCRIPTION
    Guards against vulnerabilities, anti-patterns, and supply chain threats commonly
    introduced by AI agents and LLM code generators:
    1. Supply Chain & Package Hallucination (Slopsquatting)
    2. Insecure Defaults & "Lazy AI" Workarounds (TLS bypass, wildcard CORS, fallback secrets)
    3. AI Security Disablers & Suppression Comments (@ts-ignore, eslint-disable, nosec)
    4. OWASP Top 10 for LLM Defenses (Prompt Injection delimiters, PII isolation, Quota gating)
    5. AI Agent State & Session Bleed (.agents/state, session transcripts, token dumps)
    6. Living Architecture Diagram Synchronization & Solution Alignment (Zero Documentation Drift)
    7. Living Documentation, Skill Link Integrity & Automated Change-Detection Gate
.PARAMETER Mode
    "All" scans the full repository; "Staged" scans only git staged files for pre-commit.
#>
[CmdletBinding()]
param(
    [ValidateSet("All", "Staged")]
    [string]$Mode = "All"
)

$ErrorActionPreference = "Stop"

# Resolve Repository Root
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $RepoRoot

Write-Host "========================================================================" -ForegroundColor Cyan
Write-Host "   Diet-Dost AI-Based Development Security Defense Validator" -ForegroundColor Cyan
Write-Host "   Mode: $Mode | Scope: $RepoRoot" -ForegroundColor Cyan
Write-Host "========================================================================" -ForegroundColor Cyan

$violations = [System.Collections.Generic.List[string]]::new()

# Helper: Get files to scan
function Get-FilesToScan {
    param([string[]]$Extensions)

    if ($Mode -eq "Staged") {
        $staged = git diff --cached --name-only --diff-filter=ACMR
        if (-not $staged) { return @() }
        return $staged | Where-Object {
            $ext = [System.IO.Path]::GetExtension($_)
            $Extensions -contains $ext
        } | ForEach-Object { Join-Path $RepoRoot $_ } | Where-Object { Test-Path $_ }
    } else {
        $files = Get-ChildItem -Path $RepoRoot -Recurse -File | Where-Object {
            $rel = $_.FullName.Substring($RepoRoot.Path.Length)
            -not ($rel -match "\\(bin|obj|node_modules|\.git|\.kilo|\.tempmediaStorage|\.user_uploaded|artifacts)\\") -and
            ($Extensions -contains $_.Extension)
        }
        return $files.FullName
    }
}

# -----------------------------------------------------------------------------
# Vector 1: Supply Chain & Package Hallucination (Slopsquatting)
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 1/7] Checking for Package Hallucination & Slopsquatting..." -ForegroundColor Yellow

$allowedPackagePrefixes = @(
    "Microsoft.",
    "xunit",
    "Polly",
    "Azure.",
    "OpenTelemetry.",
    "OpenAI",
    "SkiaSharp",
    "SQLitePCLRaw.",
    "FluentValidation",
    "Aspire.",
    "System.",
    "coverlet.",
    "FluentAssertions",
    "Moq",
    "MessagePack",
    "YamlDotNet",
    "QRCoder",
    "ModelContextProtocol",
    "MongoDB."
)

$csprojFiles = Get-FilesToScan -Extensions @(".csproj")
foreach ($proj in $csprojFiles) {
    [xml]$xml = Get-Content $proj
    $packageRefs = $xml.SelectNodes("//PackageReference")
    foreach ($ref in $packageRefs) {
        $pkgName = $ref.GetAttribute("Include")
        if ([string]::IsNullOrWhiteSpace($pkgName)) { continue }

        $isAllowed = $false
        foreach ($prefix in $allowedPackagePrefixes) {
            if ($pkgName.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) -or
                $pkgName.Equals($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                $isAllowed = $true
                break
            }
        }

        if (-not $isAllowed) {
            $msg = "VEC-1 Slopsquatting: Unvetted package '$pkgName' found in '$([System.IO.Path]::GetFileName($proj))'. Verify dependency legitimacy."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
        }
    }
}

if ($violations.Count -eq 0) {
    Write-Host "  ✅ All NuGet dependencies match approved and vetted registries." -ForegroundColor Green
}

# -----------------------------------------------------------------------------
# Vector 2: Insecure Defaults & "Lazy AI" Workarounds
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 2/7] Checking for Insecure Defaults & Lazy AI Workarounds..." -ForegroundColor Yellow

$sourceFiles = Get-FilesToScan -Extensions @(".cs", ".js", ".ts", ".bicep", ".json")

$insecurePatterns = @(
    @{
        Name = "TLS Verification Bypass"
        Regex = "(DangerousAcceptAnyServerCertificateValidator|ServerCertificateCustomValidationCallback\s*=|rejectUnauthorized\s*:\s*false|NODE_TLS_REJECT_UNAUTHORIZED\s*=\s*['""]?0['""]?)"
        TargetExts = @(".cs", ".js", ".ts")
    },
    @{
        Name = "Wildcard CORS Allowance"
        Regex = "(\.AllowAnyOrigin\(\)|SetIsOriginAllowed\s*\(\s*_\s*=>\s*true\s*\))"
        TargetExts = @(".cs")
    },
    @{
        Name = "Hardcoded Fallback Secret"
        Regex = "(\?\?\s*[""'](default|secret|password|123456|testkey|admin|supersecret|mysecret)[""'])"
        TargetExts = @(".cs", ".js", ".ts")
    },
    @{
        Name = "Dangerous Dynamic Eval Execution"
        Regex = "(?<![a-zA-Z0-9_])eval\s*\("
        TargetExts = @(".js", ".ts")
    }
)

foreach ($file in $sourceFiles) {
    # Skip test evaluators or scripts for dynamic eval tests
    $rel = $file.Substring($RepoRoot.Path.Length)
    if ($rel -match "\\(tests|scripts)\\") { continue }

    $lines = Get-Content $file
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $ext = [System.IO.Path]::GetExtension($file)

        foreach ($rule in $insecurePatterns) {
            if ($rule.TargetExts -contains $ext) {
                if ($line -match $rule.Regex) {
                    $msg = "VEC-2 Insecure Default: $($rule.Name) detected in $rel (Line $($i + 1)): $($line.Trim())"
                    $violations.Add($msg)
                    Write-Host "  ❌ $msg" -ForegroundColor Red
                }
            }
        }
    }
}

# Containerfile Base Image Hygiene Check
$containerFile = Join-Path $RepoRoot "Containerfile"
if (Test-Path $containerFile) {
    $cLines = Get-Content $containerFile
    for ($ci = 0; $ci -lt $cLines.Count; $ci++) {
        if ($cLines[$ci] -match "^FROM\s+mcr\.microsoft\.com\/dotnet\/(sdk|aspnet):.*preview") {
            $msg = "VEC-2 Insecure Default: Outdated preview base image tag detected in Containerfile (Line $($ci + 1)): $($cLines[$ci].Trim()). Target official release / RC images."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
        }
    }
}

# Workflow Key Vault CLI & Naming Hygiene Check
$workflowFiles = Get-FilesToScan -Extensions @(".yml", ".yaml")
foreach ($wf in $workflowFiles) {
    $wfLines = Get-Content $wf
    $wfRel = $wf.Substring($RepoRoot.Path.Length)
    for ($wi = 0; $wi -lt $wfLines.Count; $wi++) {
        $wLine = $wfLines[$wi]
        if ($wLine -match "az\s+keyvault\s+network-rule\s+(add|remove).*--vault-name") {
            $msg = "VEC-2 CLI Syntax Defect: Invalid argument '--vault-name' passed to 'az keyvault network-rule' in $wfRel (Line $($wi + 1)). Must use '--name'."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
        }
        if ($wLine -match "kvdietdost") {
            $msg = "VEC-2 Legacy Naming: Deprecated legacy Key Vault name 'kvdietdost' found in $wfRel (Line $($wi + 1)). Must use environment-isolated 'kvdost'."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
        }
    }
}

# -----------------------------------------------------------------------------
# Vector 3: AI Security Disablers & Suppression Comments
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 3/7] Checking for AI Security Disablers & Suppression Comments..." -ForegroundColor Yellow

$suppressionPatterns = @(
    @{
        Name = "TypeScript / JavaScript Compiler Suppression"
        Regex = "//\s*@(ts-ignore|ts-nocheck)"
        TargetExts = @(".js", ".ts")
    },
    @{
        Name = "Unscoped ESLint Disabler"
        Regex = "/\*\s*eslint-disable\s*\*/"
        TargetExts = @(".js", ".ts")
    },
    @{
        Name = "Secret Scanner Suppression"
        Regex = "(//\s*gitleaks:allow|//\s*nosec)"
        TargetExts = @(".cs", ".js", ".ts", ".yml", ".yaml")
    }
)

foreach ($file in $sourceFiles) {
    $rel = $file.Substring($RepoRoot.Path.Length)
    if ($rel -match "\\(tests|scripts)\\") { continue }

    $lines = Get-Content $file
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $ext = [System.IO.Path]::GetExtension($file)

        foreach ($rule in $suppressionPatterns) {
            if ($rule.TargetExts -contains $ext) {
                if ($line -match $rule.Regex) {
                    $msg = "VEC-3 Security Disabler: $($rule.Name) detected in $rel (Line $($i + 1)): $($line.Trim())"
                    $violations.Add($msg)
                    Write-Host "  ❌ $msg" -ForegroundColor Red
                }
            }
        }

        # Check #pragma warning disable without comment
        if ($ext -eq ".cs" -and $line -match "^\s*#pragma\s+warning\s+disable\s+([A-Za-z0-9_]+)") {
            $hasComment = $line.Contains("//")
            $hasPrevComment = ($i -gt 0) -and ($lines[$i - 1].Trim().StartsWith("//"))
            if (-not $hasComment -and -not $hasPrevComment) {
                $msg = "VEC-3 Pragmatic Disabler: #pragma warning disable without required justification comment in $rel (Line $($i + 1))"
                $violations.Add($msg)
                Write-Host "  ❌ $msg" -ForegroundColor Red
            }
        }
    }
}

# -----------------------------------------------------------------------------
# Vector 4: OWASP Top 10 for LLM Defenses (Prompt Shield, Content Safety & Self-Learning)
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 4/7] Checking for OWASP Top 10 for LLM Defenses & Content Safety..." -ForegroundColor Yellow

$promptShieldFile = Join-Path $RepoRoot "src\Nutrition.Infrastructure\AI\PromptShieldValidator.cs"
if (-not (Test-Path $promptShieldFile)) {
    $msg = "VEC-4 Content Safety: PromptShieldValidator.cs missing in Nutrition.Infrastructure.AI."
    $violations.Add($msg)
    Write-Host "  ❌ $msg" -ForegroundColor Red
} else {
    $shieldContent = Get-Content $promptShieldFile -Raw
    $categories = @("ViolentAndHarmfulPattern", "SexualAndExplicitPattern", "CommunalAndHatePattern", "PromptInjectionPattern", "ValidateFeedback")
    foreach ($cat in $categories) {
        if (-not ($shieldContent -match $cat)) {
            $msg = "VEC-4 Content Safety: PromptShieldValidator missing defense pattern for '$cat'."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
        }
    }
    Write-Host "  ✅ PromptShieldValidator verified across Harmful, Violent, Sexual, Communal, and Self-Learning vectors." -ForegroundColor Green
}

$aiVisionService = Join-Path $RepoRoot "src\Nutrition.Infrastructure\AI\MicrosoftAgentFoodVisionService.cs"
if (Test-Path $aiVisionService) {
    $content = Get-Content $aiVisionService -Raw
    if (-not ($content -match "\[USER_MEAL_INTAKE_DATA\]")) {
        $msg = "VEC-4 OWASP LLM01: MicrosoftAgentFoodVisionService missing [USER_MEAL_INTAKE_DATA] delimiter isolation for prompt injection defense."
        $violations.Add($msg)
        Write-Host "  ❌ $msg" -ForegroundColor Red
    } else {
        Write-Host "  ✅ Prompt injection delimiter isolation verified in MicrosoftAgentFoodVisionService." -ForegroundColor Green
    }

    if (-not ($content -match "PromptShieldValidator\.ValidateInput")) {
        $msg = "VEC-4 Content Safety: MicrosoftAgentFoodVisionService missing PromptShieldValidator.ValidateInput integration."
        $violations.Add($msg)
        Write-Host "  ❌ $msg" -ForegroundColor Red
    } else {
        Write-Host "  ✅ Pre-flight PromptShieldValidator integration verified in MicrosoftAgentFoodVisionService." -ForegroundColor Green
    }

    if (-not ($content -match "PromptShieldValidator\.ValidateFeedback")) {
        $msg = "VEC-4 Self-Learning Poisoning Defense: MicrosoftAgentFoodVisionService missing PromptShieldValidator.ValidateFeedback integration."
        $violations.Add($msg)
        Write-Host "  ❌ $msg" -ForegroundColor Red
    } else {
        Write-Host "  ✅ Continuous self-learning data poisoning guardrail verified." -ForegroundColor Green
    }
}

# Multi-LLM Provider Native Safety Configuration & Autonomous Agent Reminder Gate
$providersDir = Join-Path $RepoRoot "src\Nutrition.Infrastructure\AI\Providers"
if (Test-Path $providersDir) {
    $providerFiles = Get-ChildItem -Path $providersDir -Filter "*.cs" -File
    foreach ($providerFile in $providerFiles) {
        $pName = $providerFile.Name
        $pContent = Get-Content $providerFile.FullName -Raw
        
        # Check if class implements IAiFoodAnalysisProvider
        if ($pContent -match "IAiFoodAnalysisProvider") {
            if ($pName -eq "GoogleGeminiProvider.cs") {
                if (-not ($pContent -match "StrictSafetySettings") -or -not ($pContent -match "BLOCK_LOW_AND_ABOVE") -or -not ($pContent -match "HARM_CATEGORY_HARASSMENT")) {
                    $msg = "VEC-4 Content Safety: GoogleGeminiProvider missing StrictSafetySettings (BLOCK_LOW_AND_ABOVE) for Google AI content safety enforcement."
                    $violations.Add($msg)
                    Write-Host "  ❌ $msg" -ForegroundColor Red
                    Write-Host "     ⚠️ Content Safety Reminder: Google AI provider must declare StrictSafetySettings at BLOCK_LOW_AND_ABOVE per SECURITY.md Section 3.3." -ForegroundColor Yellow
                } else {
                    Write-Host "  ✅ Google AI StrictSafetySettings verified across harassment, hate speech, sexual, and dangerous content (BLOCK_LOW_AND_ABOVE)." -ForegroundColor Green
                }
            }
            elseif ($pName -eq "AzureOpenAiProvider.cs") {
                if (-not ($pContent -match "ContentSafetyPolicy") -and -not ($pContent -match "Azure_Content_Safety_Strict_Filtering")) {
                    $msg = "VEC-4 Content Safety: AzureOpenAiProvider missing strict ContentSafetyPolicy governance compliance declaration."
                    $violations.Add($msg)
                    Write-Host "  ❌ $msg" -ForegroundColor Red
                    Write-Host "     ⚠️ Content Safety Reminder: Azure OpenAI provider must enforce strict Azure Content Safety filtering per SECURITY.md Section 3.3." -ForegroundColor Yellow
                } else {
                    Write-Host "  ✅ Azure OpenAI Strict Content Safety policy governance verified." -ForegroundColor Green
                }
            }
            else {
                # Enforce Universal Safety Baseline & Autonomous Agent Reminder for all future LLM providers
                $hasStrictSafety = ($pContent -match "(StrictSafetySettings|ContentSafety|ContentFilter|SafetySettings|Moderation|StrictContentSafety)")
                if (-not $hasStrictSafety) {
                    $msg = "VEC-4 Content Safety: Future LLM provider '$pName' does not declare explicit strict content safety settings or content moderation controls."
                    $violations.Add($msg)
                    Write-Host "  ❌ $msg" -ForegroundColor Red
                    Write-Host "     ⚠️ Content Safety Governance Alert: LLM provider '$pName' does not declare explicit strict content safety settings. Per SECURITY.md Section 3.3 and OWASP Top 10 for LLM, all LLM providers must enforce strict content moderation (equivalent to Google AI BLOCK_LOW_AND_ABOVE / Azure Strict Filters). Please configure provider-level safety settings before submitting." -ForegroundColor Yellow
                } else {
                    Write-Host "  ✅ Future LLM provider '$pName' strict content safety configuration verified." -ForegroundColor Green
                }
            }
        }
    }
}

# -----------------------------------------------------------------------------
# Vector 5: Leaked AI Agent State & Session Bleed
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 5/7] Checking for Leaked AI Agent State & Session Bleed..." -ForegroundColor Yellow

if ($Mode -eq "Staged") {
    $stagedFiles = git diff --cached --name-only --diff-filter=ACMR
    foreach ($staged in $stagedFiles) {
        if ($staged -match "^\.agents/state/.*\.json$" -or
            $staged -match "^\.gemini/" -or
            $staged -match "\.system_generated/" -or
            $staged -match "transcript(_full)?\.jsonl$") {
            $msg = "VEC-5 Agent Artifact Bleed: Staged AI internal session/transcript artifact '$staged' detected. Do not commit agent runtime artifacts."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
        }
    }
} else {
    $trackedArtifacts = git ls-files | Where-Object {
        $_ -match "^\.gemini/" -or $_ -match "transcript(_full)?\.jsonl$"
    }
    foreach ($tracked in $trackedArtifacts) {
        $msg = "VEC-5 Agent Artifact Bleed: Committed AI internal artifact '$tracked' detected in git index."
        $violations.Add($msg)
        Write-Host "  ❌ $msg" -ForegroundColor Red
    }
}

# -----------------------------------------------------------------------------
# Vector 6: Living Architecture Diagram Synchronization & Solution Alignment
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 6/7] Checking Architecture Diagram Alignment & Documentation Sync..." -ForegroundColor Yellow
$diagramSyncScript = Join-Path $PSScriptRoot "sync-architecture-diagrams.ps1"
if (Test-Path $diagramSyncScript) {
    & pwsh -File $diagramSyncScript -Verify
    if ($LASTEXITCODE -ne 0) {
        $msg = "VEC-6 Diagram Drift: Architecture diagrams in docs/architecture/diagrams/*.mermaid have drifted from solution or documentation. Run 'pwsh -File scripts/sync-architecture-diagrams.ps1 -Sync'."
        $violations.Add($msg)
        Write-Host "  ❌ $msg" -ForegroundColor Red
    } else {
        Write-Host "  ✅ All architecture diagrams verified syntactically valid and 100% aligned with solution." -ForegroundColor Green
    }
}

# -----------------------------------------------------------------------------
# Vector 7: Living Documentation, Skill Link Integrity & Change-Detection Gate
# -----------------------------------------------------------------------------
Write-Host "`n[Vector 7/7] Checking Living Documentation, Skill Link Integrity & Change-Detection Gate..." -ForegroundColor Yellow

# Part A: Markdown Link & Local File Reference Integrity
$docsRoots = @(
    (Join-Path $RepoRoot "docs\sdd"),
    (Join-Path $RepoRoot "docs\cft"),
    (Join-Path $RepoRoot ".agents\skills"),
    (Join-Path $RepoRoot ".agents\rules")
)

$markdownLinkRegex = '\[([^\]]+)\]\(([^)]+)\)'
$deadLinksCount = 0

foreach ($d in $docsRoots) {
    if (-not (Test-Path $d)) { continue }
    $mdFiles = Get-ChildItem -Path $d -Filter "*.md" -Recurse -File | Where-Object {
        $_.FullName -notmatch "\\(bin|obj|\.kilo)\\"
    }

    foreach ($file in $mdFiles) {
        $raw = Get-Content $file.FullName -Raw
        $matches = [regex]::Matches($raw, $markdownLinkRegex)
        $docDir = $file.DirectoryName

        foreach ($m in $matches) {
            $target = $m.Groups[2].Value.Trim()
            if ($target -match "^(https?://|mailto:|#)") { continue }

            $targetClean = ($target -split "#")[0].Trim()
            if ([string]::IsNullOrWhiteSpace($targetClean)) { continue }
            if ($targetClean -match "\.(db|sqlite)$") { continue }

            if ($targetClean -match "^file:///") {
                $cleanPath = $targetClean.Substring(8).Replace('/', [System.IO.Path]::DirectorySeparatorChar)
                $unescaped = [System.Uri]::UnescapeDataString($cleanPath)
                $idx = $unescaped.IndexOf("diet-dost" + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)
                if ($idx -ge 0) {
                    $relFromRepo = $unescaped.Substring($idx + 10)
                    $resolved = [System.IO.Path]::GetFullPath((Join-Path $RepoRoot.Path $relFromRepo))
                } else {
                    $resolved = [System.IO.Path]::GetFullPath($unescaped)
                }
            } else {
                $resolved = [System.IO.Path]::GetFullPath((Join-Path $docDir $targetClean.Replace('/', [System.IO.Path]::DirectorySeparatorChar)))
            }

            if (-not (Test-Path $resolved)) {
                $relDoc = $file.FullName.Substring($RepoRoot.Path.Length).TrimStart('\', '/')
                $msg = "VEC-7 Dead Link: Broken link '$target' in '$relDoc' (resolved: '$resolved') does not exist."
                $violations.Add($msg)
                Write-Host "  ❌ $msg" -ForegroundColor Red
                $deadLinksCount++
            }
        }
    }
}

if ($deadLinksCount -eq 0) {
    Write-Host "  ✅ All local file references and markdown links in SDDs, CFTs, and skills resolve cleanly." -ForegroundColor Green
}

# Part B: Stale Un-Scoped Bicep References
$legacyBicepRegex = '(?<!dev/|prod/|staging/|\{env\}/|<env>/)infra/(infra|app)\.bicep'
$staleBicepFound = 0
foreach ($d in $docsRoots) {
    if (-not (Test-Path $d)) { continue }
    $mdFiles = Get-ChildItem -Path $d -Filter "*.md" -Recurse -File | Where-Object {
        $_.Name -notmatch "(dev-ops_improvement_report|archive)"
    }
    foreach ($file in $mdFiles) {
        $raw = Get-Content $file.FullName -Raw
        if ($raw -match $legacyBicepRegex) {
            $relDoc = $file.FullName.Substring($RepoRoot.Path.Length).TrimStart('\', '/')
            $msg = "VEC-7 Stale Bicep Path: Un-scoped 'infra/infra.bicep' or 'infra/app.bicep' found in '$relDoc'. Must specify environment path ('infra/<env>/')."
            $violations.Add($msg)
            Write-Host "  ❌ $msg" -ForegroundColor Red
            $staleBicepFound++
        }
    }
}
if ($staleBicepFound -eq 0) {
    Write-Host "  ✅ Zero un-scoped legacy Bicep paths detected across living documentation." -ForegroundColor Green
}

# Part C: Automated Subsystem Change-Detection & Living Synchronization Gate
$changedFiles = @()
if ($Mode -eq "Staged") {
    $changedFiles = @(git diff --cached --name-only --diff-filter=ACMR 2>$null)
} else {
    $branchDiff = @(git diff origin/main...HEAD --name-only 2>$null)
    $workingDiff = @(git diff --name-only 2>$null)
    $stagedDiff = @(git diff --cached --name-only 2>$null)
    $untracked = @(git ls-files --others --exclude-standard 2>$null)
    $changedFiles = @($branchDiff; $workingDiff; $stagedDiff; $untracked) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique
}

if ($changedFiles.Count -gt 0) {
    $subsystemRules = @(
        @{
            Name = "Infrastructure & Cloud Deployment"
            TriggerRegex = "^infra/"
            RequiredAny = @(
                "docs/sdd/05_devops_and_infrastructure.md",
                ".agents/skills/diet-dost-azure-deployment/",
                "docs/cft/cft_azure_cloud_deployment_aca.md",
                "docs/adr/devops/"
            )
        },
        @{
            Name = "Presentation & Web UI"
            TriggerRegex = "^(src/Nutrition\.Presentation/|src/Nutrition\.WebGateway/wwwroot/)"
            RequiredAny = @(
                "docs/sdd/03_presentation_layer.md",
                ".agents/skills/design-system-enforcer/",
                ".agents/skills/diet-dost-clean-architecture/",
                "docs/cft/cft_web_bff_and_clean_architecture.md",
                "docs/cft/cft_responsive_web_and_tablet.md",
                "docs/adr/presentation/"
            )
        },
        @{
            Name = "Application & CQRS Architecture"
            TriggerRegex = "^src/Nutrition\.Application/"
            RequiredAny = @(
                "docs/sdd/02_solution_architecture.md",
                ".agents/skills/diet-dost-clean-architecture/",
                "docs/cft/cft_web_bff_and_clean_architecture.md",
                "docs/adr/architecture/"
            )
        },
        @{
            Name = "Security & AI Governance"
            TriggerRegex = "^src/Nutrition\.Infrastructure/AI/"
            RequiredAny = @(
                "docs/sdd/11_ai_in_sdlc_and_agentic_workflows_architecture.md",
                "docs/sdd/04_security_and_compliance.md",
                "SECURITY.md",
                ".agents/skills/diet-dost-user-management-security/",
                "docs/adr/security/"
            )
        },
        @{
            Name = "Domain & Clinical Nutrition"
            TriggerRegex = "^src/Nutrition\.Domain/"
            RequiredAny = @(
                "docs/sdd/01_clinical_dietetics_and_nutrition_science.md",
                "docs/sdd/02_solution_architecture.md",
                ".agents/skills/indian-diet-calorie-tracker/",
                "docs/adr/architecture/"
            )
        }
    )

    foreach ($rule in $subsystemRules) {
        $triggers = $changedFiles | Where-Object { $_ -match $rule.TriggerRegex }
        if ($triggers.Count -gt 0) {
            $hasDocSync = $false
            foreach ($req in $rule.RequiredAny) {
                if ($changedFiles | Where-Object { $_.Replace('\', '/') -like "*$req*" }) {
                    $hasDocSync = $true
                    break
                }
            }

            if (-not $hasDocSync) {
                $msg = "VEC-7 Living Sync Gate Failure: Code in '$($rule.Name)' was modified ($($triggers.Count) file(s): $($triggers[0])...) without updating corresponding living documentation or skill ($($rule.RequiredAny -join ', ')). Living synchronization mandate violated."
                $violations.Add($msg)
                Write-Host "  ❌ $msg" -ForegroundColor Red
            } else {
                Write-Host "  ✅ Subsystem '$($rule.Name)' modifications matched with living documentation & skill synchronization." -ForegroundColor Green
            }
        }
    }
}

# -----------------------------------------------------------------------------
# Final Verdict
# -----------------------------------------------------------------------------
Pop-Location

Write-Host "`n========================================================================" -ForegroundColor Cyan
if ($violations.Count -gt 0) {
    Write-Host "  ❌ VERDICT: AI SECURITY DEFENSE VIOLATIONS DETECTED ($($violations.Count) issue(s))" -ForegroundColor Red
    Write-Host "========================================================================" -ForegroundColor Cyan
    exit 1
} else {
    Write-Host "  ✅ VERDICT: ALL AI SECURITY DEFENSE VECTORS PASSED CLEANLY" -ForegroundColor Green
    Write-Host "========================================================================" -ForegroundColor Cyan
    exit 0
}
