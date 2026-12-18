using System.Runtime.InteropServices;
using CryptDrive.Upload;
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
}
