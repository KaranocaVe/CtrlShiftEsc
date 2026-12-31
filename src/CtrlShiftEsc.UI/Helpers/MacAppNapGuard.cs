using System.Runtime.InteropServices;
using System.Text;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Manages a macOS <c>NSProcessInfo</c> activity assertion
/// (<c>NSActivityUserInitiatedAllowingIdleSystemSleep</c>) so macOS App Nap does not throttle
/// live telemetry timers, background sampling threads, or display refresh while the Task Manager
/// window is visible and actively monitoring, while still permitting normal Mac idle system/display
/// sleep and releasing the assertion whenever the window is minimized, hidden, or paused.
/// </summary>
public sealed partial class MacAppNapGuard : IDisposable
{
    // Verified from macOS SDK Foundation/NSProcessInfo.h:
    //   NSActivityIdleSystemSleepDisabled               = (1ULL << 20)
    //   NSActivityUserInitiated                         = (0x00FFFFFFULL | NSActivityIdleSystemSleepDisabled)
    //   NSActivityUserInitiatedAllowingIdleSystemSleep  = (NSActivityUserInitiated & ~NSActivityIdleSystemSleepDisabled)
    //                                                   = 0x00EFFFFFULL
    private const ulong NsActivityUserInitiatedAllowingIdleSystemSleep = 0x00EFFFFFUL;
    private const uint CfStringEncodingUtf8 = 0x08000100;

    private readonly Lock _gate = new();
    private nint _activityToken;
    private bool _disposed;

    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _activityToken != 0;
            }
        }
    }

    /// <summary>
    /// Acquires or releases the macOS App Nap prevention assertion. Safe no-op on Windows/Linux
    /// and in headless/restricted environments without Foundation.
    /// </summary>
    public void SetActive(bool active)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (active && _activityToken == 0)
            {
                _activityToken = BeginActivityNative();
            }
            else if (!active && _activityToken != 0)
            {
                EndActivityNative(_activityToken);
                _activityToken = 0;
            }
        }
    }

    public void Dispose()
    {
        nint tokenToEnd;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            tokenToEnd = _activityToken;
            _activityToken = 0;
        }

        if (tokenToEnd != 0 && OperatingSystem.IsMacOS())
        {
            EndActivityNative(tokenToEnd);
        }
    }

    private static nint BeginActivityNative()
    {
        nint pool = 0;
        nint cfReason = 0;
        try
        {
            pool = ObjcAutoreleasePoolPush();

            nint nsProcessInfoClass = ObjcGetClass("NSProcessInfo");
            if (nsProcessInfoClass == 0)
            {
                return 0;
            }

            nint processInfoSel = SelRegisterName("processInfo");
            nint beginActivitySel = SelRegisterName("beginActivityWithOptions:reason:");
            nint retainSel = SelRegisterName("retain");
            if (processInfoSel == 0 || beginActivitySel == 0 || retainSel == 0)
            {
                return 0;
            }

            nint processInfo = ObjcMsgSend0(nsProcessInfoClass, processInfoSel);
            if (processInfo == 0)
            {
                return 0;
            }

            // CFStringRef is toll-free bridged to NSString*.
            byte[] reasonUtf8 = Encoding.UTF8.GetBytes("Live system telemetry monitoring\0");
            cfReason = CFStringCreateWithCString(0, reasonUtf8, CfStringEncodingUtf8);
            if (cfReason == 0)
            {
                return 0;
            }

            nint token = ObjcMsgSendUInt64Ptr(
                processInfo,
                beginActivitySel,
                NsActivityUserInitiatedAllowingIdleSystemSleep,
                cfReason);
            if (token == 0)
            {
                return 0;
            }

            // Retain the autoreleased activity token so it remains alive after the pool drains.
            return ObjcMsgSend0(token, retainSel);
        }
        catch (Exception)
        {
            return 0;
        }
        finally
        {
            if (cfReason != 0)
            {
                try
                {
                    CFRelease(cfReason);
                }
                catch (Exception)
                {
                    // Ignore teardown errors
                }
            }

            if (pool != 0)
            {
                try
                {
                    ObjcAutoreleasePoolPop(pool);
                }
                catch (Exception)
                {
                    // Ignore teardown errors
                }
            }
        }
    }

    private static void EndActivityNative(nint token)
    {
        nint pool = 0;
        try
        {
            pool = ObjcAutoreleasePoolPush();
            nint nsProcessInfoClass = ObjcGetClass("NSProcessInfo");
            nint processInfoSel = SelRegisterName("processInfo");
            nint endActivitySel = SelRegisterName("endActivity:");
            nint releaseSel = SelRegisterName("release");

            if (nsProcessInfoClass != 0 && processInfoSel != 0 && endActivitySel != 0)
            {
                nint processInfo = ObjcMsgSend0(nsProcessInfoClass, processInfoSel);
                if (processInfo != 0)
                {
                    ObjcMsgSendVoidPtr(processInfo, endActivitySel, token);
                }
            }

            if (releaseSel != 0)
            {
                ObjcMsgSendVoid0(token, releaseSel);
            }
        }
        catch (Exception)
        {
            // Best-effort App Nap cleanup must never throw during suspend or shutdown.
        }
        finally
        {
            if (pool != 0)
            {
                try
                {
                    ObjcAutoreleasePoolPop(pool);
                }
                catch (Exception)
                {
                    // Ignore teardown errors
                }
            }
        }
    }

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint ObjcGetClass(string name);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SelRegisterName(string name);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_autoreleasePoolPush")]
    private static partial nint ObjcAutoreleasePoolPush();

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_autoreleasePoolPop")]
    private static partial void ObjcAutoreleasePoolPop(nint pool);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial nint ObjcMsgSend0(nint receiver, nint selector);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial void ObjcMsgSendVoid0(nint receiver, nint selector);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial void ObjcMsgSendVoidPtr(nint receiver, nint selector, nint arg);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial nint ObjcMsgSendUInt64Ptr(nint receiver, nint selector, ulong arg1, nint arg2);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFStringCreateWithCString(nint alloc, byte[] cStr, uint encoding);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint cf);
}
