using Xunit.Abstractions;
using Xunit.Sdk;

namespace CryptDrive.Tests;

/// <summary>
/// Non-destructive verification tier taxonomy enforced by <c>CodeAtlas verify-audit</c>
/// and exposed to xUnit trait filters (<c>--filter "Verification=Meaningful"</c>).
/// </summary>
public enum VerificationTier
{
    Gate,
    DomainRegression,
    AntiPatternArchive,
    AssetGenerator
}

/// <summary>
/// Anti-pattern classification for legacy tests kept active as non-destructive archives
/// while real behavioral/formal/state-machine verification replaces them.
/// </summary>
public enum TestAntiPattern
{
    AP1_SourceTextCoupling,
    AP2_MediaGeneratorInTests,
    AP3_PrivateReflectionPoking,
    AP4_WallClockSleepPolling,
    AP5_ForTestingBackdoorOnly,
    AP6_TautologicalMockOrDto
}

/// <summary>
/// Marks a test class or method as meaningful verification (Gate or DomainRegression),
/// emitting xUnit traits <c>Verification=Meaningful</c>, <c>Tier=&lt;tier&gt;</c>, and optional <c>Zone=&lt;zone&gt;</c>.
/// </summary>
[TraitDiscoverer("CryptDrive.Tests.VerificationTraitDiscoverer", "CryptDrive.Tests")]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class MeaningfulVerificationAttribute(VerificationTier tier, string zone = "") : Attribute, ITraitAttribute
{
    public VerificationTier Tier { get; } = tier;
    public string Zone { get; } = zone;
}

/// <summary>
/// Marks a legacy test class or method as an active, non-destructive anti-pattern archive
/// (still runs and must pass; excluded from anchor-coverage credit and flagged separately from meaningful tests).
/// </summary>
[TraitDiscoverer("CryptDrive.Tests.VerificationTraitDiscoverer", "CryptDrive.Tests")]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class LegacyArchiveVerificationAttribute(
    TestAntiPattern antiPattern,
    string replacedBy = "",
    string reason = "") : Attribute, ITraitAttribute
{
    public TestAntiPattern AntiPattern { get; } = antiPattern;
    public string ReplacedBy { get; } = replacedBy;
    public string Reason { get; } = reason;
}

/// <summary>
/// Emits xUnit traits for <see cref="MeaningfulVerificationAttribute"/> and <see cref="LegacyArchiveVerificationAttribute"/>.
/// </summary>
public sealed class VerificationTraitDiscoverer : ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
    {
        var ctorArgs = traitAttribute.GetConstructorArguments().ToArray();
        if (traitAttribute is IReflectionAttributeInfo reflected)
        {
            if (reflected.Attribute is MeaningfulVerificationAttribute meaningful)
            {
                var verificationValue = meaningful.Tier switch
                {
                    VerificationTier.AntiPatternArchive => "AntiPatternArchive",
                    VerificationTier.AssetGenerator => "AssetGenerator",
                    _ => "Meaningful"
                };
                yield return new("Verification", verificationValue);
                yield return new("Tier", meaningful.Tier.ToString());
                if (!string.IsNullOrWhiteSpace(meaningful.Zone))
                    yield return new("Zone", meaningful.Zone);
                yield break;
            }
            if (reflected.Attribute is LegacyArchiveVerificationAttribute archive)
            {
                yield return new("Verification", archive.AntiPattern == TestAntiPattern.AP2_MediaGeneratorInTests ? "AssetGenerator" : "AntiPatternArchive");
                yield return new("AntiPattern", archive.AntiPattern.ToString());
                yield break;
            }
        }

        if (ctorArgs.Length > 0 && ctorArgs[0] is TestAntiPattern ap)
        {
            yield return new("Verification", ap == TestAntiPattern.AP2_MediaGeneratorInTests ? "AssetGenerator" : "AntiPatternArchive");
            yield return new("AntiPattern", ap.ToString());
            yield break;
        }

        var tier = ctorArgs.Length > 0 && ctorArgs[0] is VerificationTier t ? t : VerificationTier.DomainRegression;
        yield return new("Verification", tier switch
        {
            VerificationTier.AntiPatternArchive => "AntiPatternArchive",
            VerificationTier.AssetGenerator => "AssetGenerator",
            _ => "Meaningful"
        });
        yield return new("Tier", tier.ToString());
        if (ctorArgs.Length > 1 && ctorArgs[1] is string z && !string.IsNullOrWhiteSpace(z))
            yield return new("Zone", z);
    }
}
