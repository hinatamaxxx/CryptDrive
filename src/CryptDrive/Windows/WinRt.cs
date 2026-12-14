using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CryptDrive.Windows;

/// <summary>
/// The little of the Windows Runtime CryptDrive calls (the Store's durable add-on license and purchase, the package's
/// startup task, how the package was activated), straight through its ABI: activation factories, HSTRINGs, a method by
/// its slot in the interface's table (after IInspectable's six), and waiting for an IAsyncOperation by asking its
/// IAsyncInfo. The slots and interface IDs are those of the Windows SDK's headers (windows.services.store.idl,
/// windows.services.store.h, windows.applicationmodel.idl, windows.applicationmodel.activation.idl, AsyncInfo.idl);
/// the C# projection of the Windows SDK (24 MB, and a TargetFramework with a Windows version) is not needed for these
/// few calls (as <see cref="SyncRootManager"/>). Everything here is called on a thread-pool (multithreaded) apartment.
/// </summary>
internal static unsafe class WinRt
{
    public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IAgileObject = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    public static readonly Guid IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

    /// <summary>The first slot after IInspectable's QueryInterface, AddRef, Release, GetIids, GetRuntimeClassName, GetTrustLevel.</summary>
    public const int FirstMethod = 6;

    // IAsyncInfo: Id, Status, ErrorCode, Cancel, Close.
    private const int AsyncInfoStatus = FirstMethod + 1, AsyncInfoErrorCode = FirstMethod + 2, AsyncInfoCancel = FirstMethod + 3;
    // IAsyncOperation<T>: put_Completed, get_Completed, GetResults.
    private const int AsyncOperationGetResults = FirstMethod + 2;

    private enum AsyncStatus { Started = 0, Completed = 1, Canceled = 2, Error = 3 }

    private static int _mtaPinned;

    /// <summary>Keep the process MTA available for Windows Runtime objects.</summary>
    private static void PinMta()
    {
        if (Interlocked.CompareExchange(ref _mtaPinned, 1, 0) == 0 && CoIncrementMTAUsage(out _) < 0)
            Volatile.Write(ref _mtaPinned, 0);
    }

    internal readonly ref struct ComScope
    {
        private readonly bool _initialized;

        public ComScope()
        {
            PinMta();
            _initialized = CoInitializeEx(0, 0) is 0 or 1;
        }

        public void Dispose() { if (_initialized) CoUninitialize(); }
    }

    /// <summary>A class's activation factory (or statics) as the interface <paramref name="interfaceId"/>; released by the caller.</summary>
    public static nint Factory(string className, Guid interfaceId)
    {
        PinMta();
        var name = HString(className);
        try
        {
            Check(RoGetActivationFactory(name, &interfaceId, out var factory), $"RoGetActivationFactory({className})");
            if (factory == 0) throw new COMException($"RoGetActivationFactory({className}) returned null.");
            return factory;
        }
        finally { WindowsDeleteString(name); }
    }

    public static nint HString(string value)
    {
        nint text;
        fixed (char* chars = value) Check(WindowsCreateString(chars, value.Length, &text), "WindowsCreateString");
        return text;
    }

    /// <summary>The text of an HSTRING (which is deleted).</summary>
    public static string TakeString(nint hstring)
    {
        if (hstring == 0) return "";
        try
        {
            uint length;
            var buffer = WindowsGetStringRawBuffer(hstring, &length);
            return buffer is null ? "" : new string(buffer, 0, (int)length);
        }
        finally { WindowsDeleteString(hstring); }
    }

    public static void Release(nint instance)
    {
        if (instance != 0) Marshal.Release(instance);
    }

    private static void* Slot(nint instance, int slot) => (*(void***)instance)[slot];

    /// <summary>A method that gives one interface pointer (a getter, or a method without arguments that starts an operation).</summary>
    public static nint CallForPointer(nint instance, int slot, string what)
    {
        nint result;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(instance, slot))(instance, &result), what);
        return result;
    }

    /// <summary>A method that takes an HSTRING and gives one interface pointer (such as an operation started for an ID).</summary>
    public static nint CallForPointer(nint instance, int slot, string argument, string what)
    {
        var text = HString(argument);
        try
        {
            nint result;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(instance, slot))(instance, text, &result), what);
            return result;
        }
        finally { WindowsDeleteString(text); }
    }

    /// <summary>A getter of a 32-bit value (an enum, an HRESULT).</summary>
    public static int CallForInt32(nint instance, int slot, string what)
    {
        int result;
        Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(instance, slot))(instance, &result), what);
        return result;
    }

    /// <summary>A getter of a WinRT boolean (one byte).</summary>
    public static bool CallForBoolean(nint instance, int slot, string what)
    {
        byte result;
        Check(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(instance, slot))(instance, &result), what);
        return result != 0;
    }

    /// <summary>A getter of a WinRT HSTRING (returned as a managed string and deleted).</summary>
    public static string CallForString(nint instance, int slot, string what)
    {
        nint hstring;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(instance, slot))(instance, &hstring), what);
        return TakeString(hstring);
    }

    /// <summary>Subscribes a WinRT event handler and returns its EventRegistrationToken.</summary>
    public static long AddHandler(nint instance, int slot, nint handler, string what)
    {
        long token;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(instance, slot))(instance, handler, &token), what);
        return token;
    }

    /// <summary>Calls a COM method taking one handle (such as IInitializeWithWindow.Initialize(HWND)), returning its raw HRESULT.</summary>
    public static int CallWithHandle(nint instance, int slot, nint handle) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(instance, slot))(instance, handle);

    /// <summary>A method without arguments or results.</summary>
    public static void Call(nint instance, int slot, string what) =>
        Check(((delegate* unmanaged[Stdcall]<nint, int>)Slot(instance, slot))(instance), what);

    /// <summary>
    /// Waits for an IAsyncOperation (which is released) and gives its result, an interface pointer the caller releases.
    /// </summary>
    public static nint WaitForPointer(nint operation, TimeSpan timeout, CancellationToken cancellation, string what)
    {
        try
        {
            Wait(operation, timeout, cancellation, what);
            return CallForPointer(operation, AsyncOperationGetResults, what);
        }
        finally { Release(operation); }
    }

    /// <summary>Waits for an IAsyncOperation of a 32-bit value (an enum), which is released.</summary>
    public static int WaitForInt32(nint operation, TimeSpan timeout, CancellationToken cancellation, string what)
    {
        try
        {
            Wait(operation, timeout, cancellation, what);
            return CallForInt32(operation, AsyncOperationGetResults, what);
        }
        finally { Release(operation); }
    }

    /// <summary>
    /// Asks the operation's IAsyncInfo until it is over: a short look first (most answer at once), then less often (a
    /// purchase waits for the user). Canceled or timed out, the operation is canceled; an error is thrown with its HRESULT.
    /// </summary>
    private static void Wait(nint operation, TimeSpan timeout, CancellationToken cancellation, string what)
    {
        var iid = IAsyncInfo;
        Check(Marshal.QueryInterface(operation, in iid, out var info), $"{what} (IAsyncInfo)");
        try
        {
            var deadline = DateTime.UtcNow + timeout;
            for (var round = 0; ; round++)
            {
                var status = (AsyncStatus)CallForInt32(info, AsyncInfoStatus, what);
                if (status == AsyncStatus.Completed) return;
                if (status == AsyncStatus.Canceled) throw new OperationCanceledException($"{what} was canceled.");
                if (status == AsyncStatus.Error)
                {
                    var error = CallForInt32(info, AsyncInfoErrorCode, what);
                    throw new COMException($"{what} failed (0x{error:X8}).", error);
                }
                if (cancellation.IsCancellationRequested || DateTime.UtcNow >= deadline)
                {
                    try { Call(info, AsyncInfoCancel, what); }
                    catch (COMException) { }
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException($"{what} did not finish in {timeout.TotalSeconds:0} seconds.");
                }
                Thread.Sleep(round < 20 ? 10 : 100);
            }
        }
        finally { Release(info); }
    }

    public static void Check(int result, string what)
    {
        if (result < 0) throw new COMException($"{what} failed (0x{result:X8}).", result);
    }

    [DllImport("combase.dll")] private static extern int WindowsCreateString(char* text, int length, nint* hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint hstring);
    [DllImport("combase.dll")] private static extern char* WindowsGetStringRawBuffer(nint hstring, uint* length);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint className, Guid* interfaceId, out nint factory);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern int CoIncrementMTAUsage(out nint cookie);
}

/// <summary>
/// A Windows Runtime event handler (a delegate interface with one Invoke(sender, args)) made by hand: a COM object of
/// its own (its table, a count of references, the action and the delegate's interface ID), agile so the event can call
/// it from any thread. The action runs on the thread the event comes on; it is kept until the last reference goes.
/// </summary>
internal static unsafe class WinRtEventHandler
{
    private struct Instance
    {
        public void** Table;
        public int References;
        public nint Action;
        public Guid DelegateId;
    }

    private static readonly void** Table = CreateTable();

    private static void** CreateTable()
    {
        var table = (void**)NativeMemory.Alloc(4, (nuint)sizeof(void*));
        table[0] = (delegate* unmanaged[Stdcall]<Instance*, Guid*, nint*, int>)&QueryInterface;
        table[1] = (delegate* unmanaged[Stdcall]<Instance*, uint>)&AddRef;
        table[2] = (delegate* unmanaged[Stdcall]<Instance*, uint>)&Release;
        table[3] = (delegate* unmanaged[Stdcall]<Instance*, nint, nint, int>)&Invoke;
        return table;
    }

    /// <summary>A handler for the delegate <paramref name="delegateId"/>; the caller holds its one reference (released with <see cref="WinRt.Release"/>).</summary>
    public static nint Create(Guid delegateId, Action action)
    {
        var instance = (Instance*)NativeMemory.Alloc((nuint)sizeof(Instance));
        instance->Table = Table;
        instance->References = 1;
        instance->Action = GCHandle.ToIntPtr(GCHandle.Alloc(action));
        instance->DelegateId = delegateId;
        return (nint)instance;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(Instance* self, Guid* iid, nint* result)
    {
        if (*iid == WinRt.IUnknown || *iid == WinRt.IAgileObject || *iid == self->DelegateId)
        {
            Interlocked.Increment(ref self->References);
            *result = (nint)self;
            return 0;
        }
        *result = 0;
        return unchecked((int)0x80004002); // E_NOINTERFACE
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(Instance* self) => (uint)Interlocked.Increment(ref self->References);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(Instance* self)
    {
        var left = Interlocked.Decrement(ref self->References);
        if (left == 0)
        {
            GCHandle.FromIntPtr(self->Action).Free();
            NativeMemory.Free(self);
        }
        return (uint)left;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Invoke(Instance* self, nint sender, nint args)
    {
        try { ((Action)GCHandle.FromIntPtr(self->Action).Target!)(); }
        catch (Exception error) { Console.Error.WriteLine($"A Windows event handler failed: {error.Message}"); }
        return 0;
    }
}
