using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The Microsoft Store's package: how a process is told apart from the Velopack install, the Store's identifiers, and
/// no self-update in it. Nothing here asks Windows or the Store anything: the kind is set for the test's own flow.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class StorePackageTests
{
    private const string StoreFullName = "hinatamaxxx.CryptDrive_0.21.0.0_x64__5ge8cg72y6bre";
    private const string SparseFullName = "hinatamaxxx.CryptDrive_0.21.0.0_x64__q6e1yb1d0h7bc";

    [Theory]
    [InlineData(null, false, null, PackageKind.None)]
    [InlineData(null, true, null, PackageKind.None)]
    [InlineData(SparseFullName, true, null, PackageKind.Sparse)]
    [InlineData(StoreFullName, false, null, PackageKind.Store)]
    [InlineData(null, false, "store", PackageKind.Store)]
    [InlineData(null, false, " MSIX ", PackageKind.Store)]
    [InlineData(StoreFullName, false, "none", PackageKind.None)]
    [InlineData(StoreFullName, false, "velopack", PackageKind.Sparse)]
    [InlineData(StoreFullName, false, "something else", PackageKind.Store)]
    [InlineData("", false, "", PackageKind.None)]
    public void A_process_is_told_apart_by_its_identity_and_where_it_runs_from(string? fullName, bool velopack, string? overrideValue, PackageKind kind) =>
        Assert.Equal(kind, MsixPackage.Classify(fullName, velopack, overrideValue));

    [Fact]
    public void The_family_name_is_the_one_partner_center_gave_for_the_publisher()
    {
        // Windows forms the family name's second half from the publisher: it must be the reserved one.
        Assert.Equal(MsixPackage.StoreFamilyName, $"{MsixPackage.IdentityName}_{MsixPackage.PublisherId(MsixPackage.StorePublisher)}");
        Assert.Equal("hinatamaxxx.CryptDrive_5ge8cg72y6bre", MsixPackage.StoreFamilyName);
        Assert.Equal("ms-windows-store://pdp/?productid=9PDQ866BBNL0", MsixPackage.StoreProtocolLink);
        Assert.Equal("https://apps.microsoft.com/detail/9PDQ866BBNL0", MsixPackage.StoreUrl);
        Assert.Equal("FullLicense", MsixPackage.FullLicenseAddOnProductId);
        Assert.Equal("9MX7KCVV53L5", StoreLicense.EffectiveAddOnStoreId);
    }

    [Fact]
    public void The_stores_package_never_updates_itself()
    {
        MsixPackage.KindForTesting.Value = PackageKind.Store;
        try
        {
            Assert.True(MsixPackage.IsStorePackage);
            Assert.True(AppUpdater.UpdatedByStore);
        }
        finally { MsixPackage.KindForTesting.Value = null; }
        Assert.True(AppUpdater.UpdatedByStore);
    }

    [Fact]
    public void No_build_shows_the_experimental_features_unless_asked_with_the_environment_variable() =>
        Assert.Equal(Environment.GetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL") == "1", VaultCatalog.ExperimentalFeatures);

    /// <summary>
    /// The Store's manifest is the app alone: no COM server, no Explorer context menu (uploading is CryptDrive's own
    /// explorer's), and only runFullTrust among the restricted capabilities.
    /// </summary>
    [Fact]
    public void The_stores_manifest_declares_no_explorer_extension()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var manifest = File.ReadAllText(Path.Combine(folder!.FullName, "src", "CryptDrive", "StorePackage", "AppxManifest.xml"));
        var document = System.Xml.Linq.XDocument.Parse(manifest);
        var names = document.Descendants().Select(element => element.Name.LocalName).ToHashSet();
        Assert.DoesNotContain("ComServer", names);
        Assert.DoesNotContain("FileExplorerContextMenus", names);
        Assert.Contains("StartupTask", names);
        Assert.Equal(["runFullTrust"], document.Descendants().Where(element => element.Name.LocalName == "Capability").Select(element => (string?)element.Attribute("Name")));
        Assert.DoesNotContain("CryptDrive.Shell", manifest);
        Assert.DoesNotContain("rclone", manifest);
    }
}
