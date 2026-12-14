using System.Runtime.InteropServices;

namespace CryptDrive.Windows;

/// <summary>Where CryptDrive's durable full-license status comes from.</summary>
public enum LicenseSource
{
    /// <summary>Not the Store's package (a local source build per LICENSE.txt Clause 2, or unit tests): licensed.</summary>
    NotStore,
    /// <summary><c>CRYPTDRIVE_LICENSE_MODE</c> set (unlicensed/free or licensed/full) on a non-Store build.</summary>
    Override,
    /// <summary>Verified from the Microsoft Store durable add-on license (<c>StoreContext.GetAppLicenseAsync</c>).</summary>
    Store,
    /// <summary>Store license not yet read or unavailable in a Store package: fail-closed (unlicensed until verified).</summary>
    StoreUnavailable,
    /// <summary>Simulated purchase in a non-Store test run (<see cref="StoreLicense.SimulatePurchase"/>).</summary>
    Simulated
}

/// <summary>Whether the durable full-license add-on is owned, and where that answer came from.</summary>
public sealed record LicenseState(bool IsLicensed, LicenseSource Source)
{
    public static readonly LicenseState Full = new(true, LicenseSource.NotStore);
    public static readonly LicenseState Unlicensed = new(false, LicenseSource.StoreUnavailable);
}

/// <summary>Outcome of a Microsoft Store durable add-on purchase request.</summary>
public enum PurchaseOutcome { Purchased, AlreadyPurchased, NotPurchased, NetworkError, ServerError, NotAvailable }

/// <summary>
/// CryptDrive's durable full-license check against the Microsoft Store (Free Main App + Durable Add-on model).
/// <para>
/// When running as the Microsoft Store package (<see cref="MsixPackage.HasStoreIdentity"/>), the initial state before
/// <c>StoreContext.GetAppLicenseAsync()</c> completes is fail-closed (<c>IsLicensed == false</c>), and errors/offline
/// failures without a prior verified Store answer stay <c>IsLicensed == false</c> (Windows itself supplies the signed
/// offline Store license cache to <c>GetAppLicenseAsync</c> for genuine buyers). Ownership is verified by inspecting
/// <c>IStoreAppLicense.AddOnLicenses</c> for an active add-on matching <see cref="MsixPackage.FullLicenseAddOnProductId"/>
/// or <see cref="EffectiveAddOnStoreId"/>.
/// </para>
/// <para>
/// Outside the Store package (local source builds and tests), CryptDrive defaults to licensed (<see cref="LicenseSource.NotStore"/>)
/// unless <c>CRYPTDRIVE_LICENSE_MODE=unlicensed</c> (or <c>free</c>) is set on a non-<c>STORE_BUILD</c> binary, in which
/// case <see cref="RequestPurchaseAsync"/> simulates purchase via <see cref="SimulatePurchase"/> so the full flow can be
/// tested locally.
/// </para>
/// </summary>
public static class StoreLicense
{
    public const string ModeVariable = "CRYPTDRIVE_LICENSE_MODE";
    public const string AddOnStoreIdVariable = "CRYPTDRIVE_ADDON_STORE_ID";

    private static readonly object Gate = new();
    /// <summary>
    /// Separate lock for creating the StoreContext (starts the Store broker, which can take moments), so reading
    /// <see cref="Current"/> from UI threads never blocks on it.
    /// </summary>
    private static readonly object ContextGate = new();
    private static LicenseState _state = Initial();
    /// <summary>
    /// Monotonic ticket counters so an older, slower Store read never overwrites a newer read's answer.
    /// </summary>
    private static long _readsStarted, _readApplied;
    private static SynchronizationContext? _context;
    private static nint _storeContext;
    private static nint _licensesChanged;
    private static bool _initialized;

    /// <summary>For unit tests: forces licensed (true) or unlicensed (false) in this async flow; null uses the process state.</summary>
    internal static readonly AsyncLocal<bool?> LicensedForTesting = new();

    /// <summary>The current license state.</summary>
    public static LicenseState Current
    {
        get
        {
            if (LicensedForTesting.Value is { } licensed) return new LicenseState(licensed, LicenseSource.Override);
            lock (Gate) return _state;
        }
    }

    /// <summary>Whether real vault operations (create, import, unlock, Explorer mount) are unlocked by the full license.</summary>
    public static bool IsLicensed => Current.IsLicensed;

    /// <summary>Raised on the UI thread (captured in <see cref="InitializeAsync"/>) when the license state changes.</summary>
    public static event Action? Changed;

    /// <summary>Parses <c>CRYPTDRIVE_LICENSE_MODE</c>: false for unlicensed/free, true for licensed/full/paid, null otherwise.</summary>
    internal static bool? ParseMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "unlicensed" or "free" => false,
        "licensed" or "full" or "paid" or "purchased" => true,
        _ => null
    };

    /// <summary>Whether this process uses the Microsoft Store's license (has the Store's package identity).</summary>
    internal static bool FromStore => MsixPackage.HasStoreIdentity;

    /// <summary>Whether environment variable overrides are ignored (always for a Store package or STORE_BUILD binary).</summary>
    internal static bool IgnoresOverrides(bool fromStore, bool storeBuild) => fromStore || storeBuild;

    /// <summary>Parsed <see cref="ModeVariable"/> override, or null when ignored.</summary>
    internal static bool? ModeOverride(string? value, bool ignoresOverrides) => ignoresOverrides ? null : ParseMode(value);

    private static bool? ModeOverride() => ModeOverride(Environment.GetEnvironmentVariable(ModeVariable), IgnoresOverrides(FromStore, AppUpdater.IsStoreBuild));

    /// <summary>The effective 12-char Store ID for the durable full-license add-on (allows dev env override only when neither packaged with Store identity nor a STORE_BUILD).</summary>
    public static string EffectiveAddOnStoreId =>
        ResolveAddOnStoreId(MsixPackage.FullLicenseAddOnStoreId, Environment.GetEnvironmentVariable(AddOnStoreIdVariable), FromStore, AppUpdater.IsStoreBuild);

    internal static string ResolveAddOnStoreId(string configured, string? envOverride, bool fromStore, bool storeBuild)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
        if (!IgnoresOverrides(fromStore, storeBuild) && !string.IsNullOrWhiteSpace(envOverride)) return envOverride.Trim();
        return "";
    }

    internal static LicenseState Initial(string? modeEnv, bool fromStore, bool storeBuild, bool hasStoreIdentity)
    {
        if (ModeOverride(modeEnv, IgnoresOverrides(fromStore, storeBuild)) is { } licensed)
            return new LicenseState(licensed, LicenseSource.Override);
        // Unpackaged execution of a STORE_BUILD binary must fail closed.
        if (storeBuild && !hasStoreIdentity)
            return LicenseState.Unlicensed;
        // Free-to-download Store package starts unlicensed until GetAppLicenseAsync confirms durable add-on ownership.
        return fromStore ? LicenseState.Unlicensed : LicenseState.Full;
    }

    private static LicenseState Initial() =>
        Initial(Environment.GetEnvironmentVariable(ModeVariable), FromStore, AppUpdater.IsStoreBuild, MsixPackage.HasStoreIdentity);

    /// <summary>
    /// Initializes Store license tracking (Store package only; no-op on local builds): subscribes to
    /// <c>OfflineLicensesChanged</c> and performs the initial <c>GetAppLicenseAsync</c> check. Called once on the UI thread.
    /// </summary>
    public static async Task InitializeAsync()
    {
        lock (Gate)
        {
            if (_initialized) return;
            _initialized = true;
            _context = SynchronizationContext.Current;
        }
        if (!FromStore) return;
        await Task.Run(() =>
        {
            try
            {
                var context = StoreContextInstance();
                _licensesChanged = WinRtEventHandler.Create(Store.LicensesChangedHandler, () => _ = RefreshAsync());
                WinRt.AddHandler(context, Store.ContextOfflineLicensesChangedAdd, _licensesChanged, "StoreContext.OfflineLicensesChanged");
            }
            catch (Exception error) when (error is COMException or InvalidCastException or TimeoutException)
            {
                Console.Error.WriteLine($"Could not follow the Store's license: {error.Message}");
            }
        });
        await RefreshAsync();
    }

    /// <summary>Re-reads the durable add-on license from the Microsoft Store (Store package only).</summary>
    public static async Task RefreshAsync()
    {
        if (!FromStore) return;
        var ticket = Interlocked.Increment(ref _readsStarted);
        LicenseState read;
        try { read = await Task.Run(ReadStoreLicense); }
        catch (Exception error) when (error is COMException or TimeoutException or InvalidCastException or OperationCanceledException)
        {
            // Keep existing state untouched on transient read failure (initial state is already Unlicensed,
            // and a previously verified Store answer is preserved without a race overwriting newer tickets).
            Console.Error.WriteLine($"Could not read the Store's license: {error.Message}");
            return;
        }
        Set(read, ticket, answered: true);
    }

    internal static bool IsNewer(long ticket, long applied) => ticket > applied;

    internal static bool Accepts(long ticket, long applied, bool answered, out long nowApplied)
    {
        nowApplied = applied;
        if (!IsNewer(ticket, applied)) return false;
        if (answered) nowApplied = ticket;
        return true;
    }

    /// <summary>
    /// License state after a Store read error: preserves an already-verified Store answer, otherwise stays fail-closed
    /// (<c>IsLicensed == false</c>) so network/Store errors never grant unpaid bypass.
    /// </summary>
    internal static LicenseState AfterFailedRead(LicenseState current) =>
        current.Source == LicenseSource.Store ? current : LicenseState.Unlicensed;

    /// <summary>Checks whether a Store add-on license entry represents an active full-license add-on.</summary>
    internal static bool MatchesAddOn(bool isActive, string? inAppOfferToken, string? skuStoreId, string expectedProductId, string expectedStoreId)
    {
        if (!isActive) return false;
        if (!string.IsNullOrEmpty(inAppOfferToken) && inAppOfferToken.Equals(expectedProductId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrEmpty(expectedStoreId) && !string.IsNullOrEmpty(skuStoreId)
            && (skuStoreId.Equals(expectedStoreId, StringComparison.OrdinalIgnoreCase)
                || skuStoreId.StartsWith(expectedStoreId + "/", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private static void Set(LicenseState state, long ticket, bool answered = true)
    {
        bool changed;
        SynchronizationContext? context;
        lock (Gate)
        {
            if (_state.Source == LicenseSource.Simulated) return;
            if (!Accepts(ticket, _readApplied, answered, out var applied)) return;
            _readApplied = applied;
            changed = _state != state;
            _state = state;
            context = _context;
        }
        if (!changed) return;
        Console.WriteLine($"License: {(state.IsLicensed ? "full" : "unlicensed")} ({state.Source}).");
        RaiseChanged(context);
    }

    private static void RaiseChanged(SynchronizationContext? context)
    {
        if (context is not null) context.Post(_ => Changed?.Invoke(), null);
        else Changed?.Invoke();
    }

    /// <summary>
    /// Reads <c>StoreContext.GetDefault().GetAppLicenseAsync()</c> and inspects <c>IStoreAppLicense.AddOnLicenses</c>
    /// for an active durable add-on matching <see cref="MsixPackage.FullLicenseAddOnProductId"/> or <see cref="EffectiveAddOnStoreId"/>.
    /// </summary>
    private static LicenseState ReadStoreLicense()
    {
        var context = StoreContextInstance();
        var operation = WinRt.CallForPointer(context, Store.ContextGetAppLicenseAsync, "StoreContext.GetAppLicenseAsync");
        var license = WinRt.WaitForPointer(operation, TimeSpan.FromSeconds(30), CancellationToken.None, "StoreContext.GetAppLicenseAsync");
        try
        {
            var expectedStoreId = EffectiveAddOnStoreId;
            var owned = HasActiveFullAddOn(license, MsixPackage.FullLicenseAddOnProductId, expectedStoreId);
            return new LicenseState(owned, LicenseSource.Store);
        }
        finally { WinRt.Release(license); }
    }

    private static bool HasActiveFullAddOn(nint appLicense, string expectedProductId, string expectedStoreId)
    {
        var addOnMap = WinRt.CallForPointer(appLicense, Store.AppLicenseAddOnLicenses, "StoreAppLicense.AddOnLicenses");
        if (addOnMap == 0) return false;
        try
        {
            var iterableIid = Store.AddOnLicensesIterable;
            WinRt.Check(Marshal.QueryInterface(addOnMap, in iterableIid, out var iterable), "StoreAppLicense.AddOnLicenses (IIterable)");
            try
            {
                var iterator = WinRt.CallForPointer(iterable, Store.IterableFirst, "IIterable.First");
                if (iterator == 0) return false;
                try
                {
                    while (WinRt.CallForBoolean(iterator, Store.IteratorHasCurrent, "IIterator.HasCurrent"))
                    {
                        var pair = WinRt.CallForPointer(iterator, Store.IteratorCurrent, "IIterator.Current");
                        try
                        {
                            var addOn = WinRt.CallForPointer(pair, Store.KeyValuePairValue, "IKeyValuePair.Value");
                            if (addOn != 0)
                            {
                                try
                                {
                                    var active = WinRt.CallForBoolean(addOn, Store.StoreLicenseIsActive, "StoreLicense.IsActive");
                                    if (active)
                                    {
                                        var token = WinRt.CallForString(addOn, Store.StoreLicenseInAppOfferToken, "StoreLicense.InAppOfferToken");
                                        var sku = WinRt.CallForString(addOn, Store.StoreLicenseSkuStoreId, "StoreLicense.SkuStoreId");
                                        if (MatchesAddOn(active, token, sku, expectedProductId, expectedStoreId))
                                            return true;
                                    }
                                }
                                finally { WinRt.Release(addOn); }
                            }
                        }
                        finally { WinRt.Release(pair); }
                        if (!WinRt.CallForBoolean(iterator, Store.IteratorMoveNext, "IIterator.MoveNext")) break;
                    }
                    return false;
                }
                finally { WinRt.Release(iterator); }
            }
            finally { WinRt.Release(iterable); }
        }
        finally { WinRt.Release(addOnMap); }
    }

    /// <summary>StoreContext.GetDefault(), created once under <see cref="ContextGate"/> and kept.</summary>
    private static nint StoreContextInstance()
    {
        lock (ContextGate)
        {
            if (_storeContext != 0) return _storeContext;
            var statics = WinRt.Factory(Store.ContextClass, Store.ContextStatics);
            try { return _storeContext = WinRt.CallForPointer(statics, Store.ContextStaticsGetDefault, "StoreContext.GetDefault"); }
            finally { WinRt.Release(statics); }
        }
    }

    /// <summary>
    /// Purchases the durable full-license add-on via the Microsoft Store dialog owned by <paramref name="owner"/>.
    /// In simulated unlicensed mode (<c>CRYPTDRIVE_LICENSE_MODE=unlicensed</c> on a non-Store build), switches the
    /// running session to licensed via <see cref="SimulatePurchase"/> and returns <see cref="PurchaseOutcome.Purchased"/>.
    /// </summary>
    public static async Task<PurchaseOutcome> RequestPurchaseAsync(nint owner)
    {
        if (!FromStore)
        {
            if (ModeOverride() == false)
            {
                SimulatePurchase();
                return PurchaseOutcome.Purchased;
            }
            return PurchaseOutcome.NotAvailable;
        }
        var storeId = EffectiveAddOnStoreId;
        if (storeId.Length == 0 || MsixPackage.CurrentFullName() is null) return PurchaseOutcome.NotAvailable;
        var context = await Task.Run(StoreContextInstance);
        // Must initialize owner HWND and start RequestPurchaseAsync on the STA UI thread; wait off-UI thread.
        if (!InitializeWithWindow(context, owner)) return PurchaseOutcome.NotAvailable;
        var operation = WinRt.CallForPointer(context, Store.ContextRequestPurchaseAsync, storeId, "StoreContext.RequestPurchaseAsync");
        PurchaseOutcome outcome;
        try
        {
            outcome = await Task.Run(() =>
            {
                var result = WinRt.WaitForPointer(operation, TimeSpan.FromHours(1), CancellationToken.None, "StoreContext.RequestPurchaseAsync");
                try
                {
                    var status = WinRt.CallForInt32(result, Store.PurchaseResultStatus, "StorePurchaseResult.Status");
                    var error = WinRt.CallForInt32(result, Store.PurchaseResultExtendedError, "StorePurchaseResult.ExtendedError");
                    if (error < 0) Console.Error.WriteLine($"The Store's purchase said 0x{error:X8}.");
                    return status switch
                    {
                        0 => PurchaseOutcome.Purchased,
                        1 => PurchaseOutcome.AlreadyPurchased,
                        2 => PurchaseOutcome.NotPurchased,
                        3 => PurchaseOutcome.NetworkError,
                        _ => PurchaseOutcome.ServerError
                    };
                }
                finally { WinRt.Release(result); }
            });
        }
        catch (OperationCanceledException error) when (!Cancellation.IsRequested(error, CancellationToken.None))
        {
            outcome = PurchaseOutcome.NotPurchased;
        }
        await RefreshAsync();
        return outcome;
    }

    /// <summary>Switches a simulated unlicensed non-Store run to licensed, as a completed purchase would.</summary>
    public static void SimulatePurchase()
    {
        SynchronizationContext? context;
        lock (Gate)
        {
            _state = new LicenseState(true, LicenseSource.Simulated);
            context = _context;
        }
        Console.WriteLine("License: full (simulated purchase).");
        RaiseChanged(context);
    }

    internal static void ResetForTesting(LicenseState? state = null)
    {
        lock (Gate)
        {
            _state = state ?? Initial();
            _readsStarted = 0;
            _readApplied = 0;
            _initialized = false;
            _context = null;
        }
    }

    /// <summary>IInitializeWithWindow.Initialize(owner): attaches the Store purchase UI to CryptDrive's window.</summary>
    private static bool InitializeWithWindow(nint context, nint owner)
    {
        if (owner == 0) return false;
        var iid = Store.InitializeWithWindow;
        if (Marshal.QueryInterface(context, in iid, out var initialize) < 0) return false;
        try
        {
            var result = WinRt.CallWithHandle(initialize, 3, owner);
            if (result < 0)
            {
                Console.Error.WriteLine($"IInitializeWithWindow.Initialize said 0x{result:X8}.");
                return false;
            }
            return true;
        }
        finally { WinRt.Release(initialize); }
    }

    /// <summary>
    /// Windows Store WinRT ABI IIDs and vtable slots, verified directly against Windows SDK 10.0.26100.0
    /// <c>windows.services.store.h</c> / <c>windows.services.store.idl</c> and <c>shobjidl_core.h</c>.
    /// </summary>
    private static class Store
    {
        public const string ContextClass = "Windows.Services.Store.StoreContext";
        // IStoreContextStatics {9c06ee5f-15c0-4e72-9330-d6191cebd19c}: GetDefault, GetForUser.
        public static readonly Guid ContextStatics = new("9c06ee5f-15c0-4e72-9330-d6191cebd19c");
        public const int ContextStaticsGetDefault = WinRt.FirstMethod;

        // IStoreContext {ac98b6be-f4fd-4912-babd-5035e5e8bcab}:
        // +0 get_User, +1 add_OfflineLicensesChanged, +2 remove_OfflineLicensesChanged,
        // +3 GetCustomerPurchaseIdAsync, +4 GetCustomerCollectionsIdAsync, +5 GetAppLicenseAsync,
        // +6..+14 product/collection/consumable/optional-package methods, +15 RequestPurchaseAsync.
        public const int ContextOfflineLicensesChangedAdd = WinRt.FirstMethod + 1;
        public const int ContextGetAppLicenseAsync = WinRt.FirstMethod + 5;
        public const int ContextRequestPurchaseAsync = WinRt.FirstMethod + 15;

        // IStoreAppLicense {f389f9de-73c0-45ce-9bab-b2fe3e5eafd3}:
        // +0 get_SkuStoreId, +1 get_IsActive, +2 get_IsTrial, +3 get_ExpirationDate,
        // +4 get_ExtendedJsonData, +5 get_AddOnLicenses.
        public const int AppLicenseAddOnLicenses = WinRt.FirstMethod + 5;

        // IIterable<IKeyValuePair<HSTRING, StoreLicense>>: +0 First.
        public static readonly Guid AddOnLicensesIterable = new("ca8ba445-6f4d-5da9-95ee-42cf118def63");
        public const int IterableFirst = WinRt.FirstMethod;

        // IIterator<IKeyValuePair<HSTRING, StoreLicense>> {a1509348-6522-5062-ae86-cf595475926d}:
        // +0 get_Current, +1 get_HasCurrent, +2 MoveNext, +3 GetMany.
        public const int IteratorCurrent = WinRt.FirstMethod;
        public const int IteratorHasCurrent = WinRt.FirstMethod + 1;
        public const int IteratorMoveNext = WinRt.FirstMethod + 2;

        // IKeyValuePair<HSTRING, StoreLicense> {33eefc64-ef0c-5c8d-b620-476edf7df799}:
        // +0 get_Key, +1 get_Value.
        public const int KeyValuePairValue = WinRt.FirstMethod + 1;

        // IStoreLicense {26dc9579-4c4f-4f30-bc89-649f60e36055}:
        // +0 get_SkuStoreId, +1 get_IsActive, +2 get_ExpirationDate, +3 get_ExtendedJsonData, +4 get_InAppOfferToken.
        public const int StoreLicenseSkuStoreId = WinRt.FirstMethod;
        public const int StoreLicenseIsActive = WinRt.FirstMethod + 1;
        public const int StoreLicenseInAppOfferToken = WinRt.FirstMethod + 4;

        // IStorePurchaseResult {add28552-f96a-463d-a7bb-c20b4fca6952}: +0 get_Status, +1 get_ExtendedError.
        public const int PurchaseResultStatus = WinRt.FirstMethod;
        public const int PurchaseResultExtendedError = WinRt.FirstMethod + 1;

        // TypedEventHandler<StoreContext, IInspectable>.
        public static readonly Guid LicensesChangedHandler = new("d5a00ac7-082d-547c-a04b-2540c1cde97a");
        // IInitializeWithWindow (shobjidl_core.h): QueryInterface, AddRef, Release, Initialize(HWND).
        public static readonly Guid InitializeWithWindow = new("3e68d4bd-7135-4d10-8018-9fb6d9f33fa1");
    }
}
