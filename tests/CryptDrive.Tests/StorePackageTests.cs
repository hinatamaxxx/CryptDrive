using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The Microsoft Store's package: how a process is told apart from the Velopack install, the Store's identifiers, and
/// no self-update in it, and how the full license is read. Nothing here asks the Store anything: the kind is set for the
/// test's own flow.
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
        var cryptDrive = Assert.Single(apps, app => (string?)app.Attribute("Id") == "CryptDrive");
        Assert.Equal("CryptDrive.exe", (string?)cryptDrive.Attribute("Executable"));
        Assert.Equal("Windows.FullTrustApplication", (string?)cryptDrive.Attribute("EntryPoint"));
        Assert.Equal("gui", (string?)cryptDrive.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Parameters"));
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

    // IUnknown/IInspectable slots, then the interface's own (WinRt.FirstMethod = 6).
    private const int First = 6, Current = 6, HasCurrent = 7, MoveNext = 8, GetManySlot = 9;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetIidsCall(nint self, out uint count, out nint iids);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetManyCall(nint self, uint capacity, [Out] nint[]? items, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetManyWithoutCountCall(nint self, uint capacity, [Out] nint[] items, nint count);

    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * nint.Size));

    /// <summary>How many references are left (an AddRef and its Release, which says the count).</summary>
    private static int References(nint instance)
    {
        Marshal.AddRef(instance);
        return Marshal.Release(instance);
    }

    [Fact]
    public void The_string_iterable_answers_the_inspectable_and_agile_interfaces_and_is_freed_with_its_last_reference()
    {
        var iterable = WinRtStringIterable.Create("Durable");
        var iterator = WinRt.CallForPointer(iterable, First, "First");
        foreach (var (instance, own, other, name) in new[]
        {
            (iterable, WinRtStringIterable.Iterable, WinRtStringIterable.Iterator, "Windows.Foundation.Collections.IIterable`1<String>"),
            (iterator, WinRtStringIterable.Iterator, WinRtStringIterable.Iterable, "Windows.Foundation.Collections.IIterator`1<String>")
        })
        {
            foreach (var iid in new[] { WinRt.IUnknown, WinRt.IInspectable, WinRt.IAgileObject, own })
            {
                Assert.Equal(0, Marshal.QueryInterface(instance, in iid, out var same));
                Assert.Equal(instance, same);
                Assert.Equal(2, References(instance));
                Assert.Equal(1, Marshal.Release(same));
            }
            Assert.Equal(unchecked((int)0x80004002), Marshal.QueryInterface(instance, in other, out var none));
            Assert.Equal(0, none);

            Assert.Equal(0, Method<GetIidsCall>(instance, 3)(instance, out var count, out var iids));
            Assert.Equal(1u, count);
            Assert.Equal(own, Marshal.PtrToStructure<Guid>(iids));
            Marshal.FreeCoTaskMem(iids);
            Assert.Equal(name, WinRt.CallForString(instance, 4, "GetRuntimeClassName"));
            Assert.Equal(0, WinRt.CallForInt32(instance, 5, "GetTrustLevel"));
        }

        // The iterator outlives the iterable it came from.
        Assert.Equal(0, Marshal.Release(iterable));
        Assert.Equal("Durable", WinRt.CallForString(iterator, Current, "Current"));
        Assert.Equal(0, Marshal.Release(iterator));
    }

    [Fact]
    public void The_string_iterable_is_walked_and_copied_with_strings_the_caller_deletes()
    {
        var iterable = WinRtStringIterable.Create("Durable", "", "9MX7KCVV53L5");
        var iterator = WinRt.CallForPointer(iterable, First, "First");
        // Each Current is a string of its own: deleting one (CallForString does) leaves the next whole.
        Assert.Equal("Durable", WinRt.CallForString(iterator, Current, "Current"));
        Assert.Equal("Durable", WinRt.CallForString(iterator, Current, "Current"));
        Assert.True(WinRt.CallForBoolean(iterator, HasCurrent, "HasCurrent"));
        Assert.True(WinRt.CallForBoolean(iterator, MoveNext, "MoveNext"));
        Assert.Equal("", WinRt.CallForString(iterator, Current, "Current"));
        Assert.True(WinRt.CallForBoolean(iterator, MoveNext, "MoveNext"));
        Assert.Equal("9MX7KCVV53L5", WinRt.CallForString(iterator, Current, "Current"));
        Assert.False(WinRt.CallForBoolean(iterator, MoveNext, "MoveNext"));
        Assert.False(WinRt.CallForBoolean(iterator, MoveNext, "MoveNext"));
        Assert.False(WinRt.CallForBoolean(iterator, HasCurrent, "HasCurrent"));
        Assert.Equal(unchecked((int)0x8000000B), Assert.Throws<COMException>(() => WinRt.CallForString(iterator, Current, "Current")).HResult);
        Assert.Equal(0, Marshal.Release(iterator));

        // GetMany goes on from where the iterator is, and stops at the end.
        iterator = WinRt.CallForPointer(iterable, First, "First");
        var many = Method<GetManyCall>(iterator, GetManySlot);
        var items = new nint[2];
        Assert.Equal(0, many(iterator, 2, items, out var copied));
        Assert.Equal(2u, copied);
        Assert.Equal(["Durable", ""], items.Select(WinRt.TakeString));
        Assert.Equal(0, many(iterator, 2, items, out copied));
        Assert.Equal(1u, copied);
        Assert.Equal("9MX7KCVV53L5", WinRt.TakeString(items[0]));
        Assert.Equal(0, many(iterator, 2, items, out copied));
        Assert.Equal(0u, copied);
        Assert.Equal(0, Marshal.Release(iterator));

        // The slots past the last string are cleared, and a missing buffer or count is refused without moving the iterator.
        iterator = WinRt.CallForPointer(iterable, First, "First");
        many = Method<GetManyCall>(iterator, GetManySlot);
        const int pointerMissing = unchecked((int)0x80004003); // E_POINTER
        Assert.Equal(pointerMissing, many(iterator, 2, null, out copied));
        Assert.Equal(0u, copied);
        Assert.Equal(pointerMissing, Method<GetManyWithoutCountCall>(iterator, GetManySlot)(iterator, 2, items, 0));
        Assert.Equal(0, many(iterator, 0, null, out copied));
        Assert.Equal(0u, copied);
        var slots = new nint[] { -1, -1, -1, -1, -1 };
        Assert.Equal(0, many(iterator, 5, slots, out copied));
        Assert.Equal(3u, copied);
        Assert.Equal(["Durable", "", "9MX7KCVV53L5"], slots.Take(3).Select(WinRt.TakeString));
        Assert.Equal([0, 0], slots.Skip(3));
        slots = [-1, -1];
        Assert.Equal(0, many(iterator, 2, slots, out copied));
        Assert.Equal(0u, copied);
        Assert.Equal([0, 0], slots);
        Assert.Equal(0, Marshal.Release(iterator));

        var empty = WinRtStringIterable.Create();
        iterator = WinRt.CallForPointer(empty, First, "First");
        Assert.False(WinRt.CallForBoolean(iterator, HasCurrent, "HasCurrent"));
        Assert.False(WinRt.CallForBoolean(iterator, MoveNext, "MoveNext"));
        Assert.Equal(0, Marshal.Release(iterator));
        Assert.Equal(0, Marshal.Release(empty));
        Assert.Equal(0, Marshal.Release(iterable));
    }

    /// <summary>Windows itself walks the iterable: a number formatter made for its languages (no network, no Store).</summary>
    [Fact]
    public void Windows_reads_the_string_iterable()
    {
        var iterable = WinRtStringIterable.Create("ja-JP", "en-US");
        var region = WinRt.HString("JP");
        // IDecimalFormatterFactory: +0 CreateDecimalFormatter(languages, region). windows.globalization.numberformatting.idl
        var factory = WinRt.Factory("Windows.Globalization.NumberFormatting.DecimalFormatter", new("0D018C9A-E393-46B8-B830-7A69C8F89FBB"));
        var formatter = WinRt.CallForPointer(factory, 6, iterable, region, "CreateDecimalFormatter");
        // INumberFormatterOptions: +0 get_Languages (IVectorView<HSTRING>: +0 GetAt, +1 get_Size).
        var optionsId = new Guid("80332D21-AEE1-4A39-BAA2-07ED8C96DAF6");
        Assert.Equal(0, Marshal.QueryInterface(formatter, in optionsId, out var options));
        var languages = WinRt.CallForPointer(options, 6, "Languages");
        Assert.Equal(2, WinRt.CallForInt32(languages, 7, "Size"));
        Assert.Equal("ja-JP", WinRt.TakeString(WinRt.CallForPointer(languages, 6, 0, "GetAt")));
        Assert.Equal("en-US", WinRt.TakeString(WinRt.CallForPointer(languages, 6, 1, "GetAt")));
        foreach (var instance in new[] { languages, options, formatter, factory }) WinRt.Release(instance);
        WinRt.TakeString(region);
        Assert.Equal(0, Marshal.Release(iterable));
    }

    [Theory]
    [InlineData(true, "", "9MX7KCVV53L5", true)]
    [InlineData(true, "", "9MX7KCVV53L5/0010", true)]
    [InlineData(true, "FullLicense", "", true)]
    [InlineData(false, "FullLicense", "9MX7KCVV53L5", false)]
    [InlineData(true, "", "", false)]
    [InlineData(true, "OtherAddOn", "9PDQ866BBNL0", false)]
    [InlineData(true, "OtherAddOn", "9MX7KCVV53L50", false)]
    public void Only_the_owned_full_license_add_on_matches(bool owned, string token, string storeId, bool matches) =>
        Assert.Equal(matches, StoreLicense.MatchesAddOn(owned, token, storeId, MsixPackage.FullLicenseAddOnProductId, MsixPackage.FullLicenseAddOnStoreId));

    [Fact]
    public async Task The_store_is_asked_only_when_windows_cache_has_no_add_on_and_a_failure_is_no_answer()
    {
        var licensed = new LicenseState(true, LicenseSource.Store);
        var unpaid = new LicenseState(false, LicenseSource.Store);
        Assert.Equal(licensed, StoreLicense.Read(() => true, () => throw new InvalidOperationException("The Store was asked.")));
        Assert.Equal(licensed, StoreLicense.Read(() => false, () => true));
        Assert.Equal(unpaid, StoreLicense.Read(() => false, () => false));
        try
        {
            foreach (var failure in new Exception[] { new COMException("offline", unchecked((int)0x80072EE7)), new TimeoutException() })
            {
                Task FailedRead() => Refresh(() => throw failure);
                // Never verified: stays unlicensed.
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                await FailedRead();
                Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
                // Restored from the Store, then a failure: stays licensed. The Store's "not owned" ends it.
                await Refresh(() => true);
                Assert.Equal(licensed, StoreLicense.Current);
                await FailedRead();
                Assert.Equal(licensed, StoreLicense.Current);
                await Refresh(() => false);
                Assert.Equal(unpaid, StoreLicense.Current);
            }
        }
        finally { StoreLicense.ResetForTesting(); }
    }

    /// <summary>The full check of a PC whose license cache has no add-on, with the Store's answer.</summary>
    private static Task Refresh(Func<bool> ownedInStore) => StoreLicense.RefreshCoreAsync(() => false, ownedInStore, checkOnline: true);

    [Fact]
    public async Task The_users_collection_is_asked_even_when_the_add_on_itself_could_not_be()
    {
        Assert.True(StoreLicense.OwnedInEither(() => true, () => throw new InvalidOperationException("The collection was asked.")));
        Assert.True(StoreLicense.OwnedInEither(() => false, () => true));
        Assert.False(StoreLicense.OwnedInEither(() => false, () => false));
        try
        {
            foreach (var failure in new Exception[]
                { new COMException("offline", unchecked((int)0x80072EE7)), new TimeoutException(), new InvalidCastException(), new OperationCanceledException() })
            {
                Func<bool> fails = () => throw failure;
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                // Either one failed and the other has no add-on: no answer.
                await Refresh(() => StoreLicense.OwnedInEither(fails, () => false));
                Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
                await Refresh(() => StoreLicense.OwnedInEither(() => false, fails));
                Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
                // The first failed, the collection has it: licensed, and later failures keep it.
                await Refresh(() => StoreLicense.OwnedInEither(fails, () => true));
                Assert.Equal(new LicenseState(true, LicenseSource.Store), StoreLicense.Current);
                await Refresh(() => StoreLicense.OwnedInEither(fails, () => false));
                await Refresh(() => StoreLicense.OwnedInEither(fails, fails));
                Assert.Equal(new LicenseState(true, LicenseSource.Store), StoreLicense.Current);
            }
        }
        finally { StoreLicense.ResetForTesting(); }
    }

    [Fact]
    public async Task Startup_waits_for_windows_cache_alone_and_the_store_answers_later()
    {
        var licensed = new LicenseState(true, LicenseSource.Store);
        using var storeAnswers = new ManualResetEventSlim();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged() => changed.TrySetResult();
        StoreLicense.Changed += OnChanged;
        try
        {
            // In the cache: licensed, and the Store is not asked.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var asked = 0;
            await StoreLicense.StartAsync(() => true, () => { Interlocked.Increment(ref asked); return false; });
            Assert.Equal(licensed, StoreLicense.Current);
            Assert.Equal(0, asked);

            // Not in the cache: startup goes on (still unverified) while the Store is asked, whose answer then comes by itself.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await StoreLicense.StartAsync(() => false, () => { storeAnswers.Wait(); return true; }).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
            Assert.False(changed.Task.IsCompleted);
            storeAnswers.Set();
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(licensed, StoreLicense.Current);

            // A full check is over only when the Store has answered.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            storeAnswers.Reset();
            var refresh = Refresh(() => { storeAnswers.Wait(); return true; });
            Assert.False(refresh.IsCompleted);
            storeAnswers.Set();
            await refresh;
            Assert.Equal(licensed, StoreLicense.Current);
        }
        finally
        {
            storeAnswers.Set();
            StoreLicense.Changed -= OnChanged;
            StoreLicense.ResetForTesting();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_confirmed_purchase_outlives_lagging_reads_until_a_read_has_seen_it(bool alreadyLicensed)
    {
        var licensed = new LicenseState(true, LicenseSource.Store);
        using var oldReadAnswers = new ManualResetEventSlim();
        try
        {
            StoreLicense.ResetForTesting(alreadyLicensed ? licensed : LicenseState.Unlicensed);
            // A read already running when the purchase is confirmed is outdated, whatever it says.
            var oldRead = Refresh(() => { oldReadAnswers.Wait(); return true; });
            StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
            Assert.Equal(licensed, StoreLicense.Current);
            oldReadAnswers.Set();
            await oldRead;
            // Newer reads that do not have the purchase yet, or fail, do not take it away.
            await Refresh(() => false);
            await Refresh(() => throw new TimeoutException());
            await Refresh(() => false);
            Assert.Equal(licensed, StoreLicense.Current);
            // Once a read has seen it, "not owned" is a refund again.
            await Refresh(() => true);
            Assert.Equal(licensed, StoreLicense.Current);
            await Refresh(() => false);
            Assert.Equal(new LicenseState(false, LicenseSource.Store), StoreLicense.Current);
        }
        finally
        {
            oldReadAnswers.Set();
            StoreLicense.ResetForTesting();
        }
    }

    [Theory]
    [InlineData(PurchaseOutcome.Purchased, 0, true)]
    [InlineData(PurchaseOutcome.AlreadyPurchased, 0, true)]
    [InlineData(PurchaseOutcome.Purchased, unchecked((int)0x80072EE7), false)]
    [InlineData(PurchaseOutcome.AlreadyPurchased, unchecked((int)0x80072EE7), false)]
    [InlineData(PurchaseOutcome.NotPurchased, 0, false)]
    [InlineData(PurchaseOutcome.NetworkError, 0, false)]
    [InlineData(PurchaseOutcome.ServerError, 0, false)]
    public async Task A_purchase_the_store_confirmed_is_licensed_even_while_the_reads_lag(PurchaseOutcome outcome, int extendedError, bool licensed)
    {
        try
        {
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            await Refresh(() => false);
            StoreLicense.ApplyPurchase(outcome, extendedError);
            Assert.Equal(new LicenseState(licensed, LicenseSource.Store), StoreLicense.Current);
        }
        finally { StoreLicense.ResetForTesting(); }
    }

    [Fact]
    public async Task Online_read_falls_back_to_store_when_local_cache_throws_and_stays_undetermined_if_store_says_false()
    {
        var clipSvcFailure = new COMException("ClipSVC unavailable", unchecked((int)0x80070422));
        Func<bool> cacheFails = () => throw clipSvcFailure;
        var licensed = new LicenseState(true, LicenseSource.Store);

        // Local cache throws, online Store confirms ownership -> restored.
        Assert.Equal(licensed, StoreLicense.Read(cacheFails, () => true, checkOnline: true));
        // Local cache throws, online Store returns false -> rethrows ClipSVC failure (undetermined).
        var thrown = Assert.Throws<COMException>(() => StoreLicense.Read(cacheFails, () => false, checkOnline: true));
        Assert.Same(clipSvcFailure, thrown);

        try
        {
            // Never verified: local failure + Store false stays fail-closed (Unlicensed).
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            await StoreLicense.RefreshCoreAsync(cacheFails, () => false, checkOnline: true);
            Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);

            // Local failure + Store true restores license.
            await StoreLicense.RefreshCoreAsync(cacheFails, () => true, checkOnline: true);
            Assert.Equal(licensed, StoreLicense.Current);

            // Already verified: subsequent local failure + Store false preserves verified license.
            await StoreLicense.RefreshCoreAsync(cacheFails, () => false, checkOnline: true);
            Assert.Equal(licensed, StoreLicense.Current);
        }
        finally { StoreLicense.ResetForTesting(); }
    }

    [Theory]
    [InlineData(PurchaseOutcome.NotPurchased)]
    [InlineData(PurchaseOutcome.NetworkError)]
    [InlineData(PurchaseOutcome.ServerError)]
    [InlineData(PurchaseOutcome.NotAvailable)]
    public async Task Purchase_cancel_or_error_skips_follow_up_refresh(PurchaseOutcome outcome)
    {
        try
        {
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var refreshCalls = 0;
            await StoreLicense.CompletePurchaseAsync(outcome, 0, () =>
            {
                Interlocked.Increment(ref refreshCalls);
                return Task.CompletedTask;
            });
            Assert.Equal(0, refreshCalls);
            Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
        }
        finally { StoreLicense.ResetForTesting(); }
    }

    [Theory]
    [InlineData(PurchaseOutcome.Purchased)]
    [InlineData(PurchaseOutcome.AlreadyPurchased)]
    public async Task Confirmed_purchase_refreshes_in_background_while_error_outcome_awaits_refresh(PurchaseOutcome outcome)
    {
        try
        {
            // extendedError >= 0: licensed immediately, refresh starts in background without blocking return.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var bgRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var bgCalls = 0;
            await StoreLicense.CompletePurchaseAsync(outcome, 0, () =>
            {
                Interlocked.Increment(ref bgCalls);
                return bgRefresh.Task;
            }).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, bgCalls);
            Assert.False(bgRefresh.Task.IsCompleted);
            Assert.Equal(new LicenseState(true, LicenseSource.Store), StoreLicense.Current);
            bgRefresh.SetResult();

            // extendedError < 0: awaits refresh synchronously so server-side ownership can still recover.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var syncRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var syncCalls = 0;
            var completeTask = StoreLicense.CompletePurchaseAsync(outcome, unchecked((int)0x80072EE7), () =>
            {
                Interlocked.Increment(ref syncCalls);
                return syncRefresh.Task;
            });
            Assert.Equal(1, syncCalls);
            Assert.False(completeTask.IsCompleted);
            syncRefresh.SetResult();
            await completeTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { StoreLicense.ResetForTesting(); }
    }

    [Fact]
    public async Task StartAsync_exposes_InitialOnlineCheck_and_ResetForTesting_rejects_stale_in_flight_reads()
    {
        using var localStarted = new ManualResetEventSlim();
        using var releaseLocal = new ManualResetEventSlim();
        using var staleReadStarted = new ManualResetEventSlim();
        using var releaseStaleRead = new ManualResetEventSlim();
        using var releaseOnlineCheck = new ManualResetEventSlim();
        try
        {
            // InitialOnlineCheck is already incomplete from StartAsync entry while the local read is still blocked,
            // and stays incomplete until the follow-up online read finishes.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var startTask = StoreLicense.StartAsync(() =>
            {
                localStarted.Set();
                releaseLocal.Wait();
                return false;
            }, () =>
            {
                releaseOnlineCheck.Wait();
                return true;
            });
            var startupCheck = StoreLicense.InitialOnlineCheck;
            Assert.False(startupCheck.IsCompleted);
            Assert.True(localStarted.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(startupCheck.IsCompleted);

            releaseLocal.Set();
            await startTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(startupCheck, StoreLicense.InitialOnlineCheck);
            Assert.False(startupCheck.IsCompleted);

            releaseOnlineCheck.Set();
            await startupCheck.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(startupCheck.IsCompleted);
            Assert.Equal(new LicenseState(true, LicenseSource.Store), StoreLicense.Current);

            // When the local cache confirms ownership, InitialOnlineCheck starts incomplete and completes with StartAsync.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            localStarted.Reset();
            releaseLocal.Reset();
            var localHitStart = StoreLicense.StartAsync(() =>
            {
                localStarted.Set();
                releaseLocal.Wait();
                return true;
            }, () => throw new InvalidOperationException("Online check should not run on local cache hit."));
            var localHitCheck = StoreLicense.InitialOnlineCheck;
            Assert.False(localHitCheck.IsCompleted);
            Assert.True(localStarted.Wait(TimeSpan.FromSeconds(10)));
            releaseLocal.Set();
            await localHitStart.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(localHitCheck.IsCompleted);
            Assert.Equal(new LicenseState(true, LicenseSource.Store), StoreLicense.Current);

            // A read already in flight before ResetForTesting must never overwrite the post-reset state.
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var staleRead = StoreLicense.RefreshCoreAsync(() => false, () =>
            {
                staleReadStarted.Set();
                releaseStaleRead.Wait();
                return true;
            }, checkOnline: true);
            Assert.True(staleReadStarted.Wait(TimeSpan.FromSeconds(10)));

            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            Assert.True(StoreLicense.InitialOnlineCheck.IsCompleted);
            releaseStaleRead.Set();
            await staleRead.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
        }
        finally
        {
            releaseLocal.Set();
            releaseOnlineCheck.Set();
            releaseStaleRead.Set();
            StoreLicense.ResetForTesting();
        }
    }

    [Theory]
    [InlineData(TrayStartMode.Window, null, 0, false)]
    [InlineData(TrayStartMode.Hidden, null, 0, false)]
    [InlineData(TrayStartMode.Window, new[] { "settings" }, 0, false)]
    [InlineData(TrayStartMode.Hidden, new[] { "settings" }, 0, false)]
    [InlineData(TrayStartMode.Window, null, 1, true)]
    [InlineData(TrayStartMode.Hidden, null, 2, true)]
    [InlineData(TrayStartMode.Open, null, 0, true)]
    [InlineData(TrayStartMode.Hidden, new[] { "explore" }, 0, true)]
    [InlineData(TrayStartMode.Hidden, new[] { "explore", "vault-1" }, 0, true)]
    [InlineData(TrayStartMode.Hidden, new[] { "add-vault" }, 0, true)]
    public void Startup_waits_for_initial_online_license_only_for_existing_vaults_or_explicit_intents(
        TrayStartMode mode, string[]? request, int vaultCount, bool expected) =>
        Assert.Equal(expected, TrayApplication.ShouldWaitForInitialOnlineLicense(mode, request, vaultCount));

    [Theory]
    [InlineData(new string[0], true, false, TrayStartMode.Window)]
    [InlineData(new string[0], true, true, TrayStartMode.Hidden)]
    [InlineData(new string[0], false, false, TrayStartMode.Open)]
    [InlineData(new string[0], false, true, TrayStartMode.Open)]
    [InlineData(new[] { "gui" }, true, false, TrayStartMode.Window)]
    [InlineData(new[] { "gui" }, false, false, TrayStartMode.Window)]
    [InlineData(new[] { "tray" }, true, false, TrayStartMode.Hidden)]
    [InlineData(new[] { "tray" }, false, false, TrayStartMode.Hidden)]
    public void ResolveStartMode_routes_store_primary_launch_to_settings_window_and_preserves_standalone_open(
        string[] args, bool isStorePackage, bool launchedAtSignIn, TrayStartMode expected)
    {
        var checkedSignIn = false;
        var mode = Program.ResolveStartMode(args, isStorePackage, () =>
        {
            checkedSignIn = true;
            return launchedAtSignIn;
        });
        Assert.Equal(expected, mode);
        Assert.Equal(args.Length == 0 && isStorePackage, checkedSignIn);
    }

    [Fact]
    public void Start_menu_and_taskbar_launch_requests_route_settings_and_explorer_cleanly()
    {
        var root = Path.Combine(TestIsolation.Root, "launch-routing", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        VaultProfile? lockedVault = null;
        VaultProfile? unlockedVault = null;
        try
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, "http://127.0.0.1:1/");
            var lockedFolder = CryptomatorVaultCreator.Create(Path.Combine(root, "locked"), "password").Folder;
            var unlockedFolder = CryptomatorVaultCreator.Create(Path.Combine(root, "unlocked"), "password").Folder;
            var lockedLoc = VaultStorage.GoogleDrivePrefix + "route-locked-" + Guid.NewGuid().ToString("N");
            var unlockedLoc = VaultStorage.GoogleDrivePrefix + "route-unlocked-" + Guid.NewGuid().ToString("N");
            VaultStorage.Register(new WindowPagesTests.DriveFolder(lockedLoc, lockedFolder));
            VaultStorage.Register(new WindowPagesTests.DriveFolder(unlockedLoc, unlockedFolder));
            lockedVault = new VaultProfile
            {
                Name = "LockedVault",
                EncryptedFolder = lockedLoc,
                DrivePath = "/My Drive/CryptDrive/LockedVault",
                ExplorerSync = true,
                SyncFolder = Path.Combine(root, "explorer", "LockedVault")
            };
            unlockedVault = new VaultProfile
            {
                Name = "UnlockedVault",
                EncryptedFolder = unlockedLoc,
                DrivePath = "/My Drive/CryptDrive/UnlockedVault",
                ExplorerSync = true,
                SyncFolder = Path.Combine(root, "explorer", "UnlockedVault")
            };
            var key = VaultKeys.UnlockWithPassword(unlockedFolder, "password");
            using (var open = new NativeVault(unlockedLoc, key)) open.CreateDirectory("写真");

            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Loc.SetForTesting(Loc.Source);
                    AppSettings.PathForTesting.Value = Path.Combine(root, "settings.json");
                    new AppSettings { Vaults = [lockedVault, unlockedVault] }.Save();
                    GoogleAccount.SignedInForTesting.Value = "owner@example.com";
                    GoogleAuth.ClientFileForTesting.Value = Path.Combine(root, "no-google-client.json");
                    DriveSpace.SetForTesting((2L << 40, 100L << 30));
                    NativeUnlock.Unlock(unlockedVault, key, remember: false);
                    CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = true;
                    Dialogs.ShowForTesting = _ => { };

                    var window = new CryptDriveWindow(_ => null, () => []) { ShowActivated = false, ShowInTaskbar = false };
                    var shownExplorers = new List<VaultExplorerWindow>();
                    window.ShowExplorerForTesting = explorer =>
                    {
                        shownExplorers.Add(explorer);
                        explorer.ShowActivated = false;
                        explorer.ShowInTaskbar = false;
                        explorer.Show();
                    };
                    var showWindowCalls = 0;
                    Action showWindow = () => showWindowCalls++;

                    static void PumpUntil(Func<bool> done)
                    {
                        var deadline = DateTime.UtcNow.AddSeconds(15);
                        while (!done() && DateTime.UtcNow < deadline)
                            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        Assert.True(done(), "condition did not settle in time");
                    }

                    try
                    {
                        // 1. "settings" routes to ShowWindow (main/settings window), never Explorer.
                        StoreLicense.LicensedForTesting.Value = false;
                        TrayApplication.HandleRequest(["settings"], window, showWindow);
                        Assert.Equal(1, showWindowCalls);
                        Assert.Empty(window.ExplorerWindows);

                        // 2. Unlicensed plain "explore" opens VaultExplorerWindow on DemoVault.VaultId.
                        TrayApplication.HandleRequest(["explore"], window, showWindow);
                        var demoExplorer = Assert.Single(window.ExplorerWindows);
                        Assert.Single(shownExplorers);
                        Assert.Equal(DemoVault.VaultId, demoExplorer.LocationForTesting.FsId);
                        Assert.Equal(1, demoExplorer.TabCountForTesting);
                        Assert.False(window.IsVisible);

                        // Re-clicking plain "explore" while minimized restores and activates without opening a duplicate tab.
                        demoExplorer.WindowState = WindowState.Minimized;
                        TrayApplication.HandleRequest(["explore"], window, showWindow);
                        Assert.Same(demoExplorer, Assert.Single(window.ExplorerWindows));
                        Assert.Single(shownExplorers);
                        Assert.Equal(WindowState.Normal, demoExplorer.WindowState);
                        Assert.Equal(1, demoExplorer.TabCountForTesting);

                        // 3. Unlicensed explicit "explore <VaultName>" still redirects to Page.Vaults.
                        TrayApplication.HandleRequest(["explore", "UnlockedVault"], window, showWindow);
                        Assert.True(window.IsVisible);
                        Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);
                        Assert.Same(demoExplorer, Assert.Single(window.ExplorerWindows));
                        Assert.Equal(DemoVault.VaultId, demoExplorer.LocationForTesting.FsId);

                        demoExplorer.Close();
                        Assert.Empty(window.ExplorerWindows);

                        // 4. Licensed plain "explore" opens VaultToOpen (the unlocked vault) when no Explorer is open.
                        StoreLicense.LicensedForTesting.Value = true;
                        TrayApplication.HandleRequest(["explore"], window, showWindow);
                        var licensedExplorer = Assert.Single(window.ExplorerWindows);
                        Assert.Equal(2, shownExplorers.Count);
                        Assert.Equal(unlockedVault.Id, licensedExplorer.LocationForTesting.FsId);
                        PumpUntil(() => licensedExplorer.RowsForTesting.Count > 0);

                        // Navigate into a subfolder, minimize, then re-invoke plain "explore":
                        // restores & activates WITHOUT clobbering the subfolder or spawning an extra root tab.
                        var nav = licensedExplorer.NavigateForTesting(new ExplorerLocation(unlockedVault.Id, "写真"));
                        PumpUntil(() => nav.IsCompleted);
                        nav.GetAwaiter().GetResult();
                        Assert.Equal(new ExplorerLocation(unlockedVault.Id, "写真"), licensedExplorer.LocationForTesting);
                        licensedExplorer.WindowState = WindowState.Minimized;

                        TrayApplication.HandleRequest(["explore"], window, showWindow);
                        Assert.Same(licensedExplorer, Assert.Single(window.ExplorerWindows));
                        Assert.Equal(2, shownExplorers.Count);
                        Assert.Equal(WindowState.Normal, licensedExplorer.WindowState);
                        Assert.Equal(1, licensedExplorer.TabCountForTesting);
                        Assert.Equal(new ExplorerLocation(unlockedVault.Id, "写真"), licensedExplorer.LocationForTesting);

                        // "settings" while licensed also routes to ShowWindow, never opening another Explorer window or tab.
                        TrayApplication.HandleRequest(["settings"], window, showWindow);
                        Assert.Equal(2, showWindowCalls);
                        Assert.Equal(1, licensedExplorer.TabCountForTesting);
                    }
                    finally
                    {
                        foreach (var explorer in window.ExplorerWindows.ToList()) explorer.Close();
                        window.AllowClose = true;
                        window.Close();
                        Dispatcher.CurrentDispatcher.InvokeShutdown();
                        StoreLicense.LicensedForTesting.Value = null;
                        AppSettings.PathForTesting.Value = null;
                        GoogleAccount.SignedInForTesting.Value = null;
                        GoogleAuth.ClientFileForTesting.Value = null;
                        DriveSpace.SetForTesting(null);
                        CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = false;
                        Dialogs.ShowForTesting = null;
                    }
                }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
            if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
        finally
        {
            if (unlockedVault is not null) NativeUnlock.Forget(unlockedVault);
            if (lockedVault is not null) NativeUnlock.Forget(lockedVault);
            DemoVault.LockAndCleanUpOnLicense();
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void ShouldWaitForInitialOnlineLicense_returns_true_when_queued_ipc_requests_depend_on_license()
    {
        Assert.False(TrayApplication.ShouldWaitForInitialOnlineLicense(TrayStartMode.Hidden, null, 0, [["settings"]]));
        Assert.False(TrayApplication.ShouldWaitForInitialOnlineLicense(TrayStartMode.Hidden, null, 0, [["reload"]]));
        Assert.True(TrayApplication.ShouldWaitForInitialOnlineLicense(TrayStartMode.Hidden, null, 0, [["settings"], ["explore"]]));
        Assert.True(TrayApplication.ShouldWaitForInitialOnlineLicense(TrayStartMode.Hidden, null, 0, [["explore", "vault-1"]]));
        Assert.True(TrayApplication.ShouldWaitForInitialOnlineLicense(TrayStartMode.Hidden, null, 0, [["add-vault"]]));
    }

    [Fact]
    public async Task StartAsync_pre_reset_local_continuation_does_not_schedule_stale_online_check()
    {
        using var localStarted = new ManualResetEventSlim();
        using var releaseLocal = new ManualResetEventSlim();
        var onlineCalls = 0;
        try
        {
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var startTask = StoreLicense.StartAsync(
                ownedInLocalCache: () =>
                {
                    localStarted.Set();
                    releaseLocal.Wait();
                    return false;
                },
                ownedInStore: () =>
                {
                    Interlocked.Increment(ref onlineCalls);
                    return true;
                });

            Assert.True(localStarted.Wait(TimeSpan.FromSeconds(10)));
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            releaseLocal.Set();
            await startTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, onlineCalls);
            Assert.True(StoreLicense.InitialOnlineCheck.IsCompleted);
            Assert.Equal(LicenseState.Unlicensed, StoreLicense.Current);
        }
        finally
        {
            releaseLocal.Set();
            StoreLicense.ResetForTesting();
        }
    }

    [Fact]
    public void Late_online_license_replaces_startup_demo_explorer_with_licensed_explorer_unless_closed_by_user()
    {
        var root = Path.Combine(TestIsolation.Root, "late-license-demo-upgrade", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        VaultProfile? unlockedVault = null;
        try
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, "http://127.0.0.1:1/");

            var unlockedFolder = CryptomatorVaultCreator.Create(Path.Combine(root, "unlocked"), "password").Folder;
            var unlockedLoc = VaultStorage.GoogleDrivePrefix + "late-upgrade-" + Guid.NewGuid().ToString("N");
            VaultStorage.Register(new WindowPagesTests.DriveFolder(unlockedLoc, unlockedFolder));
            unlockedVault = new VaultProfile
            {
                Name = "UnlockedVault",
                EncryptedFolder = unlockedLoc,
                DrivePath = "/My Drive/CryptDrive/UnlockedVault",
                ExplorerSync = true,
                SyncFolder = Path.Combine(root, "explorer", "UnlockedVault")
            };
            var key = VaultKeys.UnlockWithPassword(unlockedFolder, "password");

            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Loc.SetForTesting(Loc.Source);
                    AppSettings.PathForTesting.Value = Path.Combine(root, "settings.json");
                    new AppSettings { Vaults = [unlockedVault] }.Save();
                    GoogleAccount.SignedInForTesting.Value = "owner@example.com";
                    GoogleAuth.ClientFileForTesting.Value = Path.Combine(root, "no-google-client.json");
                    DriveSpace.SetForTesting((2L << 40, 100L << 30));
                    NativeUnlock.Unlock(unlockedVault, key, remember: false);
                    CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = true;
                    Dialogs.ShowForTesting = _ => { };
                    StoreLicense.LicensedForTesting.Value = null;
                    StoreLicense.ResetForTesting(LicenseState.Unlicensed);

                    var window = new CryptDriveWindow(_ => null, () => []) { ShowActivated = false, ShowInTaskbar = false };
                    window.ShowExplorerForTesting = explorer =>
                    {
                        explorer.ShowActivated = false;
                        explorer.ShowInTaskbar = false;
                        explorer.Show();
                    };

                    static void Pump(Dispatcher dispatcher)
                    {
                        var frame = new DispatcherFrame();
                        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                        Dispatcher.PushFrame(frame);
                    }

                    try
                    {
                        // 1. Startup plain "explore" while initial online check is pending opens Demo Explorer and flags upgrade.
                        TrayApplication.HandleRequest(["explore"], window, () => { }, initialOnlinePending: true);
                        var demoExplorer = Assert.Single(window.ExplorerWindows);
                        Assert.Equal(DemoVault.VaultId, demoExplorer.LocationForTesting.FsId);
                        Assert.True(window.UpgradeDemoExplorerOnInitialLicense);

                        // Late online license succeeds -> Demo Explorer closes and licensed Explorer opens on UnlockedVault.
                        StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                        Pump(window.Dispatcher);

                        var licensedExplorer = Assert.Single(window.ExplorerWindows);
                        Assert.NotSame(demoExplorer, licensedExplorer);
                        Assert.Equal(unlockedVault.Id, licensedExplorer.LocationForTesting.FsId);
                        Assert.False(window.UpgradeDemoExplorerOnInitialLicense);

                        licensedExplorer.Close();
                        Assert.Empty(window.ExplorerWindows);

                        // 2. If user manually closes Demo Explorer while still unlicensed, late online license must NOT reopen Explorer.
                        StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                        TrayApplication.HandleRequest(["explore"], window, () => { }, initialOnlinePending: true);
                        var closedByUserDemo = Assert.Single(window.ExplorerWindows);
                        Assert.Equal(DemoVault.VaultId, closedByUserDemo.LocationForTesting.FsId);
                        Assert.True(window.UpgradeDemoExplorerOnInitialLicense);

                        closedByUserDemo.Close();
                        Assert.Empty(window.ExplorerWindows);
                        Assert.False(window.UpgradeDemoExplorerOnInitialLicense);

                        StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                        Pump(window.Dispatcher);
                        Assert.Empty(window.ExplorerWindows);
                    }
                    finally
                    {
                        foreach (var explorer in window.ExplorerWindows.ToList()) explorer.Close();
                        window.AllowClose = true;
                        window.Close();
                        Dispatcher.CurrentDispatcher.InvokeShutdown();
                        StoreLicense.LicensedForTesting.Value = null;
                        StoreLicense.ResetForTesting();
                        AppSettings.PathForTesting.Value = null;
                        GoogleAccount.SignedInForTesting.Value = null;
                        GoogleAuth.ClientFileForTesting.Value = null;
                        DriveSpace.SetForTesting(null);
                        CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = false;
                        Dialogs.ShowForTesting = null;
                    }
                }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
            if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
        finally
        {
            if (unlockedVault is not null) NativeUnlock.Forget(unlockedVault);
            DemoVault.LockAndCleanUpOnLicense();
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void WinRt_null_com_pointers_throw_COMException_instead_of_crashing()
    {
        Assert.Throws<COMException>(() => WinRt.CallForPointer(0, WinRt.FirstMethod, "NullCall"));
        Assert.Throws<COMException>(() => WinRt.CallForInt32(0, WinRt.FirstMethod, "NullInt32"));
        Assert.Throws<COMException>(() => WinRt.WaitForPointer(0, TimeSpan.FromSeconds(1), CancellationToken.None, "NullOp"));
        Assert.Throws<COMException>(() => WinRt.WaitForInt32(0, TimeSpan.FromSeconds(1), CancellationToken.None, "NullOp"));
    }
}
