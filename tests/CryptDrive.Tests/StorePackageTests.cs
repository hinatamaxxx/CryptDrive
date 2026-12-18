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

    [Fact]
    public void The_stores_manifest_declares_explorer_application_and_assets()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var manifestPath = Path.Combine(folder!.FullName, "src", "CryptDrive", "StorePackage", "AppxManifest.xml");
        var document = System.Xml.Linq.XDocument.Load(manifestPath);
        var apps = document.Descendants().Where(element => element.Name.LocalName == "Application").ToList();
        Assert.Equal(2, apps.Count);
        Assert.Contains(apps, app => (string?)app.Attribute("Id") == "CryptDrive");
        var explorer = Assert.Single(apps, app => (string?)app.Attribute("Id") == "Explorer");
        Assert.Equal("CryptDrive.exe", (string?)explorer.Attribute("Executable"));
        Assert.Equal("Windows.FullTrustApplication", (string?)explorer.Attribute("EntryPoint"));
        Assert.Equal("explore", (string?)explorer.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Parameters"));
        var visual = Assert.Single(explorer.Elements(), element => element.Name.LocalName == "VisualElements");
        Assert.Equal(@"Assets\ExplorerSquare44x44Logo.png", (string?)visual.Attribute("Square44x44Logo"));
        Assert.Equal(@"Assets\ExplorerSquare150x150Logo.png", (string?)visual.Attribute("Square150x150Logo"));
        var tile = Assert.Single(visual.Elements(), element => element.Name.LocalName == "DefaultTile");
        Assert.Equal(@"Assets\ExplorerSquare71x71Logo.png", (string?)tile.Attribute("Square71x71Logo"));

        var assets = Path.Combine(folder.FullName, "src", "CryptDrive", "StorePackage", "Assets");
        Assert.NotEmpty(Directory.GetFiles(assets, "ExplorerSquare44x44Logo.targetsize-*.png"));
        Assert.NotEmpty(Directory.GetFiles(assets, "ExplorerSquare44x44Logo.scale-*.png"));
        Assert.NotEmpty(Directory.GetFiles(assets, "ExplorerSquare71x71Logo.scale-*.png"));
        Assert.NotEmpty(Directory.GetFiles(assets, "ExplorerSquare150x150Logo.scale-*.png"));
    }

    [Fact]
    public void WindowIdentity_sets_relaunch_properties_when_unpackaged_and_packaged_app_ids_in_store_mode()
    {
        Assert.Equal(WindowIdentity.Settings, WindowIdentity.EffectiveId(WindowIdentity.Settings));
        Assert.Equal(WindowIdentity.Explorer, WindowIdentity.EffectiveId(WindowIdentity.Explorer));

        MsixPackage.KindForTesting.Value = PackageKind.Store;
        try
        {
            Assert.Equal($"{MsixPackage.StoreFamilyName}!CryptDrive", WindowIdentity.EffectiveId(WindowIdentity.Settings));
            Assert.Equal($"{MsixPackage.StoreFamilyName}!Explorer", WindowIdentity.EffectiveId(WindowIdentity.Explorer));
        }
        finally { MsixPackage.KindForTesting.Value = null; }

        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var exe = Environment.ProcessPath!;
                // Unpackaged Explorer window: sets ID + RelaunchCommand/Icon/DisplayName.
                var explorerWindow = new System.Windows.Window { Width = 1, Height = 1, ShowInTaskbar = false };
                try
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(explorerWindow).EnsureHandle();
                    Assert.True(WindowIdentity.Set(handle, WindowIdentity.Explorer));
                    Assert.Equal(WindowIdentity.Explorer, WindowIdentity.GetProperty(handle, 5));
                    Assert.Equal($"\"{exe}\" explore", WindowIdentity.GetProperty(handle, 2));
                    Assert.Equal($"{AppIcon.ExplorerIconFile},0", WindowIdentity.GetProperty(handle, 3));
                    Assert.True(File.Exists(AppIcon.ExplorerIconFile));
                    Assert.Equal(CryptDrive.Localization.Loc.T("CryptDrive エクスプローラー"), WindowIdentity.GetProperty(handle, 4));
                    WindowIdentity.Clear(handle);
                    Assert.Null(WindowIdentity.GetProperty(handle, 2));
                    Assert.Null(WindowIdentity.GetProperty(handle, 3));
                    Assert.Null(WindowIdentity.GetProperty(handle, 4));
                    Assert.Null(WindowIdentity.GetProperty(handle, 5));
                }
                finally { explorerWindow.Close(); }

                // Unpackaged Settings window: sets ID + RelaunchCommand/Icon/DisplayName.
                var settingsWindow = new System.Windows.Window { Width = 1, Height = 1, ShowInTaskbar = false };
                try
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(settingsWindow).EnsureHandle();
                    Assert.True(WindowIdentity.Set(handle, WindowIdentity.Settings));
                    Assert.Equal(WindowIdentity.Settings, WindowIdentity.GetProperty(handle, 5));
                    Assert.Equal($"\"{exe}\" settings", WindowIdentity.GetProperty(handle, 2));
                    Assert.Equal($"{AppIcon.IconFile},0", WindowIdentity.GetProperty(handle, 3));
                    Assert.True(File.Exists(AppIcon.IconFile));
                    Assert.Equal("CryptDrive", WindowIdentity.GetProperty(handle, 4));
                }
                finally { settingsWindow.Close(); }

                // Store MSIX mode: writes PackageFamilyName!Explorer only (manifest provides icon & launch params).
                MsixPackage.KindForTesting.Value = PackageKind.Store;
                var packagedWindow = new System.Windows.Window { Width = 1, Height = 1, ShowInTaskbar = false };
                try
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(packagedWindow).EnsureHandle();
                    Assert.True(WindowIdentity.Set(handle, WindowIdentity.Explorer));
                    Assert.Equal($"{MsixPackage.StoreFamilyName}!Explorer", WindowIdentity.GetProperty(handle, 5));
                    Assert.Null(WindowIdentity.GetProperty(handle, 2));
                    Assert.Null(WindowIdentity.GetProperty(handle, 3));
                    Assert.Null(WindowIdentity.GetProperty(handle, 4));
                }
                finally
                {
                    packagedWindow.Close();
                    MsixPackage.KindForTesting.Value = null;
                }
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
